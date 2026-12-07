//! CLI entry point for Rdvex Rust launcher
///
/// Provides command-line interface without external dependencies like clap.
/// Supports --data-dir, --help, --version, check-java, and list commands.
use rdvex_rust::{java, paths};
use std::env;
use std::process;

/// Command-line arguments
#[derive(Debug)]
struct Args {
    /// Global --data-dir option
    #[allow(dead_code)]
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
}

impl Args {
    /// Parse command-line arguments
    fn parse() -> Self {
        let args: Vec<String> = env::args().skip(1).collect();
        let mut data_dir = None;
        let mut command = None;
        let mut help = false;
        let mut version = false;

        let mut i = 0;
        while i < args.len() {
            match args[i].as_str() {
                "--data-dir" => {
                    i += 1;
                    if i < args.len() {
                        data_dir = Some(args[i].clone());
                    }
                }
                "--help" | "-h" => {
                    help = true;
                }
                "--version" | "-v" => {
                    version = true;
                }
                "check-java" => {
                    command = Some(Command::CheckJava);
                }
                "list" => {
                    command = Some(Command::List);
                }
                _ => {}
            }
            i += 1;
        }

        Self {
            data_dir,
            command,
            help,
            version,
        }
    }
}

fn main() {
    let args = Args::parse();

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
            list_instances();
        }
        None => {
            // No command, show help
            print_help();
        }
    }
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

fn list_instances() {
    // List instances in the data directory
    let data_dir = paths::resolve_data_dir(None, None).unwrap_or_default();

    if !data_dir.exists() {
        eprintln!("Data directory does not exist: {}", data_dir.display());
        process::exit(1);
    }

    let count = std::fs::read_dir(&data_dir)
        .map(|entries| {
            entries
                .filter_map(|e| e.ok())
                .filter(|entry| entry.file_type().map(|ft| ft.is_dir()).unwrap_or(false))
                .count()
        })
        .unwrap_or(0);

    if count == 0 {
        println!("No instances found");
    } else {
        println!("Found {} instance(s)", count);
    }
}
