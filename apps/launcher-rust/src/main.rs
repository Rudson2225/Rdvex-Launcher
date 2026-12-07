//! CLI entry point for Rdvex Rust launcher
///
/// Provides command-line interface without external dependencies like clap.
/// Supports --data-dir, --help, --version, check-java, list, launch and stop.
use anyhow::{bail, Context, Result};
use rdvex_rust::launch::{self, LaunchOptions, DEFAULT_MAX_MEMORY_MB, DEFAULT_MIN_MEMORY_MB};
use rdvex_rust::{java, paths};
use std::env;
use std::path::PathBuf;
use std::process;

/// Command-line arguments
#[derive(Debug)]
struct Args {
    /// Global --data-dir option
    data_dir: Option<String>,
    /// Subcommand
    command: Option<Command>,
    /// Help flag
    help: bool,
    /// Version flag
    version: bool,
}

/// Available subcommands
#[derive(Debug)]
enum Command {
    CheckJava,
    List,
    Launch {
        instance_id: String,
        options: LaunchOptions,
    },
    Stop {
        instance_id: String,
    },
}

impl Args {
    /// Parse command-line arguments
    fn parse() -> Result<Self> {
        let mut args = env::args().skip(1);
        let mut parsed = Self {
            data_dir: None,
            command: None,
            help: false,
            version: false,
        };

        while let Some(arg) = args.next() {
            match arg.as_str() {
                "--data-dir" => parsed.data_dir = Some(next_value(&mut args, "--data-dir")?),
                "--help" | "-h" => parsed.help = true,
                "--version" | "-v" => parsed.version = true,
                "check-java" => parsed.command = Some(Command::CheckJava),
                "list" => parsed.command = Some(Command::List),
                "launch" => parsed.command = Some(parse_launch(&mut args, &mut parsed.data_dir)?),
                "stop" => parsed.command = Some(parse_stop(&mut args, &mut parsed.data_dir)?),
                other => bail!("unknown argument: {other}"),
            }
        }

        Ok(parsed)
    }
}

fn next_value(args: &mut impl Iterator<Item = String>, flag: &str) -> Result<String> {
    args.next()
        .with_context(|| format!("{flag} requires a value"))
}

fn parse_memory(args: &mut impl Iterator<Item = String>, flag: &str) -> Result<u32> {
    let value = next_value(args, flag)?;
    value
        .parse()
        .with_context(|| format!("{flag} expects a positive integer (MB), got '{value}'"))
}

fn parse_launch(
    args: &mut impl Iterator<Item = String>,
    data_dir: &mut Option<String>,
) -> Result<Command> {
    let instance_id = args.next().context("launch requires <instance-id>")?;
    let mut options = LaunchOptions::default();

    while let Some(arg) = args.next() {
        match arg.as_str() {
            "--min-mem" => options.min_memory_mb = parse_memory(args, "--min-mem")?,
            "--max-mem" => options.max_memory_mb = parse_memory(args, "--max-mem")?,
            "--java" => options.java_path = Some(next_value(args, "--java")?),
            "--arg" => options.arguments.push(next_value(args, "--arg")?),
            "--data-dir" => *data_dir = Some(next_value(args, "--data-dir")?),
            other => bail!("unknown argument for launch: {other}"),
        }
    }

    Ok(Command::Launch {
        instance_id,
        options,
    })
}

fn parse_stop(
    args: &mut impl Iterator<Item = String>,
    data_dir: &mut Option<String>,
) -> Result<Command> {
    let instance_id = args.next().context("stop requires <instance-id>")?;

    while let Some(arg) = args.next() {
        match arg.as_str() {
            "--data-dir" => *data_dir = Some(next_value(args, "--data-dir")?),
            other => bail!("unknown argument for stop: {other}"),
        }
    }

    Ok(Command::Stop { instance_id })
}

fn main() {
    let args = match Args::parse() {
        Ok(args) => args,
        Err(error) => fail(&error, 2),
    };

    if args.help {
        print_help();
        return;
    }

    if args.version {
        println!("rdvex-rust v0.1.0");
        return;
    }

    match args.command {
        Some(Command::CheckJava) => {
            check_java();
        }
        Some(Command::List) => {
            list_instances(args.data_dir.as_deref());
        }
        Some(Command::Launch {
            instance_id,
            options,
        }) => {
            let data_dir = resolve_data_dir(args.data_dir.as_deref());
            match launch::launch(&data_dir, &instance_id, &options) {
                Ok(pid) => println!("{pid}"),
                Err(error) => fail(&error, 1),
            }
        }
        Some(Command::Stop { instance_id }) => {
            let data_dir = resolve_data_dir(args.data_dir.as_deref());
            match launch::stop(&data_dir, &instance_id) {
                Ok(true) => println!("Stopped instance '{instance_id}'"),
                Ok(false) => println!("Instance '{instance_id}' is not running"),
                Err(error) => fail(&error, 1),
            }
        }
        None => {
            // No command, show help
            print_help();
        }
    }
}

fn fail(error: &anyhow::Error, code: i32) -> ! {
    eprintln!("error: {error:#}");
    process::exit(code)
}

fn print_help() {
    println!("Rdvex Launcher Rust CLI");
    println!("=======================");
    println!();
    println!("Usage: rdvex-rust [OPTIONS] [COMMAND]");
    println!();
    println!("Options:");
    println!("  --data-dir DIR    Set custom data directory");
    println!("  --help            Show this help message");
    println!("  --version         Show version");
    println!();
    println!("Commands:");
    println!("  check-java        Check Java runtime availability");
    println!("  list              List installed instances");
    println!("  launch <instance-id> [OPTIONS]");
    println!("                    Launch an instance without waiting for the game");
    println!("    --min-mem MB    Initial JVM heap (-Xms), default {DEFAULT_MIN_MEMORY_MB}");
    println!("    --max-mem MB    Maximum JVM heap (-Xmx), default {DEFAULT_MAX_MEMORY_MB}");
    println!("    --java PATH     Java executable to use");
    println!("    --arg ARG       Extra program argument (repeatable)");
    println!("  stop <instance-id>");
    println!("                    Stop the instance recorded in instance.lock");
}

fn resolve_data_dir(cli_data_dir: Option<&str>) -> PathBuf {
    let env_dir = env::var("RDVEX_DATA_DIR").ok();
    match paths::resolve_data_dir(env_dir.as_deref(), cli_data_dir) {
        Ok(data_dir) => data_dir,
        Err(error) => fail(&error, 1),
    }
}

fn check_java() {
    let runtimes = java::JavaRuntime::detect();

    if runtimes.is_empty() {
        eprintln!("No Java runtimes found");
        process::exit(1);
    }

    println!("Detected Java runtimes:");
    for (i, rt) in runtimes.iter().enumerate() {
        println!(
            "  {}: path={}, version={}, major={}, vendor={}",
            i + 1,
            rt.path,
            rt.version,
            rt.major,
            rt.vendor
        );
    }
}

fn list_instances(cli_data_dir: Option<&str>) {
    let data_dir = resolve_data_dir(cli_data_dir);
    let instances_dir = paths::instances_dir(&data_dir);

    let mut names: Vec<String> = std::fs::read_dir(&instances_dir)
        .map(|entries| {
            entries
                .filter_map(|entry| entry.ok())
                .filter(|entry| entry.file_type().map(|ft| ft.is_dir()).unwrap_or(false))
                .filter_map(|entry| entry.file_name().into_string().ok())
                .collect()
        })
        .unwrap_or_default();
    names.sort();

    if names.is_empty() {
        println!("No instances found");
    } else {
        println!("Found {} instance(s):", names.len());
        for name in names {
            println!("  {name}");
        }
    }
}
