//! Per-conversation hints, never an authorization decision. No target, text,
//! arguments, client-supplied model IDs, tokens or raw errors are persisted.
use super::{json, Duration, Instant, Root, Value};

// Only literals can leave this function. Never store an error prefix, even
// when it looks like a code. Clients and web pages can supply arbitrary text.
fn failure_category(outcome: &Result<Value, String>, cancelled: bool) -> &'static str {
    if cancelled {
        return "cancelled";
    }
    let reason = match outcome {
        Ok(value) => value["reason"].as_str().unwrap_or_default(),
        Err(error) => error.as_str(),
    };
    let code = reason
        .split_once(": ")
        .or_else(|| reason.split_once(". "))
        .map_or(reason, |(code, _)| code);
    match code {
        "request_cancelled" => "cancelled",
        "stopped" | "control_changed" | "session_suspended" | "mode_changed" => "stopped",
        "condition_timeout"
        | "deadline"
        | "deadline_before_input"
        | "load_timeout"
        | "reload_timeout"
        | "timeout" => "timeout",
        "busy" | "tab_busy" | "item_busy" | "input_busy" | "peer_control" => "busy",
        "observe_first"
        | "observe_windows_first"
        | "stale_uid"
        | "stale_element"
        | "page_unavailable"
        | "incomplete_observation"
        | "incomplete_or_changed_document" => "observation",
        "ambiguous_target" | "ambiguous_activation" => "ambiguous",
        "obstructed" => "obstructed",
        "disabled" => "disabled",
        "not_visible" => "not_visible",
        "geometry" => "geometry",
        "target_changed"
        | "no_page"
        | "scope_changed"
        | "stale_target"
        | "navigation"
        | "verified_target_changed"
        | "foreground_changed" => "target_changed",
        "capture_busy"
        | "capture_timeout"
        | "capture_unavailable"
        | "capture_too_large"
        | "background_tab" => "capture",
        "sensitive_desktop" | "protected_window" | "blocked_target" => "privacy",
        "passenger_read_only"
        | "access_denied"
        | "site_permission_required"
        | "permission_revoked"
        | "site_blocked"
        | "missing_session_identity"
        | "unattributed_source"
        | "not_owned"
        | "identity_unavailable" => "access",
        "approval_timeout"
        | "approval_dismissed"
        | "approval_required"
        | "approval_unavailable"
        | "owner_declined" => "approval",
        "read_interrupted"
        | "control_offline"
        | "controller_unavailable"
        | "peer_unavailable"
        | "not_paired" => "connection",
        "invalid_arguments" | "bad_url" | "invalid_key" | "invalid_project" | "duplicate_page"
        | "unsupported_action" | "unsupported_page" => "invalid_request",
        "uncertain_input"
        | "open_uncertain"
        | "clipboard_uncertain"
        | "dispatch_uncertain"
        | "invoke_uncertain" => "uncertain",
        _ => match reason {
            super::STOPPED | super::STOPPED_DURING => "stopped",
            super::OFFLINE | super::RECONNECTING => "connection",
            super::OBSERVE_FIRST => "observation",
            super::UNCERTAIN => "uncertain",
            super::OWNER_DECLINED => "approval",
            _ if outcome.as_ref().is_ok_and(|v| v["uncertain"] == true) => "uncertain",
            _ => "other",
        },
    }
}

// A previous version may have written only the success flag. Never treat
// stored strings as report keys without independently checking them.
pub(crate) fn host_failures_7d(path: &std::path::Path) -> rusqlite::Result<Value> {
    let db =
        rusqlite::Connection::open_with_flags(path, rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY)?;
    db.busy_timeout(Duration::from_millis(100))?;
    let mut query = db.prepare(
        "SELECT json_extract(outcome,'$.failure_category'),count(*)
         FROM events WHERE process='metrics' AND event='selection'
         AND ms BETWEEN ?1 AND ?2
         AND CASE WHEN json_valid(outcome) THEN json_type(outcome,'$.success')='false' ELSE 0 END
         GROUP BY 1",
    )?;
    let now = crate::state::now_ms() as i64;
    let mut rows = query.query([now - 7 * 86_400_000, now])?;
    let mut counts = json!({});
    while let Some(row) = rows.next()? {
        let category = match row.get_ref(0)? {
            rusqlite::types::ValueRef::Null => "uncategorized",
            rusqlite::types::ValueRef::Text(bytes) => match std::str::from_utf8(bytes) {
                Ok(
                    name @ ("cancelled" | "stopped" | "timeout" | "busy" | "observation"
                    | "obstructed" | "disabled" | "not_visible" | "geometry" | "ambiguous"
                    | "target_changed" | "capture" | "privacy" | "access" | "approval"
                    | "connection" | "invalid_request" | "uncertain" | "other"),
                ) => name,
                _ => continue,
            },
            _ => continue,
        };
        counts[category] = json!(row.get::<_, i64>(1)?);
    }
    Ok(counts)
}

#[derive(Default)]
pub(super) struct Lane {
    page: Option<u64>,
    fresh: Option<Instant>,
    form: bool,
    clicked: bool,
}

impl Lane {
    #[allow(clippy::too_many_arguments)]
    pub(super) fn record(
        &mut self,
        root: &Root,
        label: &str,
        tool: &str,
        args: &Value,
        outcome: &Result<Value, String>,
        result_bytes: usize,
        elapsed: Duration,
        cancelled: bool,
    ) {
        let client = match label {
            "Claude" | "Codex" | "T3 Code" | "Gemini CLI" | "Antigravity" | "VS Code"
            | "Cursor" | "Cline" | "Goose" | "Zed" | "Windsurf" | "OpenCode" | "Roo Code"
            | "Continue" | "Orca" => label,
            _ => "other",
        };
        let page = args["pageId"].as_u64();
        let same = page.is_some()
            && page == self.page
            && self
                .fresh
                .is_some_and(|t| t.elapsed() < Duration::from_secs(15));
        let redundant =
            same && tool == "take_snapshot" && args.as_object().is_some_and(|m| m.len() == 1);
        let batch = matches!(tool, "fill_form" | "desktop_fill")
            && args["fields"].as_array().is_some_and(|a| a.len() > 1);
        let plan = tool == "run_verified" && args["steps"].as_array().is_some_and(|a| a.len() > 1);
        let form_candidate = batch || (same && self.form && tool == "fill");
        let sequence_candidate =
            plan || (same && self.clicked && matches!(tool, "click" | "wait_for"));
        let value = outcome.as_ref().ok();
        let success = !cancelled
            && value.is_some_and(|v| {
                v["ok"] != false
                    && v["uncertain"] != true
                    && (tool != "run_verified" || v["ok"] == true)
            });
        let mut summary = json!({
            "tool":tool,"ms":elapsed.as_millis() as u64,
            "result_bytes":result_bytes,
            "success":success,"cancelled":cancelled,
            "uncertain":value.is_some_and(|v|v["uncertain"]==true)||outcome.as_ref().is_err_and(|s|s==super::UNCERTAIN||s==super::STOPPED_DURING||s==super::LOST_CONTROL),
            "form_candidate":form_candidate,"batch":batch,"sequence_candidate":sequence_candidate,
            "plan":plan,"snapshot_candidate":redundant,"finish":tool=="presence_finish"&&success
        });
        // Keep only worker phase durations. Never copy a reply object into the audit.
        if let Some(timing) = value.and_then(|v| v.get("timingMs")) {
            for phase in ["load", "settle", "snapshot"] {
                if let Some(ms) = timing[phase].as_u64().filter(|ms| *ms <= 120_000) {
                    summary["timing_ms"][phase] = json!(ms);
                }
            }
        }
        if !success {
            let category = failure_category(outcome, cancelled);
            if category == "uncertain" {
                summary["uncertain"] = json!(true);
            }
            summary["failure_category"] = Value::from(category);
            // Keep the aggregate stable. Never copy page or driver messages.
            if category == "capture" {
                if let Err(message) = outcome {
                    let detail = message.split([':', '.']).next().unwrap_or_default();
                    if matches!(
                        detail,
                        "background_tab"
                            | "capture_busy"
                            | "capture_timeout"
                            | "capture_unavailable"
                            | "capture_too_large"
                    ) {
                        summary["capture_failure"] = json!(detail);
                    }
                }
            }
        }
        let _ = root.audit("metrics", client, "selection", &summary.to_string());
        *self = Self::default();
        if !success {
            return;
        }
        let Some(v) = value else { return };
        let view = v.get("after").unwrap_or(v);
        let Some(controls) = view["controls"].as_array() else {
            return;
        };
        self.page = v["pageId"].as_u64().or(page);
        self.fresh = Some(Instant::now());
        self.clicked = tool == "click" && args["trusted"] != true;
        self.form = controls
            .iter()
            .filter(|c| {
                c["disabled"] != true
                    && c["sensitive"].is_null()
                    && matches!(
                        c["role"].as_str(),
                        Some("textbox" | "combobox" | "searchbox")
                    )
            })
            .take(2)
            .count()
            == 2;
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn local_failure_categories_are_closed_and_do_not_persist_details() {
        let root = Root(std::env::temp_dir().join(crate::state::random_hex(16)));
        std::fs::create_dir_all(root.state("")).unwrap();
        let mut lane = Lane::default();
        let private = "PRIVATE_WINDOW_https://private.invalid/?key=PRIVATE_TOKEN";
        let mut counts = std::collections::BTreeMap::new();
        let args = json!({"pageId":987654321, "text":private, "uid":private});
        for (result, cancelled, expected) in [
            (
                Err(format!("condition_timeout: {private}")),
                false,
                Some("timeout"),
            ),
            (
                Err(format!("sensitive_desktop. {private}")),
                false,
                Some("privacy"),
            ),
            (
                Err(format!("stale_uid: {private}")),
                false,
                Some("observation"),
            ),
            (Err(format!("tab_busy: {private}")), false, Some("busy")),
            (
                Err(format!("obstructed: {private}")),
                false,
                Some("obstructed"),
            ),
            (Err(format!("disabled: {private}")), false, Some("disabled")),
            (
                Err(format!("background_tab: {private}")),
                false,
                Some("capture"),
            ),
            (
                Err(format!("capture_timeout: {private}")),
                false,
                Some("capture"),
            ),
            (
                Err(format!("approval_timeout: {private}")),
                false,
                Some("approval"),
            ),
            (
                Err(format!("invalid_arguments: {private}")),
                false,
                Some("invalid_request"),
            ),
            (
                Err(super::super::STOPPED_DURING.into()),
                false,
                Some("stopped"),
            ),
            (Err(super::super::OFFLINE.into()), false, Some("connection")),
            (
                Err(super::super::READ_LOST.into()),
                false,
                Some("connection"),
            ),
            (
                Err(super::super::CONTROL_OFFLINE.into()),
                false,
                Some("connection"),
            ),
            (
                Err(super::super::LOST_CONTROL.into()),
                false,
                Some("connection"),
            ),
            (
                Err(super::super::explain(
                    &json!({"code":"owner_declined","message":private}),
                )),
                false,
                Some("approval"),
            ),
            (
                Err(super::super::explain(
                    &json!({"code":"target_changed","message":private}),
                )),
                false,
                Some("target_changed"),
            ),
            (
                Err(super::super::explain(&json!({"code":"access_denied"}))),
                false,
                Some("access"),
            ),
            (Err("invoke_uncertain".into()), false, Some("uncertain")),
            (
                Err(format!("uncertain_input: {private}")),
                false,
                Some("uncertain"),
            ),
            (
                Err(super::super::OBSERVE_FIRST.into()),
                false,
                Some("observation"),
            ),
            (
                Err(super::super::UNCERTAIN.into()),
                false,
                Some("uncertain"),
            ),
            (Err(format!("stale_uid_{private}")), false, Some("other")),
            (
                Err(format!("{private} condition_timeout")),
                false,
                Some("other"),
            ),
            (
                Ok(json!({"ok":false,"reason":"ambiguous_target","detail":private})),
                false,
                Some("ambiguous"),
            ),
            (
                Ok(json!({"ok":false,"reason":private,"uncertain":true})),
                false,
                Some("uncertain"),
            ),
            (
                Ok(json!({"ok":false,"reason":{"text":private}})),
                false,
                Some("other"),
            ),
            (
                Ok(json!({"ok":true,"reason":private})),
                true,
                Some("cancelled"),
            ),
            (Ok(json!({"ok":true,"reason":private})), false, None),
        ] {
            lane.record(
                &root,
                private,
                "run_verified",
                &args,
                &result,
                result
                    .as_ref()
                    .map_or_else(|e| e.len(), |v| v.to_string().len()),
                Duration::ZERO,
                cancelled,
            );
            let db = rusqlite::Connection::open(root.state("audit.sqlite")).unwrap();
            let row: String = db
                .query_row(
                    "SELECT outcome FROM events ORDER BY rowid DESC LIMIT 1",
                    [],
                    |r| r.get(0),
                )
                .unwrap();
            let parsed: Value = serde_json::from_str(&row).unwrap();
            assert_eq!(parsed["failure_category"].as_str(), expected);
            if let Err(message) = &result {
                match message.as_str() {
                    super::super::READ_LOST | super::super::CONTROL_OFFLINE => {
                        assert_eq!(parsed["uncertain"], false)
                    }
                    super::super::LOST_CONTROL => assert_eq!(parsed["uncertain"], true),
                    _ => {}
                }
            }
            if expected == Some("capture") {
                assert!(matches!(
                    parsed["capture_failure"].as_str(),
                    Some("capture_timeout" | "background_tab")
                ));
            } else {
                assert!(parsed.get("capture_failure").is_none());
            }
            if expected == Some("uncertain") {
                assert_eq!(parsed["uncertain"], true);
            }
            if let Some(category) = expected {
                *counts.entry(category).or_insert(0) += 1;
            }
            assert_eq!(parsed["success"], expected.is_none());
            assert!(
                !row.contains("PRIVATE")
                    && !row.contains("987654321")
                    && !row.contains("private.invalid")
            );
        }
        let report = host_failures_7d(&root.state("audit.sqlite")).unwrap();
        assert_eq!(report, json!(counts));
    }
    #[test]
    fn selection_metadata_excludes_content() {
        let root = Root(std::env::temp_dir().join(crate::state::random_hex(16)));
        std::fs::create_dir_all(root.state("")).unwrap();
        let mut lane = Lane::default();
        let args = json!({"pageId":123,"value":"SENSITIVE"});
        let reply = Ok(
            json!({"after":{"controls":[{"role":"textbox"},{"role":"textbox"}],"text":"SENSITIVE"},
                   "timingMs":{"load":23,"settle":"SENSITIVE","snapshot":7,"SENSITIVE":99}}),
        );
        for (tool, input) in [
            ("new_page", args.clone()),
            ("fill", args.clone()),
            ("take_snapshot", json!({"pageId":123})),
        ] {
            lane.record(
                &root,
                "SENSITIVE",
                tool,
                &input,
                &reply,
                reply.as_ref().unwrap().to_string().len(),
                Duration::ZERO,
                false,
            );
        }
        lane.record(
            &root,
            "SENSITIVE",
            "click",
            &args,
            &Err("SENSITIVE".into()),
            "SENSITIVE".len(),
            Duration::ZERO,
            false,
        );
        lane.record(
            &root,
            "other",
            "presence_finish",
            &args,
            &Ok(json!({"ok":false,"uncertain":true})),
            r#"{"ok":false,"uncertain":true}"#.len(),
            Duration::ZERO,
            false,
        );
        let db = rusqlite::Connection::open(root.state("audit.sqlite")).unwrap();
        let (leaks,forms,snapshots):(i32,i32,i32)=db.query_row("SELECT sum(instr(client||outcome,'SENSITIVE')),sum(json_extract(outcome,'$.form_candidate')),sum(json_extract(outcome,'$.snapshot_candidate')) FROM events",[],|r|Ok((r.get(0)?,r.get(1)?,r.get(2)?))).unwrap();
        assert_eq!((leaks, forms, snapshots), (0, 1, 1));
        let phase: String = db
            .query_row(
                "SELECT outcome FROM events WHERE json_extract(outcome,'$.tool')='new_page'",
                [],
                |r| r.get(0),
            )
            .unwrap();
        assert_eq!(
            serde_json::from_str::<Value>(&phase).unwrap()["timing_ms"],
            json!({"load":23,"snapshot":7})
        );
        let finished: i32 = db
            .query_row(
                "SELECT sum(json_extract(outcome,'$.finish')) FROM events",
                [],
                |r| r.get(0),
            )
            .unwrap();
        assert_eq!(finished, 0);
    }
}
