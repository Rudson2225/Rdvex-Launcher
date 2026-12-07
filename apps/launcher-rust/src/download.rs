use std::fs::{self, File};
use std::io::{Read, Write};
use std::path::{Path, PathBuf};
use std::time::Duration;

use anyhow::{bail, Context, Result};

/// Options for downloading files.
#[derive(Debug, Clone)]
pub struct DownloadOptions {
    /// Maximum allowed file size in bytes. Default: 512 MB.
    pub max_bytes: u64,
    /// Timeout for the download in seconds. Default: 60s.
    pub timeout: Duration,
}

impl Default for DownloadOptions {
    fn default() -> Self {
        Self {
            max_bytes: 512 * 1024 * 1024, // 512 MB
            timeout: Duration::from_secs(60),
        }
    }
}

impl DownloadOptions {
    /// Creates new DownloadOptions with custom values.
    pub fn new(max_bytes: u64, timeout: Duration) -> Self {
        Self { max_bytes, timeout }
    }
}

/// Downloads a file from `url` to `destination`, using `options` for limits and timeout.
///
/// The body is written to a sibling `<destination>.part` file, which is only
/// renamed over `destination` after the download completed. The `.part` file
/// is removed on every error path. Returns the number of bytes written.
pub fn download_to_file(url: &str, destination: &Path, options: &DownloadOptions) -> Result<u64> {
    // Validate scheme: only http/https allowed
    let scheme = extract_scheme(url);
    if scheme != "http" && scheme != "https" {
        bail!(
            "Invalid URL scheme: {}. Only http/https are allowed",
            scheme
        );
    }

    // Ensure parent directory exists
    if let Some(parent) = destination.parent() {
        fs::create_dir_all(parent)
            .with_context(|| format!("Failed to create parent directory {}", parent.display()))?;
    }

    let part = part_path(destination);
    let result = download_to_part(url, destination, &part, options);
    if result.is_err() {
        let _ = fs::remove_file(&part);
    }
    result
}

/// Sibling `.part` path used while downloading.
fn part_path(destination: &Path) -> PathBuf {
    let mut part = destination.as_os_str().to_os_string();
    part.push(".part");
    PathBuf::from(part)
}

fn download_to_part(
    url: &str,
    destination: &Path,
    part: &Path,
    options: &DownloadOptions,
) -> Result<u64> {
    let response = ureq::get(url)
        .set("User-Agent", "RdvexRust/0.1")
        .timeout(options.timeout)
        .call()
        .with_context(|| format!("Download failed for {url}"))?;

    let expected_size = match response.header("Content-Length") {
        Some(value) => {
            let expected = value
                .trim()
                .parse::<u64>()
                .with_context(|| format!("Invalid Content-Length header: {value}"))?;
            if expected > options.max_bytes {
                bail!(
                    "Content-Length ({expected}) exceeds maximum allowed size ({})",
                    options.max_bytes
                );
            }
            Some(expected)
        }
        None => None,
    };

    let mut file = File::create(part)
        .with_context(|| format!("Failed to create temp file {}", part.display()))?;
    let mut reader = response.into_reader();
    let mut buf = [0u8; 8192];
    let mut total: u64 = 0;

    loop {
        let n = reader
            .read(&mut buf)
            .with_context(|| format!("Failed to read response body from {url}"))?;
        if n == 0 {
            break;
        }
        total += n as u64;
        if total > options.max_bytes {
            bail!(
                "Downloaded {total} bytes exceeds maximum allowed size ({})",
                options.max_bytes
            );
        }
        file.write_all(&buf[..n])
            .with_context(|| format!("Failed to write to temp file {}", part.display()))?;
    }

    if let Some(expected) = expected_size.filter(|expected| *expected != total) {
        bail!("Incomplete download: expected {expected} bytes, received {total}");
    }

    file.flush()
        .with_context(|| format!("Failed to flush temp file {}", part.display()))?;
    drop(file);

    replace_file(part, destination)?;
    // Rename already moved the .part file; keep the guarantee that none is left.
    let _ = fs::remove_file(part);

    Ok(total)
}

/// Moves the completed `.part` file over `destination`.
#[cfg(not(windows))]
fn replace_file(part: &Path, destination: &Path) -> Result<()> {
    // On Unix, rename atomically replaces an existing destination.
    fs::rename(part, destination).with_context(|| {
        format!(
            "Failed to rename {} to {}",
            part.display(),
            destination.display()
        )
    })
}

#[cfg(windows)]
fn replace_file(part: &Path, destination: &Path) -> Result<()> {
    // Windows rename fails when the destination exists, so remove it first.
    if destination.exists() {
        fs::remove_file(destination)
            .with_context(|| format!("Failed to remove {}", destination.display()))?;
    }
    fs::rename(part, destination).with_context(|| {
        format!(
            "Failed to rename {} to {}",
            part.display(),
            destination.display()
        )
    })
}

/// Extracts the scheme from a URL (e.g., "http", "https", "ftp").
fn extract_scheme(url: &str) -> &'static str {
    let url = url.trim();
    if url.starts_with("http://") {
        "http"
    } else if url.starts_with("https://") {
        "https"
    } else if url.starts_with("ftp://") {
        "ftp"
    } else {
        ""
    }
}

/// Computes the SHA-256 hash of a file.
pub fn sha256_file(path: &Path) -> Result<String> {
    use sha2::{Digest, Sha256};
    let content = std::fs::read(path).map_err(|e| {
        anyhow::anyhow!("Failed to read file {} for SHA-256: {}", path.display(), e)
    })?;
    let mut hasher = Sha256::new();
    hasher.update(content);
    let result = hasher.finalize();
    Ok(hex::encode(result))
}

/// Verifies the SHA-256 hash of a file against an expected value (case-insensitive).
pub fn verify_sha256(path: &Path, expected: &str) -> Result<bool> {
    let computed = sha256_file(path)?;
    Ok(computed.eq_ignore_ascii_case(expected))
}

#[cfg(test)]
mod tests {
    use super::{download_to_file, part_path, sha256_file, verify_sha256, DownloadOptions};
    use std::io::{Read, Write};
    use std::net::TcpListener;
    use std::path::PathBuf;
    use std::thread;
    use std::time::Duration;

    // Known SHA-256 for "hello" (without newline)
    const HELLO_SHA256: &str = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";

    /// Serves `response` to exactly one connection, then exits.
    fn serve_once(response: Vec<u8>) -> (String, thread::JoinHandle<()>) {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let addr = listener.local_addr().unwrap();
        let handle = thread::spawn(move || {
            let Ok((mut stream, _)) = listener.accept() else {
                return;
            };
            let mut request = Vec::new();
            let mut chunk = [0u8; 1024];
            while !request.ends_with(b"\r\n\r\n") && request.len() < 8192 {
                match stream.read(&mut chunk) {
                    Ok(0) | Err(_) => break,
                    Ok(n) => request.extend_from_slice(&chunk[..n]),
                }
            }
            let _ = stream.write_all(&response);
            let _ = stream.flush();
        });
        (format!("http://{addr}/file"), handle)
    }

    fn http_response(status: &str, content_length: Option<&str>, body: &[u8]) -> Vec<u8> {
        let mut head = format!("HTTP/1.1 {status}\r\nConnection: close\r\n");
        if let Some(value) = content_length {
            head.push_str(&format!("Content-Length: {value}\r\n"));
        }
        head.push_str("\r\n");
        let mut response = head.into_bytes();
        response.extend_from_slice(body);
        response
    }

    fn unique_dir(name: &str) -> PathBuf {
        let dir =
            std::env::temp_dir().join(format!("rdvex-download-{}-{name}", std::process::id()));
        let _ = std::fs::remove_dir_all(&dir);
        std::fs::create_dir_all(&dir).unwrap();
        dir
    }

    fn options_with_limit(max_bytes: u64) -> DownloadOptions {
        DownloadOptions::new(max_bytes, Duration::from_secs(5))
    }

    #[test]
    fn download_writes_exact_bytes() {
        let body = b"rdvex download body \x00\xff";
        let length = body.len().to_string();
        let (url, server) = serve_once(http_response("200 OK", Some(length.as_str()), body));
        let destination = unique_dir("exact-bytes").join("artifact.bin");

        let written = download_to_file(&url, &destination, &options_with_limit(1024)).unwrap();

        assert_eq!(written, body.len() as u64);
        assert_eq!(std::fs::read(&destination).unwrap(), body);
        assert!(!part_path(&destination).exists());
        server.join().unwrap();
    }

    #[test]
    fn download_replaces_existing_destination() {
        let body = b"new content";
        let length = body.len().to_string();
        let (url, server) = serve_once(http_response("200 OK", Some(length.as_str()), body));
        let destination = unique_dir("replace").join("artifact.bin");
        std::fs::write(&destination, b"stale content").unwrap();

        download_to_file(&url, &destination, &options_with_limit(1024)).unwrap();

        assert_eq!(std::fs::read(&destination).unwrap(), body);
        assert!(!part_path(&destination).exists());
        server.join().unwrap();
    }

    #[test]
    fn download_rejects_content_length_over_limit() {
        let body = b"0123456789";
        let (url, server) = serve_once(http_response("200 OK", Some("10"), body));
        let destination = unique_dir("over-limit").join("artifact.bin");

        let result = download_to_file(&url, &destination, &options_with_limit(4));

        assert!(result.is_err());
        assert!(!destination.exists());
        assert!(!part_path(&destination).exists());
        server.join().unwrap();
    }

    #[test]
    fn download_truncated_body_leaves_no_part_file() {
        // Larger than ureq's 8 KiB internal buffer so the body is streamed and
        // the premature EOF surfaces as an error instead of a read_exact panic.
        let body = b"only the beginning";
        let (url, server) = serve_once(http_response("200 OK", Some("16384"), body));
        let destination = unique_dir("truncated").join("artifact.bin");

        let result = download_to_file(&url, &destination, &options_with_limit(65536));

        assert!(result.is_err());
        assert!(!destination.exists());
        assert!(!part_path(&destination).exists());
        server.join().unwrap();
    }

    #[test]
    fn download_invalid_content_length_is_an_error() {
        let body = b"hello";
        let (url, server) = serve_once(http_response("200 OK", Some("not-a-number"), body));
        let destination = unique_dir("invalid-length").join("artifact.bin");

        let result = download_to_file(&url, &destination, &options_with_limit(1024));

        assert!(result.is_err());
        assert!(!destination.exists());
        assert!(!part_path(&destination).exists());
        server.join().unwrap();
    }

    #[test]
    fn test_sha256_file_known_vector() {
        let tmp_dir = std::env::temp_dir();
        let file_path = tmp_dir.join("hello_test.txt");
        std::fs::write(&file_path, "hello").unwrap();
        let hash = sha256_file(&file_path).unwrap();
        assert_eq!(hash, HELLO_SHA256);
    }

    #[test]
    fn test_verify_sha256_true() {
        let tmp_dir = std::env::temp_dir();
        let file_path = tmp_dir.join("verify_true.txt");
        std::fs::write(&file_path, "hello").unwrap();
        let result = verify_sha256(&file_path, HELLO_SHA256).unwrap();
        assert!(result);
    }

    #[test]
    fn test_verify_sha256_false() {
        let tmp_dir = std::env::temp_dir();
        let file_path = tmp_dir.join("verify_false.txt");
        std::fs::write(&file_path, "hello").unwrap();
        let result = verify_sha256(
            &file_path,
            "0000000000000000000000000000000000000000000000000000000000000000",
        )
        .unwrap();
        assert!(!result);
    }
}
