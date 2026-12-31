//! The owner selects modes. Labels, page data and tool arguments never do.
//! Both native controllers use the same document and atomic replacement lock.
use crate::state::{self, Root};
use serde_json::{json, Value};
use std::{
    fs, io,
    path::{Path, PathBuf},
};

pub const READ_ONLY:&str="passenger_read_only: inspect existing pages or windows only. No action sent. Report findings without asking to escalate.";
pub const GUIDE:&str=" Owner modes are enforced per session. Passenger inspects existing pages and windows only; do not navigate, change state or request escalation. Autopilot: complete authorized work unattended, resolve routine choices, verify actual effects, reobserve stale targets, and try an alternative only after a confirmed no-op. Copilot: use the owner's task decision for matching items. For named browser tasks include click.task on the first action. For example: task={\"operation\":\"archive\",\"items\":[\"A\",\"B\"],\"destination\":\"Archive A\"}. Operations are delete, archive, export or send. Supply the exact requested names (attachment names for send) and exact destination for transfers. Only include collection when it matches the observed collection. Use task.preflight to resolve missing names without input. Never widen the list. After interruption, reconcile uncertain effects from independent readback, never replay them. Continue independent authorized work and report unresolved blockers together. Stop and Esc always end the turn.";

pub fn directory(root: &Root, config: &Value) -> PathBuf {
    if config["profile"] == "managed" {
        if let Some(path) = config["controller"].as_str() {
            return Path::new(path).join("desk");
        }
    }
    root.file("state")
}
pub fn integration() -> String {
    state::host_app().unwrap_or_else(|| "local".into())
}
fn known(mode: &Value) -> bool {
    matches!(mode.as_str(), Some("copilot" | "autopilot" | "passenger"))
}
pub fn load(dir: &Path) -> Value {
    let invalid = json!({"default":"passenger","revision":"invalid"});
    let b = match fs::read(dir.join("modes.json")) {
        Err(e) if e.kind() == io::ErrorKind::NotFound => {
            return json!({"default":"copilot","revision":"","sessions":{},"integrations":{}})
        }
        Ok(b) if b.len() <= 1024 * 1024 => b,
        _ => return invalid,
    };
    let Ok(v) = serde_json::from_slice::<Value>(b.strip_prefix(&[239, 187, 191]).unwrap_or(&b))
    else {
        return invalid;
    };
    if !known(&v["default"])
        || v["revision"].as_str().is_none_or(str::is_empty)
        || ["sessions", "integrations"].iter().any(|s| {
            v[*s]
                .as_object()
                .is_none_or(|m| m.iter().any(|(k, v)| k.is_empty() || !known(v)))
        })
    {
        return invalid;
    }
    v
}
pub fn resolve(doc: &Value, key: &str, integration: &str) -> Value {
    let (mode, source) = if !key.is_empty() && known(&doc["sessions"][key]) {
        (&doc["sessions"][key], "session")
    } else if !integration.is_empty() && known(&doc["integrations"][integration]) {
        (&doc["integrations"][integration], "integration")
    } else {
        (&doc["default"], "default")
    };
    json!({"mode":mode,"modeSource":source,"modeKey":key,"modeIntegration":integration,"modeRevision":doc["revision"]})
}
pub fn selected(root: &Root, key: &str) -> Value {
    resolve(&load(&root.file("state")), key, &integration())
}
pub fn suspended(root: &Root, key: &str) -> bool {
    ["paused", "ended"]
        .iter()
        .any(|p| root.state(p).join(key).try_exists().unwrap_or(true))
}
pub fn set(dir: &Path, scope: &str, subject: Option<&Value>, value: &Value) -> io::Result<()> {
    let mut options = fs::OpenOptions::new();
    options.read(true).write(true).create(true).truncate(false);
    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        options.share_mode(0);
    }
    let _guard = options.open(dir.join("modes.json.lock"))?;
    #[cfg(unix)]
    _guard.try_lock()?;
    let mut doc = load(dir);
    let invalid = || io::Error::other("invalid owner policy");
    if doc["revision"] == "invalid" || (!known(value) && value != "inherit") {
        return Err(invalid());
    }
    match scope {
        "default" if known(value) => doc["default"] = value.clone(),
        "session" | "integration" => {
            let (group, field) = if scope == "session" {
                ("sessions", "modeKey")
            } else {
                ("integrations", "modeIntegration")
            };
            let key = subject
                .and_then(|s| s[field].as_str())
                .filter(|k| !k.is_empty())
                .ok_or_else(invalid)?;
            if value == "inherit" {
                doc[group].as_object_mut().ok_or_else(invalid)?.remove(key);
            } else {
                doc[group][key] = value.clone();
            }
        }
        _ => return Err(invalid()),
    }
    doc["revision"] = json!(state::random_hex(16));
    let data = serde_json::to_vec(&doc)?;
    if data.len() > 1024 * 1024 {
        return Err(invalid());
    }
    state::write_atomic(&dir.join("modes.json"), &data)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn selection_survives_restart_and_uses_identity() {
        let dir = std::env::temp_dir().join(state::random_hex(16));
        fs::create_dir(&dir).unwrap();
        let read = |k: &str, i: &str| resolve(&load(&dir), k, i);
        let a = read("one", "x");
        assert_eq!(a["mode"], "copilot");
        set(&dir, "default", None, &json!("autopilot")).unwrap();
        set(&dir, "integration", Some(&a), &json!("passenger")).unwrap();
        set(&dir, "session", Some(&a), &json!("copilot")).unwrap();
        assert_eq!(read("one", "x")["mode"], "copilot");
        assert_eq!(read("two", "x")["mode"], "passenger");
        assert_eq!(read("two", "y")["mode"], "autopilot");
        set(&dir, "session", Some(&a), &json!("inherit")).unwrap();
        assert_eq!(read("one", "x")["modeSource"], "integration");
        assert!(set(&dir, "default", None, &json!("inherit")).is_err());
        fs::write(dir.join("modes.json"), b"{}").unwrap();
        assert_eq!(read("one", "x")["mode"], "passenger");
        fs::remove_dir_all(dir).unwrap();
    }
}
