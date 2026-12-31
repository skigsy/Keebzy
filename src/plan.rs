//! What a mode would need on this machine. A missing adapter is named, never
//! replaced with a wider one.
use serde_json::{json, Value};
use std::{
    env,
    io::{self, Write},
};

pub fn plan(mode: &str) -> Value {
    let browser = mode != "desktop";
    let desktop = mode != "browser";
    let os = env::consts::OS;
    let mut missing = Vec::new();
    if browser && !matches!(os, "windows" | "macos" | "linux") {
        missing.push(format!("browser-registration:{os}"));
    }
    #[cfg(unix)]
    if !crate::unix::runtime_installed() {
        missing.push("owner-runtime: run sh scripts/setup-unix.sh".into());
    }
    #[cfg(target_os = "linux")]
    if desktop
        && (env::var_os("WAYLAND_DISPLAY").is_some()
            || env::var("XDG_SESSION_TYPE").is_ok_and(|v| v != "x11")
            || env::var("DISPLAY").is_err())
    {
        missing.push("desktop-driver".into());
        missing.push("interactive-x11-session".into());
    }
    if desktop && !crate::desktop::available() {
        missing.push("desktop-driver".into());
        missing.push("desktop-owner-surface".into());
        if browser {
            missing.push("browser-desktop-handoff".into());
        }
    }
    json!({
        "schema": 2,
        "mode": mode,
        "os": os,
        "arch": env::consts::ARCH,
        "browser": browser,
        "desktop": desktop,
        "handoff": browser && desktop,
        "adapters": {"os": os, "browser": if browser { json!("chrome") } else { Value::Null },
            "desktop": if desktop {json!(match os {"macos"=>"macos-ax","linux"=>"linux-atspi-x11",_=>"windows-uia"})} else {Value::Null}, "client": "generic"},
        "installable": missing.is_empty(),
        "missing": missing,
    })
}

pub fn choose() -> Result<String, String> {
    eprintln!("What should your agent control?\n  1  Browser only\n  2  Desktop only\n  3  Both");
    eprint!("Choose 1, 2 or 3 (Enter cancels): ");
    io::stderr().flush().map_err(|e| e.to_string())?;
    let mut answer = String::new();
    io::stdin()
        .read_line(&mut answer)
        .map_err(|e| e.to_string())?;
    match answer.trim() {
        "1" | "browser" => Ok("browser".into()),
        "2" | "desktop" => Ok("desktop".into()),
        "3" | "both" => Ok("both".into()),
        "" => Err("Cancelled. No changes made.".into()),
        _ => Err("Unknown choice. No changes made.".into()),
    }
}

pub fn cli(
    args: &[String],
    json: bool,
    usage: &str,
    yield_to: String,
    profile: &str,
) -> Result<(), String> {
    let mode = match args {
        [] if !json => choose()?,
        [m] if matches!(m.as_str(), "browser" | "desktop" | "both") => m.clone(),
        _ => return Err(usage.into()),
    };
    let mut plan = plan(&mode);
    plan["profile"] = json!(profile);
    plan["yield_to"] = json!(yield_to);
    let extra = match yield_to.as_str() {
        "muse" => " --yield-to muse",
        "off" => " --yield-to off",
        _ => "",
    };
    if json {
        println!("{plan}");
        return Ok(());
    }
    println!(
        "Keebzy · {} / {} · {mode}\nPlanned capabilities",
        plan["os"].as_str().unwrap(),
        plan["arch"].as_str().unwrap()
    );
    println!("  Visible attribution, owner Stop and explicit resume");
    if cfg!(unix) {
        println!("  Unix standalone mode. Windows controller detection is unavailable.");
    } else {
        let notice=match yield_to.as_str() {
            "off" => "External controller detection disabled.",
            "muse" => "Yield to cooperating apps and require readable local Muse session events.",
            _ => "Automatically yield to cooperating apps and read local Muse session events if present. Use --yield-to off to disable.",
        };
        println!("  {notice}");
    }
    if plan["browser"] == true {
        println!("  Browser extension and local bridge for one paired Chrome profile");
        println!("  Chrome requires debugger access at install time. Ordinary actions use extension APIs. Only an explicit trusted click, trusted key or exact-tab screenshot can attach the debugger to a single observed tab. Chrome may show a debugging banner during that action.");
    }
    if plan["desktop"] == true {
        println!("  Native window observation and permissioned input");
    }
    if plan["handoff"] == true {
        println!("  Explicit transfer between browser and desktop");
    }
    if plan["installable"] == true {
        let selection = if profile == "custom" {
            String::new()
        } else {
            format!(" --profile {profile}")
        };
        println!("Ready. Run: keebzy install {mode}{selection}{extra}");
    } else {
        let missing: Vec<_> = plan["missing"]
            .as_array()
            .unwrap()
            .iter()
            .filter_map(Value::as_str)
            .collect();
        println!(
            "Not installable yet. Missing: {}. No changes made.",
            missing.join(", ")
        );
    }
    Ok(())
}
