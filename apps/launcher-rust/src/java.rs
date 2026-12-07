/// Java runtime detection and selection for Rdvex Launcher
///
/// Detects Java runtimes from environment variables, common paths, and `java -version` output.
/// Provides struct `JavaRuntime` with path, version, major, and vendor information.
use std::env;
use std::path::Path;
use std::process::Command;

const JAVA_EXECUTABLE_NAME: &str = if cfg!(windows) { "java.exe" } else { "java" };

#[derive(Debug, Clone)]
pub struct JavaRuntime {
    /// Path to the Java executable or home directory
    pub path: String,
    /// Full version string (e.g., "17.0.9", "1.8.0_392", "21")
    pub version: String,
    /// Major version number (e.g., 17, 8, 21)
    pub major: i32,
    /// Vendor/implementation (e.g., "openjdk", "msjvm", "adopt")
    pub vendor: String,
}

impl JavaRuntime {
    /// Detect Java runtimes from known locations and environment
    pub fn detect() -> Vec<Self> {
        let mut runtimes = Vec::new();

        // 1. Check JAVA_HOME environment variable
        if let Ok(java_home) = env::var("JAVA_HOME") {
            if !java_home.is_empty() {
                if let Some(runtime) = Self::from_java_home(&java_home) {
                    runtimes.push(runtime);
                }
            }
        }

        // 2. Check PATH for java executables
        if let Ok(paths) = env::var("PATH") {
            for path_entry in env::split_paths(&paths) {
                let java_path = path_entry.join(JAVA_EXECUTABLE_NAME);
                if let Some(runtime) = Self::from_java_executable(&java_path) {
                    runtimes.push(runtime);
                }
            }
        }

        runtimes
    }

    /// Create JavaRuntime from JAVA_HOME
    pub fn from_java_home(home: &str) -> Option<Self> {
        Self::from_java_executable(&Path::new(home).join("bin").join(JAVA_EXECUTABLE_NAME))
    }

    /// Create JavaRuntime from java executable path
    pub fn from_java_executable(exe: &Path) -> Option<Self> {
        if !exe.is_file() {
            return None;
        }

        let (version, vendor) = Self::probe(exe);
        let major = Self::extract_major_version_from(&version);

        Some(Self {
            path: exe.to_string_lossy().to_string(),
            version,
            major,
            vendor,
        })
    }

    /// Runs `java -version` and returns the version string and vendor.
    fn probe(exe: &Path) -> (String, String) {
        let raw = Command::new(exe)
            .arg("-version")
            .output()
            .ok()
            .map(|output| String::from_utf8_lossy(&output.stderr).into_owned())
            .unwrap_or_default();

        (
            Self::extract_version_from(&raw),
            Self::detect_vendor_from(&raw),
        )
    }

    /// Extracts the version from `openjdk version "25.0.5.1" ...`.
    fn extract_version_from(raw: &str) -> String {
        if let Some((_, after_quote)) = raw.split_once('"') {
            if let Some((version, _)) = after_quote.split_once('"') {
                if !version.is_empty() {
                    return version.to_string();
                }
            }
        }

        raw.split_whitespace()
            .find(|token| token.starts_with(|c: char| c.is_ascii_digit()))
            .unwrap_or("unknown")
            .to_string()
    }

    /// Major version: "17.0.9" -> 17, legacy "1.8.0_392" -> 8.
    fn extract_major_version_from(version: &str) -> i32 {
        let mut parts = version.split('.');
        let first = parts.next().unwrap_or_default();

        if first == "1" {
            parts.next().and_then(|part| part.parse().ok()).unwrap_or(0)
        } else {
            first.parse().unwrap_or(0)
        }
    }

    /// Detect vendor from the raw `java -version` output.
    fn detect_vendor_from(raw: &str) -> String {
        let lower = raw.to_lowercase();
        if lower.contains("openjdk") {
            "openjdk".to_string()
        } else if lower.contains("msjvm") {
            "msjvm".to_string()
        } else {
            "unknown".to_string()
        }
    }
}
