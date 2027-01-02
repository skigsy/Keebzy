mod activity;
mod cdp;
mod colors;
mod desktop;
mod host;
mod host_reviews;
mod mcp;
mod mode;
mod policy;
mod setup;
mod state;
#[cfg(unix)]
mod unix;

use std::{env, path::PathBuf, process::ExitCode};

const USAGE: &str = "keebzy --version
keebzy install [both|browser|desktop] [--browser extension|cdp] [--cdp-url WS] [--root DIR] [--label NAME] [--json]
keebzy upgrade [--root DIR] [--json]
keebzy doctor [--root DIR] [--json]
keebzy config [set protected-apps|blocked-sites|browser-transport|cdp-url VALUE] [--root DIR] [--json]
keebzy mode [show | set autopilot|copilot|passenger|inherit [default | integration NAME | session KEY]] [--root DIR] [--json]
keebzy settings [show | set <key> <value> | badge <agent-key> <color|inherit> | shuffle] [--root DIR] [--json]
keebzy remove [--root DIR] [--json]
keebzy mcp [--client NAME] [--root DIR]";

type Parsed = (Vec<String>, Vec<(String, String)>);

/// `--name value` options. Every other argument stays positional.
fn options(args: &[String], allowed: &[&str]) -> Result<Parsed, String> {
    let (mut positional, mut named) = (Vec::new(), Vec::new());
    let mut it = args.iter();
    while let Some(arg) = it.next() {
        if let Some(name) = arg.strip_prefix("--") {
            if !allowed.contains(&name) {
                return Err(USAGE.into());
            }
            named.push((name.to_owned(), it.next().ok_or(USAGE)?.clone()));
        } else {
            positional.push(arg.clone());
        }
    }
    Ok((positional, named))
}

fn get(named: &[(String, String)], name: &str) -> Option<String> {
    named
        .iter()
        .rev()
        .find(|(n, _)| n == name)
        .map(|(_, v)| v.clone())
}

fn run(mut args: Vec<String>) -> Result<(), String> {
    let json = args.iter().any(|a| a == "--json");
    if json {
        args.retain(|a| a != "--json");
    }
    let Some(command) = args.first().cloned() else {
        println!("{USAGE}");
        return Ok(());
    };
    let rest = &args[1..];
    let print = |value: serde_json::Value, text: String| {
        if json {
            println!("{value}");
        } else {
            println!("{text}");
        }
    };
    match command.as_str() {
        "--help" | "-h" => println!("{USAGE}"),
        "--version" | "-V" | "version" => {
            if json {
                println!(
                    "{}",
                    serde_json::json!({"name": "keebzy", "version": env!("CARGO_PKG_VERSION")})
                );
            } else {
                println!("keebzy {}", env!("CARGO_PKG_VERSION"));
            }
        }
        "install" => {
            let (mode, named) =
                options(rest, &["root", "label", "host-name", "browser", "cdp-url"])?;
            let mode = match mode.as_slice() {
                [] => "both".to_owned(),
                [m] => m.clone(),
                _ => return Err(USAGE.into()),
            };
            let label = match get(&named, "label") {
                Some(raw) => Some(
                    state::label(&raw)
                        .ok_or("The label needs at least one printable character.")?,
                ),
                None => None,
            };
            let browser_transport = get(&named, "browser").unwrap_or_else(|| "extension".into());
            let opts = setup::Options {
                root: get(&named, "root").map(PathBuf::from),
                host: get(&named, "host-name").unwrap_or_else(|| setup::DEFAULT_HOST.into()),
                label,
                browser_transport,
                cdp_url: get(&named, "cdp-url"),
            };
            let done = setup::install(&mode, opts)?;
            print(done.clone(), setup::describe_install(&done));
        }
        "upgrade" => {
            let (extra, named) = options(rest, &["root"])?;
            if !extra.is_empty() {
                return Err(USAGE.into());
            }
            let report = setup::upgrade(get(&named, "root").map(PathBuf::from))?;
            print(report.clone(), setup::describe_upgrade(&report));
        }
        "config" => {
            let (extra, named) = options(rest, &["root"])?;
            let change = match extra.as_slice() {
                [] => None,
                [op, key, value] if op == "set" => Some((key.as_str(), value.as_str())),
                _ => return Err(USAGE.into()),
            };
            let report = setup::config(get(&named, "root").map(PathBuf::from), change)?;
            print(report.clone(), setup::describe_config(&report));
        }
        "mode" => {
            let (extra, named) = options(rest, &["root"])?;
            let report = mode::mode(get(&named, "root").map(PathBuf::from), &extra)?;
            print(report.clone(), mode::describe_mode(&report));
        }
        "settings" => {
            let (extra, named) = options(rest, &["root"])?;
            let report = mode::settings(get(&named, "root").map(PathBuf::from), &extra)?;
            print(report.clone(), mode::describe_settings(&report));
        }
        "verify" => {
            let (extra, named) = options(rest, &["root"])?;
            if !extra.is_empty() {
                return Err(USAGE.into());
            }
            let report = setup::verify(get(&named, "root").map(PathBuf::from))?;
            print(report.clone(), setup::describe_checks(&report));
            if report["ok"] != true {
                return Err("Verification failed.".into());
            }
        }
        "doctor" => {
            let (extra, named) = options(rest, &["root"])?;
            if !extra.is_empty() {
                return Err(USAGE.into());
            }
            let report = setup::doctor(get(&named, "root").map(PathBuf::from));
            print(report.clone(), setup::describe_doctor(&report));
            if report["ok"] != true {
                return Err("Some checks need attention.".into());
            }
        }
        "remove" => {
            let (extra, named) = options(rest, &["root"])?;
            if !extra.is_empty() {
                return Err(USAGE.into());
            }
            let report = setup::remove(get(&named, "root").map(PathBuf::from))?;
            print(report.clone(), setup::describe_removal(&report));
        }
        "mcp" => {
            let (extra, named) = options(rest, &["client", "root"])?;
            if !extra.is_empty() {
                return Err(USAGE.into());
            }
            let root = match get(&named, "root") {
                Some(dir) => state::Root(PathBuf::from(dir)),
                None => state::Root::of_exe().map_err(|e| e.to_string())?,
            };
            let client = get(&named, "client").and_then(|c| state::label(&c));
            mcp::run(root, client).map_err(|e| e.to_string())?;
        }
        _ => return Err(USAGE.into()),
    }
    Ok(())
}

fn main() -> ExitCode {
    #[cfg(unix)]
    // SAFETY: set once before starting threads. Children inherit private creation modes.
    unsafe {
        libc::umask(0o077);
    }
    let args: Vec<String> = env::args().skip(1).collect();
    // The browser starts the host with the extension origin and nothing we control.
    if let Some(origin) = args
        .first()
        .filter(|a| a.starts_with("chrome-extension://"))
    {
        return match host::run(origin) {
            Ok(()) => ExitCode::SUCCESS,
            Err(_) => ExitCode::FAILURE,
        };
    }
    match run(args) {
        Ok(()) => ExitCode::SUCCESS,
        Err(message) => {
            eprintln!("{message}");
            ExitCode::from(2)
        }
    }
}
