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

    /// Extracts the version from the first line containing `version "` so
    /// `java version "1.8.0_392"` and `openjdk version "21.0.1"` both parse.
    fn extract_version_from(raw: &str) -> String {
        for line in raw.lines() {
            if line.trim_start().starts_with("Picked up") {
                continue; // JAVA_TOOL_OPTIONS noise, never the runtime version
            }
            let Some((_, after)) = line.split_once("version \"") else {
                continue;
            };
            let Some((version, _)) = after.split_once('"') else {
                continue;
            };
            if !version.is_empty() {
                return version.to_string();
            }
        }

        raw.lines()
            .filter(|line| !line.trim_start().starts_with("Picked up"))
            .flat_map(|line| line.split_whitespace())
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
        for (marker, vendor) in [
            ("temurin", "temurin"),
            ("corretto", "corretto"),
            ("graalvm", "graalvm"),
            ("msjvm", "msjvm"),
            ("openjdk", "openjdk"),
            ("java version", "oracle"),
        ] {
            if lower.contains(marker) {
                return vendor.to_string();
            }
        }
        "unknown".to_string()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_modern_openjdk_version() {
        let raw = "openjdk version \"21.0.1\" 2023-10-17 LTS\n\
                   OpenJDK Runtime Environment (build 21.0.1+12-LTS)";
        assert_eq!(JavaRuntime::extract_version_from(raw), "21.0.1");
        assert_eq!(JavaRuntime::extract_major_version_from("21.0.1"), 21);
        assert_eq!(JavaRuntime::detect_vendor_from(raw), "openjdk");
    }

    #[test]
    fn parses_legacy_java8_version() {
        let raw = "java version \"1.8.0_392\"\n\
                   Java(TM) SE Runtime Environment (build 1.8.0_392-b08)";
        assert_eq!(JavaRuntime::extract_version_from(raw), "1.8.0_392");
        assert_eq!(JavaRuntime::extract_major_version_from("1.8.0_392"), 8);
        assert_eq!(JavaRuntime::detect_vendor_from(raw), "oracle");
    }

    #[test]
    fn ignores_java_tool_options_noise() {
        let raw = "Picked up JAVA_TOOL_OPTIONS: -Dlabel=\"version 99\"\n\
                   openjdk version \"17.0.9\" 2023-10-17";
        assert_eq!(JavaRuntime::extract_version_from(raw), "17.0.9");
        assert_eq!(JavaRuntime::extract_major_version_from("17.0.9"), 17);
    }

    #[test]
    fn recognizes_vendors_case_insensitively() {
        assert_eq!(
            JavaRuntime::detect_vendor_from("openjdk version \"21\"\nEclipse Temurin-21.0.1+12"),
            "temurin"
        );
        assert_eq!(
            JavaRuntime::detect_vendor_from("openjdk version \"17\"\nAmazon Corretto-17.0.9"),
            "corretto"
        );
        assert_eq!(
            JavaRuntime::detect_vendor_from("openjdk version \"21\"\nGraalVM CE 21"),
            "graalvm"
        );
        assert_eq!(
            JavaRuntime::detect_vendor_from("openjdk version \"1.8\"\nMSJVM build 1.8"),
            "msjvm"
        );
    }
}
