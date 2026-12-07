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
use std::io::Write;
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

/// Executable owner file inside the instance directory.
pub const LOCK_FILE_NAME: &str = "instance.lock";
/// Reservation file created before spawning, matching the C# service.
pub const LAUNCH_LOCK_FILE_NAME: &str = "instance.launch.lock";
/// Game directory inside the instance directory.
pub const MINECRAFT_DIRECTORY_NAME: &str = ".minecraft";
/// Fallback when `launcher.json` does not name a main class.
pub const DEFAULT_MAIN_CLASS: &str = "net.minecraft.client.main.Main";
pub const DEFAULT_MIN_MEMORY_MB: u32 = 1024;
pub const DEFAULT_MAX_MEMORY_MB: u32 = 4096;
pub const LOCK_SCHEMA_VERSION: u32 = 1;
/// Grace period between SIGTERM and SIGKILL (same value as the C# service).
pub const STOP_TIMEOUT: Duration = Duration::from_secs(5);
/// A launch reservation younger than this belongs to a live launch attempt.
pub const LAUNCH_RESERVATION_LIFETIME: Duration = Duration::from_secs(120);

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
/// `started_at_utc` is an ISO 8601 timestamp with 7 fractional digits and a
/// `+00:00` offset, the exact shape `System.Text.Json` writes for a
/// `DateTimeOffset` (the C# reader rejects anything else as a corrupt lock).
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct InstanceLock {
    pub schema_version: u32,
    pub pid: i32,
    pub instance_id: String,
    pub started_at_utc: String,
    pub executable_path: String,
}

impl InstanceLock {
    pub fn new(pid: i32, instance_id: &str, executable_path: &Path) -> Self {
        Self {
            schema_version: LOCK_SCHEMA_VERSION,
            pid,
            instance_id: instance_id.to_string(),
            started_at_utc: format_iso8601_utc(SystemTime::now()),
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
        if self.started_at_utc.trim().is_empty() {
            bail!("instance.lock without startedAtUtc");
        }
        if self.executable_path.trim().is_empty() {
            bail!("instance.lock without executablePath");
        }
        Ok(())
    }
}

/// Contents of `<instance>/instance.launch.lock`, matching the C# `LaunchReservation`.
///
/// The C# reader binds the PascalCase property names and never sets a naming
/// policy, so this file must keep `Pid` / `StartedAtUtc` exactly.
#[derive(Debug, Serialize)]
struct LaunchReservation<'a> {
    #[serde(rename = "Pid")]
    pid: u32,
    #[serde(rename = "StartedAtUtc")]
    started_at_utc: &'a str,
}

/// Removes the launch reservation when `launch` returns, on success and on any
/// spawn/JVM early-exit failure.
#[derive(Debug)]
struct LaunchReservationGuard {
    path: PathBuf,
}

impl Drop for LaunchReservationGuard {
    fn drop(&mut self) {
        let _ = fs::remove_file(&self.path);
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

    ensure_not_running(&instance_dir, instance_id)?;
    let _launch_lock = acquire_launch_lock(&instance_dir)?;

    // Validate the classpath before paying for Java resolution: an empty one
    // means every JVM would die with "Could not find or load main class".
    let classpath = classpath_to_string(&build_classpath(&minecraft_dir));
    if classpath.is_empty() {
        bail!(
            "no jars found in {}; the instance is incomplete",
            minecraft_dir.display()
        );
    }

    let java = resolve_java(manifest.java_major_version, options.java_path.as_deref())?;
    let main_class = resolve_main_class(&instance_dir);
    let args = build_java_args(
        options.min_memory_mb,
        options.max_memory_mb,
        &classpath,
        &main_class,
        &options.arguments,
    );

    // Detached stdio: the launcher exits immediately, so the JVM must not hold
    // the caller's terminal or a closed pipe.
    let mut child = Command::new(&java)
        .args(&args)
        .current_dir(&instance_dir)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()
        .with_context(|| format!("failed to start {}", java.display()))?;

    // A JVM that dies on startup (bad classpath, wrong Java) must not leave a
    // lock pointing at a dead PID.
    if let Some(status) = wait_for_early_exit(&mut child) {
        match status.code() {
            Some(code) => bail!("Java process exited immediately with code {code}"),
            None => bail!("Java process exited immediately ({status})"),
        }
    }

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

    // Detach: the game must outlive this CLI process. `_launch_lock` drops here
    // too, removing the reservation now that instance.lock is on disk.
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

    let lock = match read_lock(&instance_dir) {
        Ok(Some(lock)) => lock,
        Ok(None) => return Ok(false),
        Err(error) => {
            // A malformed lock proves nothing; dropping it lets the next launch
            // proceed instead of blocking forever.
            eprintln!(
                "warning: discarding unreadable {}: {error:#}",
                lock_path(&instance_dir).display()
            );
            let _ = fs::remove_file(lock_path(&instance_dir));
            return Ok(false);
        }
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

    #[cfg(target_os = "linux")]
    if executable_mismatch(&lock.executable_path, pid) {
        eprintln!(
            "warning: PID {pid} is not the JVM recorded in {} (recycled PID); lock removed",
            lock_path(&instance_dir).display()
        );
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

    // An unparsable/unknown runtime (major 0) never satisfies "any Java".
    let minimum = required_major.unwrap_or(1);
    for runtime in JavaRuntime::detect() {
        let Some(path) = java_executable(Path::new(&runtime.path)) else {
            continue;
        };
        let major = u32::try_from(runtime.major).unwrap_or(0);
        if major >= minimum {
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

/// Refuses to launch over a live JVM. A corrupt lock is not proof of anything,
/// so it is reported and the launch proceeds (same trade-off as the C# service).
fn ensure_not_running(instance_dir: &Path, instance_id: &str) -> Result<()> {
    match read_lock(instance_dir) {
        Ok(Some(lock)) if lock.pid > 1 && u32::try_from(lock.pid).is_ok_and(is_alive) => {
            bail!(
                "Instance '{instance_id}' is already running (pid {}).",
                lock.pid
            );
        }
        Ok(_) => Ok(()),
        Err(error) => {
            eprintln!(
                "warning: ignoring unreadable {}: {error:#}",
                lock_path(instance_dir).display()
            );
            Ok(())
        }
    }
}

/// Creates `instance.launch.lock` exclusively. A fresh reservation means another
/// launcher is between its "is it running?" check and `spawn`; a stale one is
/// removed and the creation retried once, like the C# service.
fn acquire_launch_lock(instance_dir: &Path) -> Result<LaunchReservationGuard> {
    let path = instance_dir.join(LAUNCH_LOCK_FILE_NAME);
    let started_at_utc = format_iso8601_utc(SystemTime::now());

    match try_create_launch_lock(&path, &started_at_utc) {
        Ok(()) => Ok(LaunchReservationGuard { path }),
        Err(error) if error.kind() == std::io::ErrorKind::AlreadyExists => {
            if launch_lock_is_fresh(&path) {
                bail!("another launch is already in progress for this instance");
            }
            fs::remove_file(&path)
                .with_context(|| format!("failed to discard stale {}", path.display()))?;
            try_create_launch_lock(&path, &started_at_utc)
                .with_context(|| format!("failed to create {}", path.display()))?;
            Ok(LaunchReservationGuard { path })
        }
        Err(error) => Err(error).with_context(|| format!("failed to create {}", path.display())),
    }
}

fn try_create_launch_lock(path: &Path, started_at_utc: &str) -> std::io::Result<()> {
    let mut file = fs::OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(path)?;
    let reservation = LaunchReservation {
        pid: std::process::id(),
        started_at_utc,
    };
    let json = serde_json::to_string_pretty(&reservation).map_err(std::io::Error::other)?;
    file.write_all(json.as_bytes())
}

/// Age comes from mtime: a reservation truncated by a crash has no trustworthy
/// JSON. Unknown age is treated as fresh, never as permission to start a JVM.
fn launch_lock_is_fresh(path: &Path) -> bool {
    let Ok(modified) = fs::metadata(path).and_then(|metadata| metadata.modified()) else {
        return true;
    };
    SystemTime::now()
        .duration_since(modified)
        .map_or(true, |age| age < LAUNCH_RESERVATION_LIFETIME)
}

/// Polls a freshly spawned child for up to 500 ms; `Some` means it already died.
fn wait_for_early_exit(child: &mut std::process::Child) -> Option<std::process::ExitStatus> {
    let deadline = Instant::now() + Duration::from_millis(500);
    loop {
        match child.try_wait() {
            Ok(Some(status)) => return Some(status),
            Ok(None) => {}
            Err(_) => return None,
        }
        if Instant::now() >= deadline {
            return None;
        }
        std::thread::sleep(Duration::from_millis(100));
    }
}

/// True only when the live process proves it is not the recorded executable.
#[cfg(target_os = "linux")]
fn executable_mismatch(expected: &str, pid: u32) -> bool {
    let expected = Path::new(expected);
    if !expected.exists() {
        return false;
    }
    let Ok(actual) = fs::read_link(format!("/proc/{pid}/exe")) else {
        return false;
    };
    let expected = fs::canonicalize(expected).unwrap_or_else(|_| expected.to_path_buf());
    let actual = fs::canonicalize(&actual).unwrap_or(actual);
    expected != actual
}

/// ISO 8601 UTC with 7 fractional digits and `+00:00`, matching .NET's
/// `DateTimeOffset` "O" format.
fn format_iso8601_utc(time: SystemTime) -> String {
    let duration = time.duration_since(UNIX_EPOCH).unwrap_or_default();
    let seconds = duration.as_secs();
    let days = i64::try_from(seconds / 86_400).unwrap_or(0);
    let time_of_day = seconds % 86_400;
    let (year, month, day) = civil_from_days(days);
    let fraction = duration.subsec_nanos() / 100;

    format!(
        "{year:04}-{month:02}-{day:02}T{:02}:{:02}:{:02}.{fraction:07}+00:00",
        time_of_day / 3600,
        (time_of_day % 3600) / 60,
        time_of_day % 60
    )
}

/// Days since 1970-01-01 to a civil date (Howard Hinnant's `civil_from_days`).
fn civil_from_days(days: i64) -> (i64, u32, u32) {
    let shifted = days + 719_468;
    let era = if shifted >= 0 {
        shifted
    } else {
        shifted - 146_096
    } / 146_097;
    let day_of_era = (shifted - era * 146_097) as u64;
    let year_of_era =
        (day_of_era - day_of_era / 1_460 + day_of_era / 36_524 - day_of_era / 146_096) / 365;
    let year = year_of_era as i64 + era * 400;
    let day_of_year = day_of_era - (365 * year_of_era + year_of_era / 4 - year_of_era / 100);
    let month_prime = (5 * day_of_year + 2) / 153;
    let day = (day_of_year - (153 * month_prime + 2) / 5 + 1) as u32;
    let month = if month_prime < 10 {
        month_prime + 3
    } else {
        month_prime - 9
    } as u32;

    (if month <= 2 { year + 1 } else { year }, month, day)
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

#[cfg(target_os = "linux")]
fn is_alive(pid: u32) -> bool {
    let proc_dir = PathBuf::from(format!("/proc/{pid}"));
    if !proc_dir.exists() {
        return false;
    }
    match fs::read_to_string(proc_dir.join("stat")) {
        Ok(stat) => process_state(&stat).is_some_and(|state| state != 'Z' && state != 'X'),
        // hidepid or a racing exit: existence is the best answer available.
        Err(_) => true,
    }
}

/// Third field of `/proc/<pid>/stat`, after the parenthesized command name.
#[cfg(target_os = "linux")]
fn process_state(stat: &str) -> Option<char> {
    let (_, rest) = stat.rsplit_once(')')?;
    rest.trim_start().chars().next()
}

#[cfg(all(unix, not(target_os = "linux")))]
fn is_alive(pid: u32) -> bool {
    match Command::new("kill").args(["-0", &pid.to_string()]).output() {
        Ok(output) if output.status.success() => true,
        // Another user's process answers EPERM: it exists, we just cannot signal it.
        Ok(output) => String::from_utf8_lossy(&output.stderr)
            .to_lowercase()
            .contains("not permitted"),
        Err(_) => false,
    }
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
        .args(["/FI", &format!("PID eq {pid}"), "/NH", "/FO", "CSV"])
        .output()
        .map(|output| tasklist_contains_pid(&String::from_utf8_lossy(&output.stdout), pid))
        .unwrap_or(false)
}

/// Matches the PID column exactly; a substring match would accept PID 12345
/// when looking for 1234.
#[cfg(any(windows, test))]
fn tasklist_contains_pid(output: &str, pid: u32) -> bool {
    output.lines().any(|line| {
        line.split(',')
            .nth(1)
            .map(|field| field.trim().trim_matches('"'))
            .and_then(|field| field.parse::<u32>().ok())
            == Some(pid)
    })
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
            started_at_utc: "2026-12-07T06:05:00.0000000+00:00".to_string(),
            executable_path: "/usr/bin/java".to_string(),
        };

        write_lock(&temp.0, &lock).unwrap();

        let raw = fs::read_to_string(lock_path(&temp.0)).unwrap();
        assert!(raw.contains("\"schemaVersion\": 1"));
        assert!(raw.contains("\"instanceId\""));
        assert!(raw.contains("\"startedAtUtc\": \"2026-12-07T06:05:00.0000000+00:00\""));
        assert!(raw.contains("\"executablePath\""));
        assert_eq!(read_lock(&temp.0).unwrap(), Some(lock));
    }

    #[test]
    fn started_at_utc_matches_dotnet_o_format() {
        assert_eq!(
            format_iso8601_utc(UNIX_EPOCH),
            "1970-01-01T00:00:00.0000000+00:00"
        );
        assert_eq!(
            format_iso8601_utc(UNIX_EPOCH + Duration::from_secs(1_700_000_000)),
            "2023-11-14T22:13:20.0000000+00:00"
        );
        assert_eq!(
            format_iso8601_utc(
                UNIX_EPOCH + Duration::from_secs(1_700_000_000) + Duration::from_nanos(123_456_789)
            ),
            "2023-11-14T22:13:20.1234567+00:00"
        );
    }

    #[test]
    fn csharp_lock_json_deserializes() {
        let json = r#"{
  "schemaVersion": 1,
  "pid": 4242,
  "instanceId": "inst-1",
  "startedAtUtc": "2026-12-07T06:05:00.0000000+00:00",
  "executablePath": "/usr/bin/java"
}"#;
        let lock: InstanceLock = serde_json::from_str(json).unwrap();
        lock.validate().unwrap();
        assert_eq!(lock.started_at_utc, "2026-12-07T06:05:00.0000000+00:00");
    }

    #[test]
    fn launch_refuses_live_instance_lock() {
        let temp = TempDir::new("running");
        let instance_dir = paths::instance_dir(&temp.0, "busy");
        fs::create_dir_all(&instance_dir).unwrap();

        let pid = i32::try_from(std::process::id()).unwrap();
        let lock = InstanceLock::new(pid, "busy", Path::new("java"));
        write_lock(&instance_dir, &lock).unwrap();

        let error = ensure_not_running(&instance_dir, "busy").unwrap_err();
        assert_eq!(
            error.to_string(),
            format!("Instance 'busy' is already running (pid {pid}).")
        );
    }

    #[test]
    fn unreadable_instance_lock_does_not_block_launch() {
        let temp = TempDir::new("corruptlock");
        let instance_dir = paths::instance_dir(&temp.0, "broken");
        write_file(&instance_dir.join(LOCK_FILE_NAME), "{not json");

        ensure_not_running(&instance_dir, "broken").unwrap();
    }

    #[test]
    fn read_lock_rejects_invalid_pid() {
        let temp = TempDir::new("badlock");
        write_file(
            &temp.0.join(LOCK_FILE_NAME),
            r#"{"schemaVersion":1,"pid":0,"instanceId":"x","startedAtUtc":"2026-12-07T06:05:00.0000000+00:00","executablePath":"java"}"#,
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

    #[test]
    fn fresh_launch_lock_blocks_a_second_launch() {
        let temp = TempDir::new("freshlaunchlock");
        let instance_dir = temp.0.join("instance");
        fs::create_dir_all(&instance_dir).unwrap();
        write_file(&instance_dir.join(LAUNCH_LOCK_FILE_NAME), "{}");

        let error = acquire_launch_lock(&instance_dir).unwrap_err();
        assert!(error
            .to_string()
            .contains("another launch is already in progress"));
        assert!(instance_dir.join(LAUNCH_LOCK_FILE_NAME).exists());
    }

    #[test]
    fn stale_launch_lock_is_discarded_and_recreated() {
        let temp = TempDir::new("stalelaunchlock");
        let instance_dir = temp.0.join("instance");
        fs::create_dir_all(&instance_dir).unwrap();
        let reservation = instance_dir.join(LAUNCH_LOCK_FILE_NAME);
        write_file(&reservation, "{}");

        let file = fs::OpenOptions::new()
            .write(true)
            .open(&reservation)
            .unwrap();
        file.set_modified(SystemTime::now() - Duration::from_secs(180))
            .unwrap();
        drop(file);

        let guard = acquire_launch_lock(&instance_dir).unwrap();
        let raw = fs::read_to_string(&reservation).unwrap();
        assert!(raw.contains("\"Pid\":"));
        assert!(raw.contains("\"StartedAtUtc\": \""));

        drop(guard);
        assert!(!reservation.exists());
    }

    #[test]
    fn stop_discards_malformed_lock_and_reports_not_running() {
        let temp = TempDir::new("malformedlock");
        let instance_dir = paths::instance_dir(&temp.0, "broken");
        write_file(&instance_dir.join(LOCK_FILE_NAME), "{not json");

        assert!(!stop(&temp.0, "broken").unwrap());
        assert!(!lock_path(&instance_dir).exists());
    }

    #[test]
    fn launch_refuses_empty_classpath() {
        let temp = TempDir::new("emptyclasspath");
        let instance_dir = paths::instance_dir(&temp.0, "empty");
        write_file(
            &instance_dir.join("instance.json"),
            r#"{"schemaVersion":1,"files":[]}"#,
        );
        fs::create_dir_all(instance_dir.join(MINECRAFT_DIRECTORY_NAME)).unwrap();

        let error = launch(&temp.0, "empty", &LaunchOptions::default()).unwrap_err();
        assert!(error.to_string().contains("no jars found"));
        assert!(!instance_dir.join(LAUNCH_LOCK_FILE_NAME).exists());
    }

    #[cfg(unix)]
    #[test]
    fn launch_reports_immediate_jvm_exit_without_writing_lock() {
        use std::os::unix::fs::PermissionsExt;

        let temp = TempDir::new("earlyexit");
        let instance_dir = paths::instance_dir(&temp.0, "crash");
        write_file(
            &instance_dir.join("instance.json"),
            r#"{"schemaVersion":1,"files":[]}"#,
        );
        write_file(&instance_dir.join(".minecraft/versions/1.0/client.jar"), "");

        let fake_java = temp.0.join("fake-java.sh");
        write_file(&fake_java, "#!/bin/sh\nexit 1\n");
        fs::set_permissions(&fake_java, fs::Permissions::from_mode(0o755)).unwrap();

        let options = LaunchOptions {
            java_path: Some(fake_java.to_string_lossy().into_owned()),
            ..LaunchOptions::default()
        };
        let error = launch(&temp.0, "crash", &options).unwrap_err();

        assert!(error.to_string().contains("exited immediately"));
        assert!(error.to_string().contains('1'));
        assert!(!lock_path(&instance_dir).exists());
        assert!(!instance_dir.join(LAUNCH_LOCK_FILE_NAME).exists());
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn stop_does_not_kill_a_recycled_pid() {
        let temp = TempDir::new("recycledpid");
        let instance_dir = paths::instance_dir(&temp.0, "recycled");
        fs::create_dir_all(&instance_dir).unwrap();

        let mut child = Command::new("sleep").arg("30").spawn().unwrap();
        let pid = child.id();
        let expected = std::env::current_exe().unwrap();
        let lock = InstanceLock::new(i32::try_from(pid).unwrap(), "recycled", &expected);
        write_lock(&instance_dir, &lock).unwrap();

        assert!(!stop(&temp.0, "recycled").unwrap());
        assert!(child.try_wait().unwrap().is_none(), "sleep was killed");
        assert!(!lock_path(&instance_dir).exists());

        let _ = child.kill();
        let _ = child.wait();
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn linux_process_state_handles_parens_in_command_name() {
        assert_eq!(process_state("42 (a) b) S 1 2"), Some('S'));
        assert_eq!(process_state("42 (java) Z 1"), Some('Z'));
        assert_eq!(process_state("garbage"), None);
    }

    #[test]
    fn tasklist_matches_the_exact_pid_field() {
        let output = "\"java.exe\",\"1234\",\"Console\",\"1\",\"100.000 K\"\n\
                      \"java.exe\",\"12345\",\"Console\",\"1\",\"1 K\"";
        assert!(tasklist_contains_pid(output, 1234));
        assert!(!tasklist_contains_pid(output, 123));
        assert!(!tasklist_contains_pid(output, 99));
        assert!(!tasklist_contains_pid("", 1234));
    }
}
