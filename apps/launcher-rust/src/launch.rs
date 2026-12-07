//! Instance launch and stop, mirroring the C# `LaunchService`.
//!
//! Minimal port: pick Java, build the classpath, resolve the main class, spawn
//! the JVM and record its PID in `instance.lock` so `stop` can find it later.
use crate::java::JavaRuntime;
use crate::manifest::LauncherManifest;
use crate::paths;

use anyhow::{bail, Context, Result};
use serde::{Deserialize, Serialize};
use std::fs;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

/// Executable owner file inside the instance directory.
pub const LOCK_FILE_NAME: &str = "instance.lock";
/// Game directory inside the instance directory.
pub const MINECRAFT_DIRECTORY_NAME: &str = ".minecraft";
/// Fallback when `launcher.json` does not name a main class.
pub const DEFAULT_MAIN_CLASS: &str = "net.minecraft.client.main.Main";
pub const DEFAULT_MIN_MEMORY_MB: u32 = 1024;
pub const DEFAULT_MAX_MEMORY_MB: u32 = 4096;
pub const LOCK_SCHEMA_VERSION: u32 = 1;
/// Grace period between SIGTERM and SIGKILL (same value as the C# service).
pub const STOP_TIMEOUT: Duration = Duration::from_secs(5);

#[cfg(windows)]
const CLASSPATH_SEPARATOR: char = ';';
#[cfg(not(windows))]
const CLASSPATH_SEPARATOR: char = ':';

const INSTANCE_ID_MAX_LEN: usize = 64;

/// Options for a single launch.
#[derive(Debug, Clone)]
pub struct LaunchOptions {
    pub min_memory_mb: u32,
    pub max_memory_mb: u32,
    pub java_path: Option<String>,
    /// Program arguments appended after the main class, one per `--arg`.
    pub arguments: Vec<String>,
}

impl Default for LaunchOptions {
    fn default() -> Self {
        Self {
            min_memory_mb: DEFAULT_MIN_MEMORY_MB,
            max_memory_mb: DEFAULT_MAX_MEMORY_MB,
            java_path: None,
            arguments: Vec::new(),
        }
    }
}

/// Contents of `<instance>/instance.lock`, matching the C# `InstanceLock`.
///
/// `started_at_utc` is milliseconds since the Unix epoch.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct InstanceLock {
    pub schema_version: u32,
    pub pid: i32,
    pub instance_id: String,
    pub started_at_utc: i64,
    pub executable_path: String,
}

impl InstanceLock {
    pub fn new(pid: i32, instance_id: &str, executable_path: &Path) -> Self {
        Self {
            schema_version: LOCK_SCHEMA_VERSION,
            pid,
            instance_id: instance_id.to_string(),
            started_at_utc: now_millis(),
            executable_path: executable_path.to_string_lossy().into_owned(),
        }
    }

    fn validate(&self) -> Result<()> {
        if self.schema_version != LOCK_SCHEMA_VERSION {
            bail!(
                "instance.lock with schemaVersion {}; expected {}",
                self.schema_version,
                LOCK_SCHEMA_VERSION
            );
        }
        if self.pid <= 0 {
            bail!("instance.lock with invalid PID ({})", self.pid);
        }
        if !is_valid_instance_id(&self.instance_id) {
            bail!(
                "instance.lock with invalid instanceId ('{}')",
                self.instance_id
            );
        }
        if self.started_at_utc <= 0 {
            bail!("instance.lock without startedAtUtc");
        }
        if self.executable_path.trim().is_empty() {
            bail!("instance.lock without executablePath");
        }
        Ok(())
    }
}

/// Launches the instance and returns the JVM PID without waiting for it.
pub fn launch(data_dir: &Path, instance_id: &str, options: &LaunchOptions) -> Result<i32> {
    ensure_valid_instance_id(instance_id)?;
    validate_memory(options)?;

    let instance_dir = paths::instance_dir(data_dir, instance_id);
    if !instance_dir.is_dir() {
        bail!("instance not found: {}", instance_dir.display());
    }

    let manifest_path = instance_dir.join("instance.json");
    let manifest = LauncherManifest::load(&manifest_path)
        .with_context(|| format!("failed to read manifest {}", manifest_path.display()))?;

    let minecraft_dir = instance_dir.join(MINECRAFT_DIRECTORY_NAME);
    if !minecraft_dir.is_dir() {
        bail!(
            "missing {} directory in {}",
            MINECRAFT_DIRECTORY_NAME,
            instance_dir.display()
        );
    }

    let java = resolve_java(manifest.java_major_version, options.java_path.as_deref())?;
    let classpath = classpath_to_string(&build_classpath(&minecraft_dir));
    let main_class = resolve_main_class(&instance_dir);
    let args = build_java_args(
        options.min_memory_mb,
        options.max_memory_mb,
        &classpath,
        &main_class,
        &options.arguments,
    );

    let child = Command::new(&java)
        .args(&args)
        .current_dir(&instance_dir)
        .spawn()
        .with_context(|| format!("failed to start {}", java.display()))?;
    let pid = i32::try_from(child.id()).context("process ID does not fit in instance.lock")?;

    // The JVM already exists: a lock write failure is a warning, never a reason
    // to pretend the launch failed (same trade-off as LaunchService.cs).
    let lock = InstanceLock::new(pid, instance_id, &java);
    if let Err(error) = write_lock(&instance_dir, &lock) {
        eprintln!(
            "warning: failed to write {}: {error:#}",
            lock_path(&instance_dir).display()
        );
    }

    // Detach: the game must outlive this CLI process.
    drop(child);
    Ok(pid)
}

/// Stops the JVM recorded in `instance.lock`.
///
/// Returns `Ok(false)` when there is no running process (missing lock or dead
/// PID); stopping an already stopped instance is not an error.
pub fn stop(data_dir: &Path, instance_id: &str) -> Result<bool> {
    ensure_valid_instance_id(instance_id)?;
    let instance_dir = paths::instance_dir(data_dir, instance_id);

    let Some(lock) = read_lock(&instance_dir)? else {
        return Ok(false);
    };
    if lock.instance_id != instance_id {
        bail!(
            "instance.lock belongs to instance '{}', not '{instance_id}'",
            lock.instance_id
        );
    }
    if lock.pid <= 1 {
        bail!("refusing to stop invalid PID {}", lock.pid);
    }
    let pid = u32::try_from(lock.pid).context("invalid PID in instance.lock")?;

    if !is_alive(pid) {
        remove_lock_if_owned(&instance_dir, lock.pid);
        return Ok(false);
    }

    terminate(pid)?;
    if !wait_for_exit(pid, STOP_TIMEOUT) {
        force_kill(pid)?;
        if !wait_for_exit(pid, STOP_TIMEOUT) {
            bail!("PID {pid} did not exit after SIGKILL; instance.lock kept");
        }
    }

    remove_lock_if_owned(&instance_dir, lock.pid);
    Ok(true)
}

/// Recursive, ordinal-ordered classpath: libraries jars, version jars, natives.
pub fn build_classpath(minecraft_dir: &Path) -> Vec<PathBuf> {
    let libraries_dir = minecraft_dir.join("libraries");
    let mut entries = Vec::new();

    let mut libraries = Vec::new();
    collect_matching(&libraries_dir, &is_jar, &mut libraries);
    libraries.sort();
    entries.extend(libraries);

    let mut versions = Vec::new();
    collect_matching(&minecraft_dir.join("versions"), &is_jar, &mut versions);
    versions.sort();
    entries.extend(versions);

    for natives_dir in [libraries_dir.join("natives"), minecraft_dir.join("natives")] {
        let mut natives = Vec::new();
        collect_matching(&natives_dir, &is_native, &mut natives);
        natives.sort();
        entries.extend(natives);
    }

    entries
}

/// Joins classpath entries with the platform separator (`:` / `;`).
pub fn classpath_to_string(entries: &[PathBuf]) -> String {
    let separator = CLASSPATH_SEPARATOR.to_string();
    entries
        .iter()
        .map(|entry| entry.to_string_lossy().into_owned())
        .collect::<Vec<_>>()
        .join(&separator)
}

/// Reads `mainClass` from `<instance>/launcher.json`, falling back to the default.
pub fn resolve_main_class(instance_dir: &Path) -> String {
    fs::read_to_string(instance_dir.join("launcher.json"))
        .ok()
        .and_then(|text| serde_json::from_str::<serde_json::Value>(&text).ok())
        .and_then(|json| json.get("mainClass")?.as_str().map(ToString::to_string))
        .filter(|main_class| !main_class.trim().is_empty())
        .unwrap_or_else(|| DEFAULT_MAIN_CLASS.to_string())
}

/// JVM arguments in the order the JVM reads them.
pub fn build_java_args(
    min_memory_mb: u32,
    max_memory_mb: u32,
    classpath: &str,
    main_class: &str,
    program_arguments: &[String],
) -> Vec<String> {
    let mut args = vec![
        format!("-Xms{min_memory_mb}m"),
        format!("-Xmx{max_memory_mb}m"),
        "-cp".to_string(),
        classpath.to_string(),
        main_class.to_string(),
    ];
    args.extend(program_arguments.iter().cloned());
    args
}

/// Path of `instance.lock` inside an instance directory.
pub fn lock_path(instance_dir: &Path) -> PathBuf {
    instance_dir.join(LOCK_FILE_NAME)
}

/// Writes the lock atomically (temporary file + rename).
pub fn write_lock(instance_dir: &Path, lock: &InstanceLock) -> Result<()> {
    lock.validate()?;
    let lock_path = lock_path(instance_dir);

    let mut temporary_name = lock_path.clone().into_os_string();
    temporary_name.push(".tmp");
    let temporary_path = PathBuf::from(temporary_name);

    let json = serde_json::to_string_pretty(lock)?;
    fs::write(&temporary_path, json)
        .with_context(|| format!("failed to write {}", temporary_path.display()))?;

    #[cfg(windows)]
    let _ = fs::remove_file(&lock_path);

    let result = fs::rename(&temporary_path, &lock_path);
    if result.is_err() {
        let _ = fs::remove_file(&temporary_path);
    }
    result.with_context(|| format!("failed to replace {}", lock_path.display()))
}

/// Reads and validates the lock. `Ok(None)` when the file does not exist.
pub fn read_lock(instance_dir: &Path) -> Result<Option<InstanceLock>> {
    let path = lock_path(instance_dir);
    let text = match fs::read_to_string(&path) {
        Ok(text) => text,
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => return Ok(None),
        Err(error) => {
            return Err(error).with_context(|| format!("failed to read {}", path.display()))
        }
    };

    let lock: InstanceLock =
        serde_json::from_str(&text).with_context(|| format!("invalid {}", path.display()))?;
    lock.validate()?;
    Ok(Some(lock))
}

fn validate_memory(options: &LaunchOptions) -> Result<()> {
    if options.min_memory_mb == 0 {
        bail!("minimum memory must be positive (MB)");
    }
    if options.max_memory_mb == 0 {
        bail!("maximum memory must be positive (MB)");
    }
    if options.min_memory_mb > options.max_memory_mb {
        bail!(
            "minimum memory ({} MB) cannot exceed maximum memory ({} MB)",
            options.min_memory_mb,
            options.max_memory_mb
        );
    }
    Ok(())
}

fn is_valid_instance_id(instance_id: &str) -> bool {
    !instance_id.is_empty()
        && instance_id.len() <= INSTANCE_ID_MAX_LEN
        && !instance_id.starts_with('-')
        && !instance_id.ends_with('-')
        && instance_id.chars().all(|character| {
            character.is_ascii_alphanumeric() || character == '-' || character == '_'
        })
}

fn ensure_valid_instance_id(instance_id: &str) -> Result<()> {
    if is_valid_instance_id(instance_id) {
        Ok(())
    } else {
        bail!("invalid instance id: '{instance_id}'")
    }
}

fn collect_matching(dir: &Path, predicate: &dyn Fn(&Path) -> bool, out: &mut Vec<PathBuf>) {
    let Ok(entries) = fs::read_dir(dir) else {
        return;
    };
    for entry in entries.flatten() {
        let path = entry.path();
        match entry.file_type() {
            Ok(file_type) if file_type.is_dir() => collect_matching(&path, predicate, out),
            Ok(file_type) if file_type.is_file() && predicate(&path) => out.push(path),
            _ => {}
        }
    }
}

fn is_jar(path: &Path) -> bool {
    path.extension()
        .is_some_and(|extension| extension.eq_ignore_ascii_case("jar"))
}

fn is_native(path: &Path) -> bool {
    path.extension().is_some_and(|extension| {
        ["dll", "so", "dylib"]
            .iter()
            .any(|native| extension.eq_ignore_ascii_case(native))
    })
}

fn java_executable(runtime_path: &Path) -> Option<PathBuf> {
    #[cfg(windows)]
    let in_home = runtime_path.join("bin").join("java.exe");
    #[cfg(not(windows))]
    let in_home = runtime_path.join("bin").join("java");

    let candidate = if runtime_path.is_dir() {
        in_home
    } else {
        runtime_path.to_path_buf()
    };
    candidate.is_file().then_some(candidate)
}

fn is_executable(path: &Path) -> bool {
    if !path.is_file() {
        return false;
    }
    #[cfg(unix)]
    {
        use std::os::unix::fs::PermissionsExt;
        path.metadata()
            .map(|metadata| metadata.permissions().mode() & 0o111 != 0)
            .unwrap_or(false)
    }
    #[cfg(not(unix))]
    {
        true
    }
}

/// Explicit `--java` wins; otherwise the first detected runtime with a big
/// enough major version when the manifest requires one.
pub fn resolve_java(required_major: Option<u32>, explicit: Option<&str>) -> Result<PathBuf> {
    if let Some(explicit) = explicit {
        let path = PathBuf::from(explicit);
        if !is_executable(&path) {
            bail!(
                "java executable not found or not executable: {}",
                path.display()
            );
        }
        return Ok(path);
    }

    for runtime in JavaRuntime::detect() {
        let Some(path) = java_executable(Path::new(&runtime.path)) else {
            continue;
        };
        let major = u32::try_from(runtime.major).unwrap_or(0);
        if required_major.is_none_or(|required| major >= required) {
            return Ok(path);
        }
    }

    match required_major {
        Some(required) => bail!(
            "no Java runtime with major version >= {required} found; use --java <path> or install one"
        ),
        None => bail!("no Java runtime found; use --java <path> or install one"),
    }
}

fn remove_lock_if_owned(instance_dir: &Path, pid: i32) {
    if matches!(read_lock(instance_dir), Ok(Some(current)) if current.pid == pid) {
        let _ = fs::remove_file(lock_path(instance_dir));
    }
}

fn now_millis() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map_or(0, |duration| duration.as_millis() as i64)
}

fn wait_for_exit(pid: u32, timeout: Duration) -> bool {
    let deadline = Instant::now() + timeout;
    while Instant::now() < deadline {
        if !is_alive(pid) {
            return true;
        }
        std::thread::sleep(Duration::from_millis(100));
    }
    !is_alive(pid)
}

#[cfg(unix)]
fn is_alive(pid: u32) -> bool {
    let alive = Command::new("kill")
        .args(["-0", &pid.to_string()])
        .stderr(std::process::Stdio::null())
        .status()
        .map(|status| status.success())
        .unwrap_or(false);
    alive && !is_zombie(pid)
}

#[cfg(all(unix, target_os = "linux"))]
fn is_zombie(pid: u32) -> bool {
    fs::read_to_string(format!("/proc/{pid}/stat"))
        .ok()
        .and_then(|stat| {
            stat.rsplit_once(')')
                .map(|(_, rest)| rest.trim_start().starts_with('Z'))
        })
        .unwrap_or(false)
}

#[cfg(all(unix, not(target_os = "linux")))]
fn is_zombie(_pid: u32) -> bool {
    false
}

#[cfg(unix)]
fn terminate(pid: u32) -> Result<()> {
    signal(pid, "-TERM")
}

#[cfg(unix)]
fn force_kill(pid: u32) -> Result<()> {
    signal(pid, "-KILL")
}

#[cfg(unix)]
fn signal(pid: u32, signal: &str) -> Result<()> {
    let status = Command::new("kill")
        .args([signal, &pid.to_string()])
        .status()
        .context("failed to run kill")?;
    if !status.success() {
        bail!("kill {signal} {pid} failed");
    }
    Ok(())
}

#[cfg(windows)]
fn is_alive(pid: u32) -> bool {
    Command::new("tasklist")
        .args(["/FI", &format!("PID eq {pid}"), "/NH"])
        .output()
        .map(|output| String::from_utf8_lossy(&output.stdout).contains(&pid.to_string()))
        .unwrap_or(false)
}

#[cfg(windows)]
fn terminate(pid: u32) -> Result<()> {
    let status = Command::new("taskkill")
        .args(["/PID", &pid.to_string()])
        .status()
        .context("failed to run taskkill")?;
    if !status.success() {
        bail!("taskkill /PID {pid} failed");
    }
    Ok(())
}

#[cfg(windows)]
fn force_kill(pid: u32) -> Result<()> {
    let status = Command::new("taskkill")
        .args(["/PID", &pid.to_string(), "/F"])
        .status()
        .context("failed to run taskkill")?;
    if !status.success() {
        bail!("taskkill /PID {pid} /F failed");
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    struct TempDir(PathBuf);

    impl TempDir {
        fn new(label: &str) -> Self {
            let nanos = SystemTime::now()
                .duration_since(UNIX_EPOCH)
                .unwrap()
                .as_nanos();
            let dir = std::env::temp_dir()
                .join(format!("rdvex-rust-{label}-{}-{nanos}", std::process::id()));
            fs::create_dir_all(&dir).unwrap();
            Self(dir)
        }
    }

    impl Drop for TempDir {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }

    fn write_file(path: &Path, content: &str) {
        if let Some(parent) = path.parent() {
            fs::create_dir_all(parent).unwrap();
        }
        fs::write(path, content).unwrap();
    }

    fn file_name(path: &Path) -> String {
        path.file_name().unwrap().to_string_lossy().into_owned()
    }

    #[test]
    fn classpath_orders_jars_and_ignores_non_jars() {
        let temp = TempDir::new("classpath");
        let minecraft = temp.0.join(MINECRAFT_DIRECTORY_NAME);

        write_file(&minecraft.join("libraries/zeta/two.jar"), "");
        write_file(&minecraft.join("libraries/alpha/one.jar"), "");
        write_file(&minecraft.join("libraries/alpha/readme.txt"), "");
        write_file(&minecraft.join("libraries/natives/lib.so"), "");
        write_file(&minecraft.join("libraries/natives/notes.md"), "");
        write_file(&minecraft.join("versions/1.20/client.jar"), "");
        write_file(&minecraft.join("versions/1.20/client.json"), "");
        write_file(&minecraft.join("natives/lib.dylib"), "");

        let entries = build_classpath(&minecraft);
        let names: Vec<String> = entries.iter().map(|path| file_name(path)).collect();
        assert_eq!(
            names,
            ["one.jar", "two.jar", "client.jar", "lib.so", "lib.dylib"]
        );

        let joined = classpath_to_string(&entries);
        assert!(joined.contains(CLASSPATH_SEPARATOR));
        assert_eq!(joined.split(CLASSPATH_SEPARATOR).count(), entries.len());
        assert!(!joined.contains("readme"));
        assert!(!joined.contains("client.json"));
    }

    #[test]
    fn java_args_place_memory_classpath_before_main_class() {
        let program = vec!["--username".to_string(), "Player".to_string()];
        let args = build_java_args(512, 2048, "a.jar:b.jar", "com.example.Main", &program);

        assert_eq!(args[0], "-Xms512m");
        assert_eq!(args[1], "-Xmx2048m");
        assert_eq!(args[2], "-cp");
        assert_eq!(args[3], "a.jar:b.jar");
        assert_eq!(args[4], "com.example.Main");
        assert_eq!(&args[5..], program.as_slice());
    }

    #[test]
    fn launcher_json_main_class_is_honored() {
        let temp = TempDir::new("mainclass");
        assert_eq!(resolve_main_class(&temp.0), DEFAULT_MAIN_CLASS);

        write_file(
            &temp.0.join("launcher.json"),
            r#"{"mainClass":"net.example.CustomMain"}"#,
        );
        assert_eq!(resolve_main_class(&temp.0), "net.example.CustomMain");

        write_file(&temp.0.join("launcher.json"), r#"{"mainClass":"   "}"#);
        assert_eq!(resolve_main_class(&temp.0), DEFAULT_MAIN_CLASS);
    }

    #[test]
    fn lock_round_trip_uses_csharp_field_names() {
        let temp = TempDir::new("lock");
        let lock = InstanceLock {
            schema_version: LOCK_SCHEMA_VERSION,
            pid: 4242,
            instance_id: "inst-1".to_string(),
            started_at_utc: 1_700_000_000_000,
            executable_path: "/usr/bin/java".to_string(),
        };

        write_lock(&temp.0, &lock).unwrap();

        let raw = fs::read_to_string(lock_path(&temp.0)).unwrap();
        assert!(raw.contains("\"schemaVersion\""));
        assert!(raw.contains("\"instanceId\""));
        assert!(raw.contains("\"startedAtUtc\""));
        assert!(raw.contains("\"executablePath\""));
        assert_eq!(read_lock(&temp.0).unwrap(), Some(lock));
    }

    #[test]
    fn read_lock_rejects_invalid_pid() {
        let temp = TempDir::new("badlock");
        write_file(
            &temp.0.join(LOCK_FILE_NAME),
            r#"{"schemaVersion":1,"pid":0,"instanceId":"x","startedAtUtc":1,"executablePath":"java"}"#,
        );
        assert!(read_lock(&temp.0).is_err());
    }

    #[test]
    fn stop_without_lock_is_not_running() {
        let temp = TempDir::new("nolock");
        fs::create_dir_all(paths::instance_dir(&temp.0, "idle")).unwrap();
        assert!(!stop(&temp.0, "idle").unwrap());
    }

    #[cfg(unix)]
    #[test]
    fn stop_terminates_real_process_and_removes_lock() {
        let temp = TempDir::new("stop");
        let instance_dir = paths::instance_dir(&temp.0, "test-instance");
        fs::create_dir_all(&instance_dir).unwrap();

        let mut child = Command::new("sleep").arg("30").spawn().unwrap();
        let pid = child.id();
        let lock = InstanceLock::new(
            i32::try_from(pid).unwrap(),
            "test-instance",
            Path::new("sleep"),
        );
        write_lock(&instance_dir, &lock).unwrap();

        assert!(stop(&temp.0, "test-instance").unwrap());
        assert_eq!(child.wait().unwrap().code(), None);

        let status = Command::new("kill")
            .args(["-0", &pid.to_string()])
            .stderr(std::process::Stdio::null())
            .status()
            .unwrap();
        assert!(!status.success());
        assert!(!lock_path(&instance_dir).exists());
    }
}
