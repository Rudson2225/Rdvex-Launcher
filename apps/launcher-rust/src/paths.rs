//! Data directory resolution for Rdvex Launcher
//!
//! Resolves data directory following priority:
//! 1. `--data-dir` CLI argument (absolutized)
//! 2. `RDVEX_DATA_DIR` environment variable (absolutized)
//! 3. XDG_DATA_HOME
//! 4. ~/.local/share
//!
//! Also defines the RdvexLauncher base directory structure.
use anyhow::{Context, Result};
use std::env;
use std::path::{Component, Path, PathBuf};

/// Base directory for Rdvex data
pub const RDVEX_DATA_DIR: &str = "rdvex-data";

/// Instances directory path relative to data dir
pub fn instances_dir(data_dir: &Path) -> PathBuf {
    data_dir.join("instances")
}

/// Logs directory path relative to data dir
pub fn logs_dir(data_dir: &Path) -> PathBuf {
    data_dir.join("logs")
}

/// Instance specific directory
pub fn instance_dir(data_dir: &Path, instance_id: &str) -> PathBuf {
    instances_dir(data_dir).join(instance_id)
}

/// Resolve the data directory following the priority order
pub fn resolve_data_dir(
    rdvex_data_dir: Option<&str>,
    cli_data_dir: Option<&str>,
) -> Result<PathBuf> {
    // 1. --data-dir CLI argument takes precedence over the environment.
    if let Some(cli_dir) = cli_data_dir {
        return absolutize(Path::new(cli_dir));
    }

    // 2. RDVEX_DATA_DIR environment variable.
    if let Some(env_dir) = rdvex_data_dir {
        return absolutize(Path::new(env_dir));
    }

    // 3. XDG_DATA_HOME environment variable
    if let Ok(xdg) = env::var("XDG_DATA_HOME") {
        return Ok(PathBuf::from(&xdg).join(RDVEX_DATA_DIR));
    }

    // 4. Default to ~/.local/share/rdvex-data
    let home_dir = env::var("HOME").unwrap_or_default();
    Ok(PathBuf::from(home_dir).join(RDVEX_DATA_DIR))
}

/// Makes a path absolute (against the current directory) and removes `.` and
/// resolvable `..` components without touching the filesystem.
fn absolutize(path: &Path) -> Result<PathBuf> {
    let absolute = if path.is_absolute() {
        path.to_path_buf()
    } else {
        env::current_dir()
            .context("failed to resolve the current directory")?
            .join(path)
    };
    Ok(normalize_lexically(&absolute))
}

fn normalize_lexically(path: &Path) -> PathBuf {
    let mut normalized = PathBuf::new();
    for component in path.components() {
        match component {
            Component::CurDir => {}
            Component::ParentDir => {
                // An absolute path never climbs above its root.
                if !normalized.pop() && !path.is_absolute() {
                    normalized.push(component.as_os_str());
                }
            }
            other => normalized.push(other.as_os_str()),
        }
    }
    normalized
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cli_dir_beats_env_var() {
        let cwd = env::current_dir().unwrap();
        let resolved = resolve_data_dir(Some("/env/ignored"), Some("cli-dir")).unwrap();
        assert_eq!(resolved, cwd.join("cli-dir"));
    }

    #[test]
    fn relative_cli_dir_is_absolutized_and_normalized() {
        let cwd = env::current_dir().unwrap();
        let resolved = resolve_data_dir(None, Some("nested/../data")).unwrap();
        assert!(resolved.is_absolute());
        assert_eq!(resolved, cwd.join("data"));
    }

    #[test]
    fn relative_env_dir_is_absolutized() {
        let cwd = env::current_dir().unwrap();
        let resolved = resolve_data_dir(Some("env-dir"), None).unwrap();
        assert_eq!(resolved, cwd.join("env-dir"));
    }

    #[cfg(unix)]
    #[test]
    fn absolute_paths_are_kept() {
        let resolved = resolve_data_dir(None, Some("/tmp/rdvex-test")).unwrap();
        assert_eq!(resolved, PathBuf::from("/tmp/rdvex-test"));
    }
}
