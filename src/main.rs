mod activity;
mod clients;
mod colors;
mod desktop;
mod host;
mod mcp;
mod peer;
mod plan;
mod setup;
mod state;

use std::{env, path::PathBuf, process::ExitCode};

const USAGE: &str = "keebzy plan [browser|desktop|both] [--yield-to auto|muse|off] [--json]
keebzy setup [browser|desktop|both] [--root DIR] [--label NAME] [--yield-to auto|muse|off] [--json]
keebzy install browser|desktop|both [--root DIR] [--label NAME] [--yield-to auto|muse|off] [--json]
keebzy upgrade [--root DIR] [--yield-to auto|muse|off] [--json]
keebzy config [--root DIR] [--json]
keebzy config set yield-to|protected-apps|blocked-sites VALUE [--root DIR] [--json]
keebzy verify [--root DIR] [--json]
keebzy doctor [--root DIR] [--json]
keebzy clients [--json]
keebzy connect <client> [--root DIR] [--config PATH] [--allow] [--json]
keebzy disconnect <client> [--config PATH] [--json]
keebzy remove [--root DIR] [--json]
keebzy mcp [--client NAME]
Omit the plan mode for guided selection.";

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

fn yield_to(named: &[(String, String)]) -> Result<String, String> {
    let mode = get(named, "yield-to").unwrap_or_else(|| "auto".into());
    if !matches!(mode.as_str(), "auto" | "muse" | "off") {
        return Err("Use --yield-to auto, muse or off.".into());
    }
    Ok(mode)
}

fn run(mut args: Vec<String>) -> Result<(), String> {
    let json = args.last().map(String::as_str) == Some("--json");
    if json {
        args.pop();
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
        "plan" => {
            let (mode, named) = options(rest, &["yield-to"])?;
            plan::cli(&mode, json, USAGE, yield_to(&named)?)?;
        }
        "install" | "setup" => {
            let (mode, named) = options(rest, &["root", "label", "host-name", "yield-to"])?;
            let mode = if command == "setup" && mode.is_empty() {
                plan::choose()?
            } else if let [mode] = mode.as_slice() {
                mode.clone()
            } else {
                return Err(USAGE.into());
            };
            let label = match get(&named, "label") {
                Some(raw) => Some(
                    state::label(&raw)
                        .ok_or("The label needs at least one printable character.")?,
                ),
                None => None,
            };
            let opts = setup::Options {
                yield_to: yield_to(&named)?,
                root: get(&named, "root").map(PathBuf::from),
                host: get(&named, "host-name").unwrap_or_else(|| setup::DEFAULT_HOST.into()),
                label,
            };
            let done = setup::install(&mode, opts)?;
            print(done.clone(), setup::describe_install(&done));
        }
        "upgrade" => {
            let (extra, named) = options(rest, &["root", "yield-to"])?;
            if !extra.is_empty() {
                return Err(USAGE.into());
            }
            let mode = match get(&named, "yield-to") {
                Some(value) => {
                    if !matches!(value.as_str(), "auto" | "muse" | "off") {
                        return Err("Use --yield-to auto, muse or off.".into());
                    }
                    Some(value)
                }
                None => None,
            };
            let report = setup::upgrade(get(&named, "root").map(PathBuf::from), mode)?;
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
        "clients" => {
            let (extra, _) = options(rest, &[])?;
            if !extra.is_empty() {
                return Err(USAGE.into());
            }
            let report = clients::list();
            print(report.clone(), clients::describe(&report));
        }
        "connect" => {
            let allow = rest.iter().any(|a| a == "--allow");
            let cleaned: Vec<String> = rest.iter().filter(|a| *a != "--allow").cloned().collect();
            let (extra, named) = options(&cleaned, &["root", "config"])?;
            let [client] = extra.as_slice() else {
                return Err(USAGE.into());
            };
            let report = clients::connect(
                client,
                get(&named, "root").map(PathBuf::from),
                get(&named, "config").map(PathBuf::from),
                allow,
            )?;
            print(report.clone(), clients::describe(&report));
        }
        "disconnect" => {
            let (extra, named) = options(rest, &["config"])?;
            let [client] = extra.as_slice() else {
                return Err(USAGE.into());
            };
            let report = clients::disconnect(client, get(&named, "config").map(PathBuf::from))?;
            print(report.clone(), clients::describe(&report));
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
