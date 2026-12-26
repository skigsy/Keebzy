//! Native CLI commands for reading and modifying Keebzy modes, UI settings,
//! session badge colors, auto-color shuffling and site/app permissions.
//! Works across both managed controller installs and standalone installs.
use crate::{authority::Desk, policy, setup, state};
use serde_json::{json, Value};
use std::{
    env,
    fs::{self, OpenOptions},
    io::Write,
    path::{Path, PathBuf},
};

const PALETTE: &[&str] = &[
    "blue", "purple", "cyan", "green", "orange", "pink", "yellow", "red",
];

fn is_uuid(text: &str) -> bool {
    let b = text.as_bytes();
    b.len() == 36
        && b[8] == b'-'
        && b[13] == b'-'
        && b[18] == b'-'
        && b[23] == b'-'
        && b.iter()
            .enumerate()
            .all(|(i, c)| matches!(i, 8 | 13 | 18 | 23) || c.is_ascii_hexdigit())
}

fn launcher_key(text: &str) -> Option<String> {
    if text.len() > 240 {
        return None;
    }
    if is_uuid(text) {
        return Some(format!("t3:{}", text.to_ascii_lowercase()));
    }
    let lower = text.to_ascii_lowercase();
    if let Some(scope) = lower.strip_prefix("thread:project:") {
        let (project, thread) = scope.split_once(':')?;
        let id = project.strip_prefix("mcp%3a").unwrap_or(project);
        return (is_uuid(id) && is_uuid(thread))
            .then(|| format!("t3:{}", lower.replace("%3a", "%3A")));
    }
    // Mirror ModePolicy.ThreadKey. Preserve the original, still-encoded label.
    let (namespace, id) = text.split_once(':')?;
    let segment = |s: &str| {
        !s.is_empty()
            && s.bytes()
                .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'_' | b'.' | b'-'))
    };
    let safe = id
        .replace("%3A", "_")
        .replace("%3a", "_")
        .replace("%25", "_");
    (segment(namespace) && safe.split(':').all(segment)).then(|| format!("t3:{text}"))
}

fn valid_scope_id(text: &str) -> bool {
    !text.is_empty()
        && text.len() <= 101
        && text == text.trim()
        && text
            .as_bytes()
            .first()
            .is_some_and(u8::is_ascii_alphanumeric)
        && text
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || matches!(b, b':' | b'_' | b'.' | b' ' | b'-'))
}

enum Target {
    Managed(Desk),
    Local(PathBuf),
}

fn resolve_target(root: Option<PathBuf>) -> Result<Target, String> {
    let root = setup::root_or_default(root)?;
    let raw = fs::read(root.join(state::CONFIG))
        .map_err(|_| format!("Keebzy is not installed at {}.", root.display()))?;
    let config: Value =
        serde_json::from_slice(&raw).map_err(|_| "Invalid Keebzy configuration.".to_owned())?;
    let managed = config["profile"] == "managed";
    let has_controller = config
        .get("controller")
        .and_then(Value::as_str)
        .is_some_and(|s| !s.is_empty());
    if managed != has_controller {
        return Err("Invalid managed controller configuration.".into());
    }
    if managed {
        let desk = Desk::configured(&config)
            .map_err(|e| e.to_string())?
            .ok_or_else(|| "Missing managed controller path.".to_owned())?;
        Ok(Target::Managed(desk))
    } else {
        Ok(Target::Local(root.join("state")))
    }
}

fn resolve_scope(
    args: &[String],
    managed: bool,
    value: Option<&str>,
    thread_env: Option<&str>,
) -> Result<(String, String), String> {
    let parts: Vec<String> = if args.is_empty() {
        if managed {
            if let Some(tid) = thread_env {
                let key = launcher_key(tid)
                    .ok_or("Unknown launcher identity. Supply an explicit scope.")?;
                vec!["session".into(), key]
            } else if value != Some("inherit") {
                vec!["default".into()]
            } else {
                return Err("Supply a scope: integration NAME or session KEY.".into());
            }
        } else if value != Some("inherit") {
            vec!["default".into()]
        } else {
            return Err("Supply a scope: integration NAME or session KEY.".into());
        }
    } else {
        args.to_vec()
    };

    match parts.as_slice() {
        [only] if only == "default" && value != Some("inherit") => {
            Ok(("default".into(), "-".into()))
        }
        [layer, key] if managed && layer == "session" && key.starts_with("t3:") => {
            let session = launcher_key(&key[3..]).ok_or("Invalid T3 session.")?;
            Ok((layer.clone(), session))
        }
        [layer, key] if (layer == "integration" || layer == "session") && valid_scope_id(key) => {
            Ok((layer.clone(), key.clone()))
        }
        _ => Err("Use scope: default, integration NAME, or session KEY.".into()),
    }
}

pub fn holds(root: Option<PathBuf>) -> Result<Value, String> {
    let Target::Managed(desk) = resolve_target(root)? else {
        return Err("Per-route holds require a managed controller.".into());
    };
    let view = desk.owner_exchange("owner_show", "holds")?;
    if view["result"] != "ok" || !view["rows"].is_array() || !view["holdsPresent"].is_boolean() {
        return Err("Cannot read holds. Check the managed controller and its version.".into());
    }
    Ok(view)
}

pub fn describe_holds(view: &Value) -> String {
    let origin = |o: &Value| {
        format!(
            "{} · {} · {}",
            o["app"].as_str().unwrap_or("Unknown app"),
            o["control"].as_str().unwrap_or("Unknown control"),
            o["utc"].as_str().unwrap_or("Unknown time")
        )
    };
    let mut lines = Vec::new();
    if view["pendingStop"] == true {
        lines.push("Stop pending".to_owned());
    }
    if view["globalStop"] == true || view["gate"] == true {
        let scope = if view["globalStop"] == true {
            "Everyone paused"
        } else {
            "New arrivals paused"
        };
        lines.push(format!("{scope} · {}", origin(&view["globalOrigin"])));
    }
    for row in view["rows"].as_array().into_iter().flatten() {
        lines.push(format!(
            "{} · {} · Paused · {}\n  Owner plan: {}",
            row["agent"].as_str().unwrap_or("Unknown"),
            row["surface"].as_str().unwrap_or("Unknown"),
            origin(&row["origin"]),
            row["command"].as_str().unwrap_or("Unavailable")
        ));
    }
    if lines.is_empty() {
        lines.push(if view["holdsPresent"] == true {
            "A hold exists without a listed route. Check Settings.".into()
        } else {
            "No managed holds.".into()
        });
    }
    if view["signerConfigured"] != true {
        lines.push("Remote release unavailable. No owner signing key enrolled.".into());
    }
    lines.join("\n")
}

fn local_settings_view(dir: &Path) -> Value {
    json!({
        "minimal": dir.join("minimal-badges").exists(),
        "hideCursors": dir.join("hide-cursors").exists(),
        "randomize": !dir.join("ordered-colors").exists(),
        "bottom": dir.join("bottom").exists(),
        "reducedMotion": dir.join("reduce-motion").exists(),
    })
}

fn local_audit(dir: &Path, command: &str, result: &str) -> Result<(), String> {
    fs::create_dir_all(dir).map_err(|e| e.to_string())?;
    let line = json!({
        "utc_ms": state::now_ms(),
        "command": command,
        "result": result,
    });
    let mut file = OpenOptions::new()
        .create(true)
        .append(true)
        .open(dir.join("owner-audit.jsonl"))
        .map_err(|e| e.to_string())?;
    writeln!(file, "{line}").map_err(|e| e.to_string())
}

fn set_flag(dir: &Path, name: &str, enabled: bool) -> Result<(), String> {
    fs::create_dir_all(dir).map_err(|e| e.to_string())?;
    let path = dir.join(name);
    if enabled {
        state::write_atomic(&path, b"1").map_err(|e| e.to_string())
    } else {
        match fs::remove_file(&path) {
            Ok(()) => Ok(()),
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(()),
            Err(e) => Err(e.to_string()),
        }
    }
}

fn find_local_integration(dir: &Path, session: &str) -> Option<String> {
    let entries = fs::read_dir(dir.join("activity")).ok()?;
    for entry in entries.flatten() {
        let path = entry.path();
        if path.extension().and_then(|e| e.to_str()) != Some("json") {
            continue;
        }
        let Ok(raw) = fs::read(&path) else {
            continue;
        };
        let Ok(doc) = serde_json::from_slice::<Value>(&raw) else {
            continue;
        };
        for agent in doc["agents"].as_array().into_iter().flatten() {
            if agent["modeKey"].as_str() == Some(session) {
                if let Some(intg) = agent["modeIntegration"].as_str().filter(|s| !s.is_empty()) {
                    return Some(intg.to_owned());
                }
            }
        }
    }
    None
}

fn mode_with_env(
    root: Option<PathBuf>,
    args: &[String],
    thread_env: Option<&str>,
) -> Result<Value, String> {
    let target = resolve_target(root)?;
    let (set_value, scope_args): (Option<&str>, &[String]) = match args.first().map(String::as_str)
    {
        None => (None, &[]),
        Some("show") => (None, &args[1..]),
        Some("set") => {
            let value = args
                .get(1)
                .map(String::as_str)
                .filter(|v| matches!(*v, "autopilot" | "copilot" | "passenger" | "inherit"))
                .ok_or("Use: keebzy mode set autopilot|copilot|passenger|inherit [scope]")?;
            (Some(value), &args[2..])
        }
        Some("default" | "integration" | "session") => (None, args),
        _ => {
            return Err("Use: keebzy mode [show] [scope] or keebzy mode set <mode> [scope]".into())
        }
    };

    match target {
        Target::Managed(desk) => {
            let (layer, key) = resolve_scope(scope_args, true, set_value, thread_env)?;
            let scope = format!("{layer} {key}");
            if let Some(value) = set_value {
                let reply = desk.owner_exchange("owner_set", &format!("{scope} {value}"))?;
                if reply["result"] != "applied" {
                    return Err(format!(
                        "Controller returned {}. Check state and owner audit.",
                        reply["result"].as_str().unwrap_or("error")
                    ));
                }
            }
            let view = desk.owner_exchange("owner_show", &scope)?;
            if view["result"] != "ok" || view["scope"] != scope {
                return Err(format!(
                    "Controller returned {}.",
                    view["result"].as_str().unwrap_or("error")
                ));
            }
            if let Some(value) = set_value {
                let ok = if value == "inherit" {
                    view["source"] != layer
                } else {
                    view["mode"] == value && view["source"] == layer
                };
                if !ok {
                    return Err("Mode readback did not match the requested change.".into());
                }
            }
            Ok(view)
        }
        Target::Local(dir) => {
            let (layer, key) = resolve_scope(scope_args, false, set_value, thread_env)?;
            if layer == "session" && (!is_uuid(&key) || key != key.to_ascii_lowercase()) {
                return Err("Standalone session keys must be lowercase UUIDs.".into());
            }
            let session = if layer == "session" {
                Some(key.as_str())
            } else {
                None
            };
            let integration = if layer == "integration" {
                Some(key.clone())
            } else {
                session.and_then(|s| find_local_integration(&dir, s))
            };
            let before = policy::load(&dir);
            if before["revision"] == "invalid" {
                return Err("Invalid owner mode policy.".into());
            }
            if let Some(value) = set_value {
                let subject = json!({
                    "modeKey": session.unwrap_or(""),
                    "modeIntegration": integration.as_deref().unwrap_or(""),
                });
                let res = policy::set(
                    &dir,
                    &layer,
                    (layer != "default").then_some(&subject),
                    &json!(value),
                );
                let cmd = format!("{layer} {key} {value}");
                match res {
                    Ok(()) => local_audit(&dir, &cmd, "direct_applied")?,
                    Err(e) => {
                        let _ = local_audit(&dir, &cmd, "conflict");
                        return Err(format!("Could not save mode ({e})."));
                    }
                }
            }
            let doc = policy::load(&dir);
            if doc["revision"] == "invalid" {
                return Err("Invalid owner mode policy after update.".into());
            }
            let resolved = policy::resolve(
                &doc,
                session.unwrap_or(""),
                integration.as_deref().unwrap_or(""),
            );
            let mode = resolved["mode"].as_str().unwrap_or("passenger");
            let source = resolved["modeSource"].as_str().unwrap_or("invalid");
            if let Some(value) = set_value {
                let ok = if value == "inherit" {
                    source != layer
                } else {
                    source == layer && mode == value
                };
                if !ok {
                    return Err("Mode readback did not match the requested change.".into());
                }
            }
            Ok(json!({
                "result": "ok",
                "scope": format!("{layer} {key}"),
                "session": session,
                "integration": integration,
                "mode": mode,
                "source": source,
                "revision": doc["revision"],
                "defaultMode": doc["default"],
                "settings": local_settings_view(&dir),
            }))
        }
    }
}

pub fn mode(root: Option<PathBuf>, args: &[String]) -> Result<Value, String> {
    let tid = env::var("T3CODE_THREAD_ID").ok();
    mode_with_env(root, args, tid.as_deref())
}

pub fn settings(root: Option<PathBuf>, args: &[String]) -> Result<Value, String> {
    let target = resolve_target(root)?;
    let verb = args.first().map(String::as_str).unwrap_or("show");
    match target {
        Target::Managed(desk) => match verb {
            "show" if args.len() <= 1 => {
                let view = desk.owner_exchange("owner_show", "default -")?;
                if view["result"] != "ok" {
                    return Err(format!(
                        "Controller returned {}.",
                        view["result"].as_str().unwrap_or("error")
                    ));
                }
                Ok(view)
            }
            "set" => {
                let [_, key, value] = args else {
                    return Err("Use: keebzy settings set <key> <value>".into());
                };
                managed_direct(&desk, &format!("setting {key} {value}"), "default -")
            }
            "badge" => {
                let [_, session, color] = args else {
                    return Err("Use: keebzy settings badge <session-key> <color|inherit>".into());
                };
                managed_direct(
                    &desk,
                    &format!("badge {session} {color}"),
                    &format!("session {session}"),
                )
            }
            "permission" => {
                if args.len() < 3 {
                    return Err(
                        "Use: keebzy settings permission <target> <allow|block|forget>".into(),
                    );
                }
                let action = &args[args.len() - 1];
                let target_name = args[1..args.len() - 1].join(" ");
                managed_direct(
                    &desk,
                    &format!("permission {target_name} {action}"),
                    "default -",
                )
            }
            "shuffle" if args.len() == 1 => {
                managed_direct(&desk, "shuffle - colors", "default -")
            }
            _ => Err(
                "Use: keebzy settings [show | set <key> <value> | badge <session> <color|inherit> | permission <target> <allow|block|forget> | shuffle]"
                    .into(),
            ),
        },
        Target::Local(dir) => match verb {
            "show" if args.len() <= 1 => {
                let doc = policy::load(&dir);
                Ok(json!({
                    "result": "ok",
                    "mode": doc["default"],
                    "source": "default",
                    "settings": local_settings_view(&dir),
                }))
            }
            "set" => {
                let [_, key, value] = args else {
                    return Err("Use: keebzy settings set <key> <value>".into());
                };
                let yes = match value.as_str() {
                    "true" => true,
                    "false" => false,
                    _ => return Err("Use true or false for standalone settings.".into()),
                };
                match key.as_str() {
                    "minimal" => set_flag(&dir, "minimal-badges", yes)?,
                    "hideCursors" => set_flag(&dir, "hide-cursors", yes)?,
                    "randomize" => set_flag(&dir, "ordered-colors", !yes)?,
                    "bottom" => set_flag(&dir, "bottom", yes)?,
                    "reducedMotion" => set_flag(&dir, "reduce-motion", yes)?,
                    _ => {
                        return Err(
                            "Standalone settings: minimal, hideCursors, randomize, bottom, reducedMotion."
                                .into(),
                        )
                    }
                }
                local_audit(&dir, &format!("setting {key} {value}"), "direct_applied")?;
                Ok(json!({
                    "result": "ok",
                    "settings": local_settings_view(&dir),
                }))
            }
            "badge" => {
                let [_, key, color] = args else {
                    return Err("Use: keebzy settings badge <agent-key> <color|inherit>".into());
                };
                if color != "inherit" && !PALETTE.contains(&color.as_str()) {
                    return Err(
                        "Use a badge color: blue, purple, cyan, green, orange, pink, yellow, red, or inherit."
                            .into(),
                    );
                }
                if !state::is_hex(key, 64) || key != &key.to_ascii_lowercase() {
                    return Err("Standalone badge keys must be 64-character lowercase hex IDs.".into());
                }
                let path = dir.join("colors").join(format!("{key}.json"));
                let raw = fs::read(&path).map_err(|_| "Unknown session badge key.".to_owned())?;
                let mut rec: Value = serde_json::from_slice(&raw)
                    .map_err(|_| "Invalid color record.".to_owned())?;
                if color == "inherit" {
                    rec["chosen"] = Value::Null;
                    rec["auto"] = json!(random_color());
                } else {
                    rec["chosen"] = json!(color);
                }
                rec["updated_ms"] = json!(state::now_ms());
                let bytes = serde_json::to_vec(&rec).map_err(|e| e.to_string())?;
                state::write_atomic(&path, &bytes).map_err(|e| e.to_string())?;
                local_audit(&dir, &format!("badge {key} {color}"), "direct_applied")?;
                Ok(json!({
                    "result": "ok",
                    "badge": color,
                }))
            }
            "permission" => Err(
                "Target permissions are managed by the Windows controller or Chrome extension Site access."
                    .into(),
            ),
            "shuffle" if args.len() == 1 => {
                let colors_dir = dir.join("colors");
                if let Ok(entries) = fs::read_dir(&colors_dir) {
                    for entry in entries.flatten() {
                        let path = entry.path();
                        if path.extension().and_then(|e| e.to_str()) != Some("json") {
                            continue;
                        }
                        let Ok(raw) = fs::read(&path) else {
                            continue;
                        };
                        let Ok(mut rec) = serde_json::from_slice::<Value>(&raw) else {
                            continue;
                        };
                        if rec.get("chosen").is_some_and(|v| !v.is_null()) {
                            continue;
                        }
                        rec["auto"] = json!(random_color());
                        rec["updated_ms"] = json!(state::now_ms());
                        if let Ok(bytes) = serde_json::to_vec(&rec) {
                            let _ = state::write_atomic(&path, &bytes);
                        }
                    }
                }
                local_audit(&dir, "shuffle - colors", "direct_applied")?;
                Ok(json!({
                    "result": "ok",
                    "settings": local_settings_view(&dir),
                }))
            }
            _ => Err(
                "Use: keebzy settings [show | set <key> <value> | badge <key> <color|inherit> | shuffle]"
                    .into(),
            ),
        },
    }
}

fn managed_direct(desk: &Desk, command: &str, read_scope: &str) -> Result<Value, String> {
    let reply = desk.owner_exchange("owner_set", command)?;
    if reply["result"] != "applied" {
        return Err(format!(
            "Controller returned {}. Check state and owner audit.",
            reply["result"].as_str().unwrap_or("error")
        ));
    }
    let view = desk.owner_exchange("owner_show", read_scope)?;
    if view["result"] != "ok" {
        return Err(format!(
            "Controller returned {}.",
            view["result"].as_str().unwrap_or("error")
        ));
    }
    Ok(view)
}

fn random_color() -> &'static str {
    let mut b = [0u8; 1];
    getrandom::fill(&mut b).expect("operating system random source");
    PALETTE[(b[0] as usize) % PALETTE.len()]
}

pub fn describe_mode(view: &Value) -> String {
    let scope = view["scope"].as_str().unwrap_or("default -");
    let mode = view["mode"].as_str().unwrap_or("unknown");
    let source = view["source"].as_str().unwrap_or("unknown");
    let holds = view["holdsPresent"].as_bool().unwrap_or(false);
    let mut out = format!("Mode: {mode} (source: {source}, scope: {scope})");
    if holds {
        out.push_str("\nActive Stop holds: yes (preserved)");
    }
    out
}

pub fn describe_settings(view: &Value) -> String {
    if let Some(badge) = view.get("badge").and_then(Value::as_str) {
        return format!("Badge color: {badge}");
    }
    let mut lines = Vec::new();
    if let Some(mode) = view.get("mode").and_then(Value::as_str) {
        let source = view["source"].as_str().unwrap_or("default");
        lines.push(format!("Mode: {mode} ({source})"));
    }
    if let Some(map) = view.get("settings").and_then(Value::as_object) {
        let mut keys: Vec<_> = map.keys().collect();
        keys.sort();
        for key in keys {
            lines.push(format!("{key}: {}", map[key]));
        }
    }
    if let Some(perms) = view.get("permissions").and_then(Value::as_object) {
        if !perms.is_empty() {
            lines.push("Permissions:".into());
            let mut keys: Vec<_> = perms.keys().collect();
            keys.sort();
            for key in keys {
                lines.push(format!("  {key} = {}", perms[key].as_str().unwrap_or("")));
            }
        }
    }
    lines.join("\n")
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_install(profile: &str, controller: Option<&Path>) -> PathBuf {
        let root = env::temp_dir().join(format!("keebzy-mode-test-{}", state::random_hex(6)));
        fs::create_dir_all(root.join("state")).unwrap();
        let mut cfg = json!({
            "schema": 1,
            "mode": if profile == "managed" { "browser" } else { "desktop" },
            "profile": profile,
            "routes": [if profile == "managed" { "browser" } else { "desktop" }],
            "yield_to": "off",
        });
        if let Some(path) = controller {
            cfg["controller"] = json!(path.to_string_lossy());
        }
        fs::write(root.join(state::CONFIG), cfg.to_string()).unwrap();
        root
    }

    #[test]
    fn launched_thread_keeps_its_own_mode() {
        let id = format!("mcp:launch:{}", "a".repeat(64));
        let scope = resolve_scope(&[], true, None, Some(&id)).unwrap();
        assert_eq!(scope, ("session".into(), format!("t3:{id}")));
        assert!(launcher_key(&format!("{id}|Desktop")).is_none());
    }

    #[test]
    fn managed_mode_never_widens_invalid_launcher_scope() {
        let id = "thread:project:mcp%3A11111111-1111-4111-8111-111111111111:22222222-2222-4222-8222-222222222222";
        let key = format!("t3:{id}");
        for value in [None, Some("autopilot"), Some("inherit")] {
            let scoped = resolve_scope(&[], true, value, Some(id)).unwrap();
            assert_eq!(scoped, ("session".to_owned(), key.clone()));
            let args = ["session".into(), key.clone()];
            assert_eq!(resolve_scope(&args, true, value, None).unwrap(), scoped);
        }
        for bad in [
            "",
            "unknown",
            &format!("{id}:extra"),
            &id.replace("%3A", "%20"),
        ] {
            assert!(resolve_scope(&[], true, Some("autopilot"), Some(bad)).is_err());
        }
        assert_eq!(resolve_scope(&[], true, None, None).unwrap().0, "default");
    }

    #[test]
    fn standalone_mode_settings_badge_and_shuffle_round_trip() {
        let root = temp_install("custom", None);
        let s = |vals: &[&str]| vals.iter().map(|v| (*v).to_owned()).collect::<Vec<_>>();

        let initial = mode_with_env(Some(root.clone()), &[], None).unwrap();
        assert_eq!(initial["mode"], "copilot");
        assert_eq!(initial["source"], "default");

        let auto = mode_with_env(Some(root.clone()), &s(&["set", "autopilot"]), None).unwrap();
        assert_eq!(auto["mode"], "autopilot");
        assert_eq!(auto["source"], "default");

        let intg = mode_with_env(
            Some(root.clone()),
            &s(&["set", "passenger", "integration", "codex"]),
            None,
        )
        .unwrap();
        assert_eq!(intg["mode"], "passenger");
        assert_eq!(intg["source"], "integration");

        let tid = "11111111-1111-4111-8111-111111111111";
        let sess = mode_with_env(
            Some(root.clone()),
            &s(&["set", "copilot", "session", tid]),
            None,
        )
        .unwrap();
        assert_eq!(sess["mode"], "copilot");
        assert_eq!(sess["source"], "session");

        let cleared = mode_with_env(
            Some(root.clone()),
            &s(&["set", "inherit", "session", tid]),
            None,
        )
        .unwrap();
        assert_eq!(cleared["mode"], "autopilot");
        assert_eq!(cleared["source"], "default");

        let updated = settings(Some(root.clone()), &s(&["set", "minimal", "true"])).unwrap();
        assert_eq!(updated["settings"]["minimal"], true);
        let hidden = settings(Some(root.clone()), &s(&["set", "hideCursors", "true"])).unwrap();
        assert_eq!(hidden["settings"]["hideCursors"], true);
        let ordered = settings(Some(root.clone()), &s(&["set", "randomize", "false"])).unwrap();
        assert_eq!(ordered["settings"]["randomize"], false);
        let bottom = settings(Some(root.clone()), &s(&["set", "bottom", "true"])).unwrap();
        assert_eq!(bottom["settings"]["bottom"], true);
        let motion = settings(Some(root.clone()), &s(&["set", "reducedMotion", "true"])).unwrap();
        assert_eq!(motion["settings"]["reducedMotion"], true);

        let key = "a".repeat(64);
        let colors = root.join("state/colors");
        fs::create_dir_all(&colors).unwrap();
        fs::write(
            colors.join(format!("{key}.json")),
            r#"{"auto":"blue","chosen":null,"updated_ms":1}"#,
        )
        .unwrap();
        let badged = settings(Some(root.clone()), &s(&["badge", &key, "cyan"])).unwrap();
        assert_eq!(badged["badge"], "cyan");
        let rec: Value =
            serde_json::from_slice(&fs::read(colors.join(format!("{key}.json"))).unwrap()).unwrap();
        assert_eq!(rec["chosen"], "cyan");
        let reset = settings(Some(root.clone()), &s(&["badge", &key, "inherit"])).unwrap();
        assert_eq!(reset["badge"], "inherit");

        let shuffled = settings(Some(root.clone()), &s(&["shuffle"])).unwrap();
        assert_eq!(shuffled["result"], "ok");

        let perm_err = settings(
            Some(root.clone()),
            &s(&["permission", "https://example.com", "allow"]),
        );
        assert!(perm_err.is_err());

        let audit = fs::read_to_string(root.join("state/owner-audit.jsonl")).unwrap();
        assert_eq!(audit.lines().count(), 12);
        let _ = fs::remove_dir_all(&root);
    }

    #[cfg(windows)]
    #[test]
    fn managed_pipe_round_trip_handles_modes_settings_permissions_and_lock() {
        use std::ffi::c_void;
        use std::thread;
        use windows_sys::Win32::{
            Foundation::{CloseHandle, HANDLE, INVALID_HANDLE_VALUE},
            Storage::FileSystem::{FlushFileBuffers, PIPE_ACCESS_DUPLEX},
        };
        #[link(name = "kernel32")]
        extern "system" {
            fn CreateNamedPipeW(
                name: *const u16,
                open_mode: u32,
                pipe_mode: u32,
                max_instances: u32,
                out_buffer_size: u32,
                in_buffer_size: u32,
                default_timeout: u32,
                security: *const c_void,
            ) -> HANDLE;
            fn ConnectNamedPipe(handle: HANDLE, overlapped: *mut c_void) -> i32;
            fn DisconnectNamedPipe(handle: HANDLE) -> i32;
            fn ReadFile(
                handle: HANDLE,
                buffer: *mut u8,
                bytes_to_read: u32,
                bytes_read: *mut u32,
                overlapped: *mut c_void,
            ) -> i32;
            fn WriteFile(
                handle: HANDLE,
                buffer: *const u8,
                bytes_to_write: u32,
                bytes_written: *mut u32,
                overlapped: *mut c_void,
            ) -> i32;
        }

        let controller = env::temp_dir().join(format!("keebzy-ctrl-test-{}", state::random_hex(6)));
        fs::create_dir_all(controller.join("desk")).unwrap();
        let pipe_id = format!("T3Presence-{}", state::random_hex(16));
        fs::write(controller.join("desk/pipe"), &pipe_id).unwrap();
        let root = temp_install("managed", Some(&controller));

        let pipe_name: Vec<u16> = format!(r"\\.\pipe\{pipe_id}")
            .encode_utf16()
            .chain(std::iter::once(0))
            .collect();

        // Serve 6 sequential pipe calls:
        // 1: owner_set session autopilot
        // 2: owner_show session
        // 3: owner_set permission with spaces
        // 4: owner_show default -
        // 5: owner_set returning signature_required
        // 6: read-only hold inventory
        let server = thread::spawn(move || {
            let mut seen = Vec::new();
            let replies = [
                r#"{"result":"applied"}"#,
                r#"{"result":"ok","scope":"session t3:22222222-2222-4222-8222-222222222222","mode":"autopilot","source":"session","holdsPresent":true,"signerConfigured":false}"#,
                r#"{"result":"applied"}"#,
                r#"{"result":"ok","scope":"default -","mode":"autopilot","source":"default","settings":{"ask":false},"permissions":{"C:\\Program Files\\Demo App\\demo.exe":"allow"}}"#,
                r#"{"result":"signature_required"}"#,
                r#"{"result":"ok","holdsPresent":true,"rows":[{"agent":"Demo","surface":"Desktop","command":"resume client:demo Desktop"}]}"#,
            ];
            for reply in replies {
                unsafe {
                    let h = CreateNamedPipeW(
                        pipe_name.as_ptr(),
                        PIPE_ACCESS_DUPLEX,
                        0, // PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT
                        1,
                        8192,
                        8192,
                        5000,
                        std::ptr::null(),
                    );
                    assert_ne!(h, INVALID_HANDLE_VALUE);
                    ConnectNamedPipe(h, std::ptr::null_mut());
                    let mut buf = vec![0u8; 4096];
                    let mut read = 0u32;
                    let ok = ReadFile(
                        h,
                        buf.as_mut_ptr(),
                        buf.len() as u32,
                        &mut read,
                        std::ptr::null_mut(),
                    );
                    assert_ne!(ok, 0);
                    let line = String::from_utf8_lossy(&buf[..read as usize])
                        .trim()
                        .to_owned();
                    seen.push(serde_json::from_str::<Value>(&line).unwrap());
                    let out = format!("{reply}\n");
                    let mut written = 0u32;
                    WriteFile(
                        h,
                        out.as_ptr(),
                        out.len() as u32,
                        &mut written,
                        std::ptr::null_mut(),
                    );
                    FlushFileBuffers(h);
                    DisconnectNamedPipe(h);
                    CloseHandle(h);
                }
            }
            seen
        });

        // Give the pipe server a brief moment to create the first instance.
        thread::sleep(std::time::Duration::from_millis(40));
        let s = |vals: &[&str]| vals.iter().map(|v| (*v).to_owned()).collect::<Vec<_>>();
        let tid = "22222222-2222-4222-8222-222222222222";

        let auto = mode_with_env(Some(root.clone()), &s(&["set", "autopilot"]), Some(tid)).unwrap();
        assert_eq!(auto["mode"], "autopilot");
        assert_eq!(auto["source"], "session");

        let perm = settings(
            Some(root.clone()),
            &s(&["permission", r"C:\Program Files\Demo App\demo.exe", "allow"]),
        )
        .unwrap();
        assert_eq!(
            perm["permissions"][r"C:\Program Files\Demo App\demo.exe"],
            "allow"
        );

        let locked = mode_with_env(
            Some(root.clone()),
            &s(&["set", "copilot", "default"]),
            Some(tid),
        );
        assert!(locked.unwrap_err().contains("signature_required"));

        let listed = describe_holds(&holds(Some(root.clone())).unwrap());
        assert!(listed.contains("Demo · Desktop · Paused"));
        assert!(listed.contains("Unknown time"));
        assert!(listed.contains("resume client:demo Desktop"));
        let seen = server.join().unwrap();
        assert_eq!(seen[5]["op"], "owner_show");
        assert_eq!(seen[5]["command"], "holds");
        assert_eq!(seen[0]["op"], "owner_set");
        assert_eq!(seen[0]["command"], format!("session t3:{tid} autopilot"));
        assert_eq!(seen[2]["op"], "owner_set");
        assert_eq!(
            seen[2]["command"],
            r"permission C:\Program Files\Demo App\demo.exe allow"
        );

        let _ = fs::remove_dir_all(&root);
        let _ = fs::remove_dir_all(&controller);
    }
}
