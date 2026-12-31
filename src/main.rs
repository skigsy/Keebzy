mod activity;
mod authority;
mod clients;
mod colors;
mod desktop;
mod host;
mod host_reviews;
mod mcp;
mod mode;
mod peer;
mod plan;
mod policy;
mod setup;
mod state;
#[cfg(unix)]
mod unix;

use std::{env, path::PathBuf, process::ExitCode};

const USAGE: &str = "keebzy plan [browser|desktop|both] [--profile standard|advanced|managed] [--yield-to auto|muse|off] [--json]
keebzy setup [browser|desktop|both] [--profile standard|advanced|managed] [--root DIR] [--label NAME] [--yield-to auto|muse|off] [--json]
keebzy install browser|desktop|both [--profile standard|advanced|managed] [--root DIR] [--label NAME] [--yield-to auto|muse|off] [--json]
keebzy upgrade [--root DIR] [--yield-to auto|muse|off] [--json]
keebzy config [--root DIR] [--json]
keebzy config set yield-to|protected-apps|blocked-sites|controller VALUE [--root DIR] [--json]
keebzy mode [show] [default | integration NAME | session KEY] [--root DIR] [--json]
keebzy mode set autopilot|copilot|passenger|inherit [default | integration NAME | session KEY] [--root DIR] [--json]
keebzy holds [--root DIR] [--json]
keebzy settings [show] [--root DIR] [--json]
keebzy settings set <key> <value> [--root DIR] [--json]
keebzy settings badge <session-key> <color|inherit> [--root DIR] [--json]
keebzy settings permission <target> <allow|block|forget> [--root DIR] [--json]
keebzy settings shuffle [--root DIR] [--json]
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

// Profiles select defaults, never widen a supplied mode or disable safeguards.
fn profile_mode(
    mut modes: Vec<String>,
    named: &[(String, String)],
) -> Result<(Vec<String>, String), String> {
    let profile = get(named, "profile").unwrap_or_else(|| "custom".into());
    if modes.is_empty() {
        match profile.as_str() {
            "standard" => modes.push("browser".into()),
            "advanced" => modes.push("both".into()),
            "managed" => {
                return Err(
                    "Managed installs require an explicit browser, desktop or both role.".into(),
                )
            }
            _ => (),
        }
    }
    match profile.as_str() {
        "custom" | "managed" => (),
        "standard" if modes == ["browser"] => (),
        "advanced" if modes == ["both"] => (),
        _ => return Err("Unknown profile or conflicting mode. No changes made.".into()),
    }
    Ok((modes, profile))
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
        "plan" => {
            let (mode, named) = options(rest, &["yield-to", "profile"])?;
            let (mode, profile) = profile_mode(mode, &named)?;
            plan::cli(&mode, json, USAGE, yield_to(&named)?, &profile)?;
        }
        "install" | "setup" => {
            let (mode, named) =
                options(rest, &["root", "label", "host-name", "yield-to", "profile"])?;
            let (mode, profile) = profile_mode(mode, &named)?;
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
                profile,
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
        "mode" => {
            let (extra, named) = options(rest, &["root"])?;
            let report = mode::mode(get(&named, "root").map(PathBuf::from), &extra)?;
            print(report.clone(), mode::describe_mode(&report));
        }
        "holds" => {
            let (extra, named) = options(rest, &["root"])?;
            if !extra.is_empty() {
                return Err(USAGE.into());
            }
            let report = mode::holds(get(&named, "root").map(PathBuf::from))?;
            print(report.clone(), mode::describe_holds(&report));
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

// Double-click setup uses the very same signed-off CLI paths as automation.
// Extract only the embedded, verified helper in a new per-user directory.
#[cfg(windows)]
fn graphical_setup() -> std::io::Result<()> {
    use std::{fs, process::Command};
    let local = env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .filter(|p| p.is_absolute())
        .ok_or_else(|| std::io::Error::other("Missing local app data"))?;
    let dir = local.join(format!("KeebzySetup-{}", state::random_hex(16)));
    fs::create_dir(&dir)?;
    let exe = dir.join(desktop::HELPER);
    let result = (|| {
        desktop::build(&dir)?;
        let status = Command::new(&exe)
            .current_dir(&dir)
            .arg("--setup")
            .arg(env::current_exe()?)
            .arg(env!("CARGO_PKG_VERSION"))
            .status()?;
        if !status.success() {
            return Err(std::io::Error::other("Setup closed without verification."));
        }
        Ok(())
    })();
    let _ = fs::remove_file(exe);
    let _ = fs::remove_dir(dir);
    result
}

fn main() -> ExitCode {
    #[cfg(unix)]
    // SAFETY: set once before starting threads. Children inherit private creation modes.
    unsafe {
        libc::umask(0o077);
    }
    let args: Vec<String> = env::args().skip(1).collect();
    #[cfg(windows)]
    if args == ["setup"]
        || (args.is_empty()
            && env::current_exe()
                .ok()
                .as_deref()
                .and_then(|p| p.file_stem())
                .is_some_and(|f| f.eq_ignore_ascii_case("KeebzySetup")))
    {
        if args.is_empty() {
            #[link(name = "kernel32")]
            extern "system" {
                fn FreeConsole() -> i32;
            }
            // Detach this process only, without hiding another app's terminal.
            unsafe {
                FreeConsole();
            }
        }
        return match graphical_setup() {
            Ok(()) => ExitCode::SUCCESS,
            Err(error) => {
                eprintln!("{error}");
                ExitCode::from(2)
            }
        };
    }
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
