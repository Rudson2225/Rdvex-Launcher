/// Java runtime detection and selection for Rdvex Launcher
///
/// Detects Java runtimes from environment variables, common paths, and `java -version` output.
/// Provides struct `JavaRuntime` with path, version, major, and vendor information.
use std::env;
use std::path::Path;
use std::process::Command;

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
            for path_entry in paths.split(':') {
                let java_path = Path::new(path_entry).join("java");
                if java_path.exists() {
                    if let Some(runtime) = Self::from_java_executable(&java_path) {
                        runtimes.push(runtime);
                    }
                }
            }
        }

        runtimes
    }

    /// Create JavaRuntime from JAVA_HOME
    pub fn from_java_home(home: &str) -> Option<Self> {
        let java_exe = Path::new(home).join("bin").join("java");
        if java_exe.exists() {
            Some(Self {
                path: home.to_string(),
                version: Self::get_java_version(&java_exe),
                major: Self::extract_major_version_from(&Self::get_java_version(&java_exe)),
                vendor: Self::detect_vendor_from(&Self::get_java_version(&java_exe)),
            })
        } else {
            None
        }
    }

    /// Create JavaRuntime from java executable path
    pub fn from_java_executable(exe: &Path) -> Option<Self> {
        if exe.exists() {
            Some(Self {
                path: exe.to_string_lossy().to_string(),
                version: Self::get_java_version(exe),
                major: Self::extract_major_version_from(&Self::get_java_version(exe)),
                vendor: Self::detect_vendor_from(&Self::get_java_version(exe)),
            })
        } else {
            None
        }
    }

    /// Get Java version from executable
    fn get_java_version(exe: &Path) -> String {
        let output = Command::new(exe).output();
        match output {
            Ok(output) => {
                let stderr = String::from_utf8_lossy(&output.stderr);
                if stderr.contains("1.") {
                    stderr
                        .split_whitespace()
                        .nth(1)
                        .unwrap_or("unknown")
                        .to_string()
                } else {
                    "unknown".to_string()
                }
            }
            Err(_) => "unknown".to_string(),
        }
    }

    /// Extract major version from version string - standalone function
    fn extract_major_version_from(version: &str) -> i32 {
        version
            .split_whitespace()
            .next()
            .map(|s| s.parse().unwrap_or(0))
            .unwrap_or(0)
    }

    /// Detect vendor from version string - standalone function
    fn detect_vendor_from(version: &str) -> String {
        if version.to_lowercase().contains("openjdk") {
            "openjdk".to_string()
        } else if version.to_lowercase().contains("msjvm") {
            "msjvm".to_string()
        } else {
            "unknown".to_string()
        }
    }
}
