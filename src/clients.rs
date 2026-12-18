//! Small, reversible client adapters. Each one edits only the `keebzy` server
//! entry (and optionally a single permission rule) with a backup beside the file.
use serde_json::{json, Value};
use std::{
    fs,
    path::{Path, PathBuf},
};

const NAMES: [&str; 7] = [
    "claude-code",
    "claude-desktop",
    "cursor",
    "windsurf",
    "cline",
    "vscode",
    "codex",
];

fn home() -> Option<PathBuf> {
    std::env::var_os("USERPROFILE").map(PathBuf::from)
}
fn appdata() -> Option<PathBuf> {
    std::env::var_os("APPDATA").map(PathBuf::from)
}

pub fn default_path(client: &str) -> Option<PathBuf> {
    match client {
        "claude-code" => Some(home()?.join(".claude.json")),
        "claude-desktop" => Some(appdata()?.join("Claude").join("claude_desktop_config.json")),
        "cursor" => Some(appdata()?.join("Cursor").join("User").join("mcp.json")),
        "windsurf" => Some(
            home()?
                .join(".codeium")
                .join("windsurf")
                .join("mcp_config.json"),
        ),
        "cline" => Some(
            appdata()?
                .join("Code")
                .join("User")
                .join("globalStorage")
                .join("saoudrizwan.claude-dev")
                .join("settings")
                .join("cline_mcp_settings.json"),
        ),
        "vscode" => Some(appdata()?.join("Code").join("User").join("mcp.json")),
        "codex" => Some(home()?.join(".codex").join("config.toml")),
        _ => None,
    }
}

fn server_key(client: &str) -> &'static str {
    if client == "vscode" {
        "servers"
    } else {
        "mcpServers"
    }
}

fn read_json(path: &Path) -> Result<Value, String> {
    if !path.exists() {
        return Ok(json!({}));
    }
    let bytes = fs::read(path).map_err(|e| format!("Cannot read {}: {e}", path.display()))?;
    if bytes.iter().all(|b| b.is_ascii_whitespace()) {
        return Ok(json!({}));
    }
    let value: Value = serde_json::from_slice(&bytes).map_err(|e| {
        format!(
            "{} is not valid JSON; nothing changed. ({e})",
            path.display()
        )
    })?;
    if !value.is_object() {
        return Err(format!(
            "{} is not a JSON object; nothing changed.",
            path.display()
        ));
    }
    Ok(value)
}

fn backup(path: &Path) -> Result<Option<PathBuf>, String> {
    if !path.exists() {
        return Ok(None);
    }
    let backup = path.with_extension(format!(
        "{}keebzy.bak",
        path.extension()
            .and_then(|e| e.to_str())
            .map(|e| format!("{e}."))
            .unwrap_or_default()
    ));
    fs::copy(path, &backup).map_err(|e| format!("Cannot back up {}: {e}", path.display()))?;
    Ok(Some(backup))
}

fn write_json(path: &Path, value: &Value) -> Result<(), String> {
    let mut body = serde_json::to_string_pretty(value).map_err(|e| e.to_string())?;
    body.push('\n');
    if let Some(parent) = path.parent() {
        if !parent.as_os_str().is_empty() && !parent.exists() {
            return Err(format!(
                "Client config folder {} does not exist; is this client installed?",
                parent.display()
            ));
        }
    }
    crate::state::write_atomic(path, body.as_bytes())
        .map_err(|e| format!("Cannot write {}: {e}", path.display()))
}

fn root_exe(root: Option<PathBuf>) -> Result<PathBuf, String> {
    let root = match root {
        Some(root) => root,
        None => PathBuf::from(
            std::env::var_os("LOCALAPPDATA").ok_or("LOCALAPPDATA is not set. Pass --root.")?,
        )
        .join("Keebzy"),
    };
    let exe = root.join("keebzy.exe");
    if !exe.exists() {
        return Err(format!(
            "No Keebzy install at {}. Run keebzy install first.",
            root.display()
        ));
    }
    Ok(exe)
}

fn entry(client: &str, exe: &Path) -> Value {
    let command = exe.display().to_string();
    if client == "vscode" {
        json!({"type": "stdio", "command": command, "args": ["mcp"]})
    } else {
        json!({"command": command, "args": ["mcp"]})
    }
}

fn settings_path() -> Option<PathBuf> {
    Some(home()?.join(".claude").join("settings.json"))
}

fn allow_claude_code(enabled: bool, change: bool) -> Result<Value, String> {
    let Some(path) = settings_path() else {
        return if enabled {
            Err("USERPROFILE is not set; cannot locate Claude Code settings.".into())
        } else {
            Ok(json!({"allowed": false}))
        };
    };
    if !enabled {
        return Ok(json!({"allowed": false, "settings": path}));
    }
    if !change {
        return Ok(json!({"allowed": false, "settings": path}));
    }
    if !path.exists() {
        return Err(format!(
            "{} does not exist; start Claude Code once or add the mcp__keebzy rule manually.",
            path.display()
        ));
    }
    let mut value = read_json(&path)?;
    let permissions = value
        .as_object_mut()
        .unwrap()
        .entry("permissions")
        .or_insert_with(|| json!({}));
    if !permissions.is_object() {
        return Err("Claude Code settings permissions must be an object; nothing changed.".into());
    }
    let allow = permissions
        .as_object_mut()
        .unwrap()
        .entry("allow")
        .or_insert_with(|| json!([]));
    let Some(list) = allow.as_array_mut() else {
        return Err(
            "Claude Code settings permissions.allow must be a list; nothing changed.".into(),
        );
    };
    let added = if list.iter().any(|v| v == "mcp__keebzy") {
        false
    } else {
        list.push(json!("mcp__keebzy"));
        true
    };
    backup(&path)?;
    write_json(&path, &value)?;
    Ok(json!({"allowed": true, "settings": path, "added": added}))
}

fn remove_codex_block(text: &str) -> Option<String> {
    let start = text.find("# keebzy:start")?;
    let end = text.find("# keebzy:end")?;
    if end < start {
        return None;
    }
    let end = end + "# keebzy:end".len();
    let mut cleaned = String::new();
    cleaned.push_str(&text[..start]);
    cleaned.push_str(&text[end..]);
    Some(cleaned.trim_end().to_owned())
}

fn codex_block(exe: &Path) -> String {
    let command = exe
        .display()
        .to_string()
        .replace('\\', "\\\\")
        .replace('"', "\\\"");
    format!(
        "# keebzy:start\n[mcp_servers.keebzy]\ncommand = \"{command}\"\nargs = [\"mcp\"]\n# keebzy:end\n"
    )
}

fn codex_configured(text: &str) -> bool {
    text.contains("[mcp_servers.keebzy]") || text.contains("# keebzy:start")
}

pub fn list() -> Value {
    let clients: Vec<Value> = NAMES
        .iter()
        .map(|name| {
            let path = default_path(name);
            let detected = path.as_ref().is_some_and(|p| p.exists());
            let configured = path
                .as_ref()
                .and_then(|p| fs::read_to_string(p).ok())
                .is_some_and(|text| {
                    if *name == "codex" {
                        codex_configured(&text)
                    } else {
                        serde_json::from_str::<Value>(&text).is_ok_and(|v| {
                            v[server_key(name)].get("keebzy").is_some()
                        })
                    }
                });
            json!({"name": name, "path": path.as_ref().map(|p| p.display().to_string()), "detected": detected, "configured": configured})
        })
        .collect();
    json!({"clients": clients})
}

pub fn connect(
    client: &str,
    root: Option<PathBuf>,
    config: Option<PathBuf>,
    allow: bool,
) -> Result<Value, String> {
    if !NAMES.contains(&client) {
        return Err(format!(
            "Use a known client: {}. Or copy the printed MCP entry manually.",
            NAMES.join(", ")
        ));
    }
    let exe = root_exe(root)?;
    let path = config
        .or_else(|| default_path(client))
        .ok_or("Cannot locate the client config. Pass --config PATH.")?;
    if client == "codex" {
        if !path.exists() {
            return Err(format!(
                "{} does not exist; is Codex installed?",
                path.display()
            ));
        }
        let original = fs::read_to_string(&path).map_err(|e| e.to_string())?;
        let backup_path = backup(&path)?;
        let mut base =
            remove_codex_block(&original).unwrap_or_else(|| original.trim_end().to_owned());
        if !base.is_empty() {
            base.push_str("\n\n");
        }
        base.push_str(&codex_block(&exe));
        crate::state::write_atomic(&path, base.as_bytes()).map_err(|e| e.to_string())?;
        let saved = fs::read_to_string(&path).map_err(|e| e.to_string())?;
        if !saved.contains("[mcp_servers.keebzy]") {
            return Err("The Codex config did not contain the Keebzy entry after writing. Restore the backup.".into());
        }
        return Ok(
            json!({"connected": true, "client": client, "config": path, "backup": backup_path, "verified": true}),
        );
    }
    let mut value = if path.exists() {
        read_json(&path)?
    } else {
        // Only create a config when its folder already exists (or --config was explicit).
        if let Some(parent) = path.parent() {
            if !parent.exists() {
                return Err(format!(
                    "Client config folder {} does not exist; is this client installed?",
                    parent.display()
                ));
            }
        }
        json!({})
    };
    let backup_path = backup(&path)?;
    let servers = value
        .as_object_mut()
        .unwrap()
        .entry(server_key(client))
        .or_insert_with(|| json!({}));
    if !servers.is_object() {
        return Err(format!(
            "{} has a non-object {} entry; nothing changed.",
            path.display(),
            server_key(client)
        ));
    }
    let expected = entry(client, &exe);
    servers
        .as_object_mut()
        .unwrap()
        .insert("keebzy".into(), expected.clone());
    write_json(&path, &value)?;
    let saved = read_json(&path)?;
    let verified = saved[server_key(client)]["keebzy"] == expected;
    if !verified {
        return Err(
            "The client config did not contain the Keebzy entry after writing. Restore the backup."
                .into(),
        );
    }
    let allowed = if client == "claude-code" {
        allow_claude_code(allow, true)?
    } else {
        json!({"allowed": false})
    };
    Ok(
        json!({"connected": true, "client": client, "config": path, "backup": backup_path, "verified": true, "permissions": allowed}),
    )
}

pub fn disconnect(client: &str, config: Option<PathBuf>) -> Result<Value, String> {
    if !NAMES.contains(&client) {
        return Err(format!("Use a known client: {}.", NAMES.join(", ")));
    }
    let path = config
        .or_else(|| default_path(client))
        .ok_or("Cannot locate the client config. Pass --config PATH.")?;
    if !path.exists() {
        return Ok(
            json!({"disconnected": false, "client": client, "config": path, "note": "Config does not exist."}),
        );
    }
    if client == "codex" {
        let original = fs::read_to_string(&path).map_err(|e| e.to_string())?;
        let Some(cleaned) = remove_codex_block(&original) else {
            return Ok(
                json!({"disconnected": false, "client": client, "config": path, "note": "No Keebzy block found."}),
            );
        };
        let backup_path = backup(&path)?;
        let body = if cleaned.is_empty() {
            String::new()
        } else {
            format!("{cleaned}\n")
        };
        crate::state::write_atomic(&path, body.as_bytes()).map_err(|e| e.to_string())?;
        return Ok(
            json!({"disconnected": true, "client": client, "config": path, "backup": backup_path}),
        );
    }
    let mut value = read_json(&path)?;
    let removed = value[server_key(client)]
        .as_object_mut()
        .and_then(|servers| servers.remove("keebzy"))
        .is_some();
    if !removed {
        return Ok(
            json!({"disconnected": false, "client": client, "config": path, "note": "No Keebzy entry found."}),
        );
    }
    let backup_path = backup(&path)?;
    write_json(&path, &value)?;
    Ok(json!({"disconnected": true, "client": client, "config": path, "backup": backup_path}))
}

pub fn describe(report: &Value) -> String {
    if let Some(clients) = report["clients"].as_array() {
        let mut lines = vec!["Detected MCP clients:".to_owned()];
        for item in clients {
            let mark = if item["configured"] == true {
                "configured"
            } else if item["detected"] == true {
                "detected"
            } else {
                "not found"
            };
            lines.push(format!(
                "  {:<15} {:<11} {}",
                item["name"].as_str().unwrap_or(""),
                mark,
                item["path"].as_str().unwrap_or("")
            ));
        }
        lines.push("Run keebzy connect <client> to add Keebzy. Use --allow with claude-code to allow its tools without per-call prompts.".into());
        return lines.join("\n");
    }
    if report["connected"] == true {
        let mut text = format!(
            "Connected Keebzy to {} at {} (backup: {}). Restart the client to load it.",
            report["client"].as_str().unwrap_or(""),
            report["config"].as_str().unwrap_or(""),
            report["backup"].as_str().unwrap_or("none")
        );
        if report["permissions"]["allowed"] == true {
            text.push_str("\nAdded mcp__keebzy to the Claude Code permission allowlist.");
        }
        return text;
    }
    if report["disconnected"] == true {
        return format!(
            "Removed Keebzy from {} at {} (backup: {}).",
            report["client"].as_str().unwrap_or(""),
            report["config"].as_str().unwrap_or(""),
            report["backup"].as_str().unwrap_or("none")
        );
    }
    format!(
        "No change for {}: {}",
        report["client"].as_str().unwrap_or(""),
        report["note"].as_str().unwrap_or("entry was not present")
    )
}
