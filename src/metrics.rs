//! Per-conversation hints, never an authorization decision. No target, text,
//! arguments, client-supplied model IDs, tokens or errors are persisted.
use super::{json, Duration, Instant, Root, Value};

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
        let summary = json!({
            "tool":tool,"ms":elapsed.as_millis() as u64,
            "result_bytes":match outcome{Ok(v)=>v.to_string().len(),Err(e)=>e.len()},
            "success":success,"cancelled":cancelled,
            "uncertain":value.is_some_and(|v|v["uncertain"]==true)||outcome.as_ref().is_err_and(|s|s==super::UNCERTAIN||s==super::STOPPED_DURING),
            "form_candidate":form_candidate,"batch":batch,"sequence_candidate":sequence_candidate,
            "plan":plan,"snapshot_candidate":redundant,"finish":tool=="presence_finish"&&success
        });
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
    fn selection_metadata_excludes_content() {
        let root = Root(std::env::temp_dir().join(crate::state::random_hex(16)));
        std::fs::create_dir_all(root.state("")).unwrap();
        let mut lane = Lane::default();
        let args = json!({"pageId":123,"value":"SENSITIVE"});
        let reply = Ok(
            json!({"after":{"controls":[{"role":"textbox"},{"role":"textbox"}],"text":"SENSITIVE"}}),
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
            Duration::ZERO,
            false,
        );
        lane.record(
            &root,
            "other",
            "presence_finish",
            &args,
            &Ok(json!({"ok":false,"uncertain":true})),
            Duration::ZERO,
            false,
        );
        let db = rusqlite::Connection::open(root.state("audit.sqlite")).unwrap();
        let (leaks,forms,snapshots):(i32,i32,i32)=db.query_row("SELECT sum(instr(client||outcome,'SENSITIVE')),sum(json_extract(outcome,'$.form_candidate')),sum(json_extract(outcome,'$.snapshot_candidate')) FROM events",[],|r|Ok((r.get(0)?,r.get(1)?,r.get(2)?))).unwrap();
        assert_eq!((leaks, forms, snapshots), (0, 1, 1));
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
