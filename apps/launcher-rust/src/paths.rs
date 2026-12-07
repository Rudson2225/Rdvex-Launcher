//! Data directory resolution for Rdvex Launcher
use anyhow::Result;
///
/// Resolves data directory following priority:
/// 1. RDVEX_DATA_DIR environment variable
/// 2. --data-dir CLI argument
/// 3. XDG_DATA_HOME
/// 4. ~/.local/share
///
/// Also defines the RdvexLauncher base directory structure.
use std::path::{Path, PathBuf};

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
    // 1. RDVEX_DATA_DIR environment variable takes precedence
    if let Some(env_dir) = rdvex_data_dir {
        return Ok(PathBuf::from(env_dir));
    }

    // 2. --data-dir CLI argument
    if let Some(cli_dir) = cli_data_dir {
        return Ok(PathBuf::from(cli_dir));
    }

    // 3. XDG_DATA_HOME environment variable
    if let Ok(xdg) = std::env::var("XDG_DATA_HOME") {
        return Ok(PathBuf::from(&xdg).join(RDVEX_DATA_DIR));
    }

    // 4. Default to ~/.local/share/rdvex-data
    let home_dir = std::env::var("HOME").unwrap_or_default();
    Ok(PathBuf::from(home_dir).join(RDVEX_DATA_DIR))
}
