//! What each conversation in this process is doing, published for the owner's
//! desktop overlay. Titles are supplied by the launcher, never tool results.
use crate::state::{self, Root};
use serde_json::{json, Value};
use std::{
    collections::{BTreeMap, VecDeque},
    fs,
    path::PathBuf,
    sync::Mutex,
};

fn action(tool: &str) -> &'static str {
    match tool {
        "list_pages" => "Finding tabs",
        "new_page" | "navigate_page" => "Opening a page",
        "take_snapshot" | "wait_for" => "Reading the page",
        "click" | "hover" => "Clicking",
        "fill" | "type_text" | "press_key" => "Typing",
        "fill_form" | "desktop_fill" => "Filling a form",
        "screenshot" => "Looking",
        "close_page" => "Closing a tab",
        "list_windows" => "Finding windows",
        "get_window_state" => "Reading a window",
        "desktop_action" => "Acting in an app",
        "clipboard_write" => "Writing plain text to clipboard",
        "run_verified" => "Checking each step",
        "focus_window" => "Bringing up a window",
        _ => "Working",
    }
}

struct Entry {
    label: String,
    color: String,
    desktop: bool,
    action: &'static str,
    title: String,
    finishing: bool,
    outcome: &'static str,
    busy: bool,
    changed_ms: u64,
}

#[derive(Default)]
struct Tasks {
    active: BTreeMap<String, Entry>,
    // Only IDs and terminal outcomes. Keep no task names after completion.
    retired: VecDeque<(String, &'static str)>,
}

impl Tasks {
    fn retire(&mut self, key: &str, confirmed: bool) {
        if let Some(entry) = self.active.remove(key) {
            let reason = match entry.outcome {
                "failed" | "cancelled" | "uncertain" => entry.outcome,
                _ if confirmed && !entry.busy => "complete",
                _ => "disconnected",
            };
            self.retired.push_back((key.into(), reason));
            if self.retired.len() > 32 {
                self.retired.pop_front();
            }
        }
    }
}

pub struct Board {
    root: Root,
    file: PathBuf,
    overlay: Option<(Root, String)>,
    started_ms: u64,
    inner: Mutex<Tasks>,
}

// A Windows reader can briefly hold the activity file across a rename.
// Only the local observation is repeatable here. No tool has been dispatched.
fn publish_activity(mut write: impl FnMut() -> std::io::Result<()>) -> std::io::Result<()> {
    for ms in [10, 30, 80] {
        match write() {
            Err(e) if matches!(e.raw_os_error(), Some(5 | 32 | 33)) => {
                std::thread::sleep(std::time::Duration::from_millis(ms));
            }
            result => return result,
        }
    }
    write()
}

impl Board {
    /// `overlay` is true when this install has the desktop helper, which also
    /// draws the overlay.
    pub fn new(root: &Root, overlay: bool) -> Self {
        let dir = root.state("activity");
        let _ = fs::create_dir_all(&dir);
        let name = fs::canonicalize(&root.0).unwrap_or_else(|_| root.0.clone());
        let id = state::sha256_hex(name.to_string_lossy().to_lowercase().as_bytes());
        let board = Self {
            root: root.clone(),
            file: dir.join(format!("{}.json", std::process::id())),
            overlay: overlay
                .then(|| (root.clone(), format!("Local\\Keebzy.Overlay.{}", &id[..16]))),
            started_ms: state::now_ms(),
            inner: Mutex::default(),
        };
        if let Some((root, mutex)) = &board.overlay {
            // The MCP process holds a shared installation lock. No exclusive upgrade can be in progress.
            let _ = fs::remove_file(root.state("overlay.shutdown"));
            let _ = board.publish(&Tasks::default());
            if cfg!(windows) {
                show_overlay(root, mutex);
            }
        }
        board
    }

    /// Colors already in use by other conversations here or in another
    /// installation process, so a new agent avoids them when it can.
    fn avoid_colors(&self, inner: &BTreeMap<String, Entry>, key: &str) -> Vec<String> {
        let mut avoid = Vec::new();
        for (other, entry) in inner {
            if other == key {
                continue;
            }
            if let Some(color) = crate::colors::effective_color(&self.root, &entry.label) {
                avoid.push(color);
            } else if crate::colors::usable(&entry.color) {
                avoid.push(entry.color.clone());
            }
        }
        if let Ok(entries) = fs::read_dir(self.root.state("activity")) {
            for entry in entries.flatten() {
                let path = entry.path();
                if path == self.file || path.extension().and_then(|e| e.to_str()) != Some("json") {
                    continue;
                }
                let Ok(bytes) = fs::read(&path) else {
                    continue;
                };
                let Ok(doc) = serde_json::from_slice::<Value>(&bytes) else {
                    continue;
                };
                for agent in doc["agents"].as_array().into_iter().flatten() {
                    if let Some(color) =
                        agent["color"].as_str().filter(|c| crate::colors::usable(c))
                    {
                        avoid.push(color.to_owned());
                    }
                }
            }
        }
        avoid
    }

    pub fn begin(
        &self,
        key: &str,
        label: &str,
        tool: &str,
        desktop: bool,
        title: &str,
    ) -> Result<(), String> {
        let before = self.root.control();
        if before.stopped || crate::policy::suspended(&self.root, key) {
            // Let the normal policy gate report the hold. Never wake or resume a dismissed Stop.
            return Ok(());
        }
        let mut inner = self
            .inner
            .lock()
            .map_err(|_| "controller_unavailable: activity state unavailable. Nothing sent.")?;
        // Only a new color allocation needs to scan other conversations.
        // Read the owner's current choice on every action.
        let color = crate::colors::effective_color(&self.root, label).unwrap_or_else(|| {
            let avoid = self.avoid_colors(&inner.active, key);
            crate::colors::resolve(&self.root, label, &avoid)
        });
        inner.retired.retain(|(id, _)| id != key);
        let entry = inner.active.entry(key.to_owned()).or_insert_with(|| Entry {
            label: String::new(),
            color: color.clone(),
            desktop,
            action: "",
            title: String::new(),
            finishing: false,
            outcome: "",
            busy: false,
            changed_ms: 0,
        });
        entry.finishing = tool == "presence_finish";
        if !title.trim().is_empty() {
            entry.title = title
                .trim()
                .chars()
                .filter(|c| !c.is_control())
                .take(160)
                .collect();
        }
        entry.label = label.to_owned();
        entry.color = color;
        entry.desktop = desktop;
        entry.action = action(tool);
        entry.busy = true;
        entry.changed_ms = state::now_ms();
        publish_activity(|| self.publish(&inner))
            .map_err(|_| "controller_unavailable: activity publication failed. Nothing sent.")?;
        drop(inner);
        if let Some((root, mutex)) = &self.overlay {
            // The first wake may race a retiring overlay. Require a fresh
            // acknowledgment from this conversation even after a second wake.
            for _ in 0..2 {
                let now = root.control();
                if now.stopped
                    || now.changed_ms != before.changed_ms
                    || crate::policy::suspended(root, key)
                {
                    return Err(
                        "interrupted: controller changed. Nothing sent. Observe again.".into(),
                    );
                }
                show_overlay(root, mutex);
                if crate::desktop::ready_for(root, key) {
                    return Ok(());
                }
            }
            return Err("controller_unavailable: owner overlay did not acknowledge this session. Nothing sent.".into());
        }
        Ok(())
    }

    pub fn end(&self, key: &str, result: &Result<Value, String>, cancelled: bool) {
        let Ok(mut inner) = self.inner.lock() else {
            return;
        };
        let Some(entry) = inner.active.get_mut(key) else {
            return;
        };
        entry.outcome = match result {
            _ if cancelled => "cancelled",
            Ok(v) if v["uncertain"] == true => "uncertain",
            Err(e)
                if e.contains("interrupted")
                    || e.contains("uncertain")
                    || e.contains("Never replay") =>
            {
                "uncertain"
            }
            _ if entry.outcome == "uncertain" => "uncertain",
            Err(_) => "failed",
            Ok(v) if v["ok"] == false || v["error"].is_string() => "failed",
            _ => "",
        };
        entry.busy = false;
        entry.changed_ms = state::now_ms();
        if entry.finishing && entry.outcome.is_empty() {
            inner.retire(key, true);
        }
        let _ = self.publish(&inner);
    }

    pub fn close(&self, key: &str) {
        self.retire(key, false);
    }

    pub fn complete(&self, key: &str) {
        self.retire(key, true);
    }

    fn retire(&self, key: &str, confirmed: bool) {
        let Ok(mut inner) = self.inner.lock() else {
            return;
        };
        inner.retire(key, confirmed);
        let _ = self.publish(&inner);
    }

    fn publish(&self, tasks: &Tasks) -> std::io::Result<()> {
        let agents: Vec<Value> = tasks.active
            .iter()
            .map(|(key,e)| {
                let color = crate::colors::effective_color(&self.root, &e.label)
                    .filter(|c| crate::colors::usable(c))
                    .unwrap_or_else(|| e.color.clone());
                json!({"modeKey":key,"modeIntegration":crate::policy::integration(),"label": e.label, "agentKey": crate::colors::key(&e.label), "color": color,
                    "route": if e.desktop {"desktop"} else {"browser"}, "action": e.action,
                    "title": e.title, "busy": e.busy, "outcome": e.outcome, "changed_ms": e.changed_ms})
            })
            .collect();
        let retired: BTreeMap<_, _> = tasks.retired.iter().cloned().collect();
        let body = json!({"pid": std::process::id(), "started_ms":self.started_ms,"agents": agents,"retired":retired}).to_string();
        state::write_atomic(&self.file, body.as_bytes())
    }
}

impl Drop for Board {
    fn drop(&mut self) {
        let _ = fs::remove_file(&self.file);
    }
}

#[cfg(windows)]
fn show_overlay(root: &Root, mutex: &str) {
    use std::os::windows::ffi::OsStrExt;
    use windows_sys::Win32::System::Threading::{
        CreateProcessW, CREATE_NEW_PROCESS_GROUP, DETACHED_PROCESS, PROCESS_INFORMATION,
        STARTUPINFOW,
    };
    use windows_sys::Win32::{Foundation::CloseHandle, System::Threading::OpenMutexW};
    let name: Vec<u16> = mutex.encode_utf16().chain(Some(0)).collect();
    // SAFETY: NUL-terminated name, SYNCHRONIZE only; the handle is closed at once.
    let running = unsafe {
        let h = OpenMutexW(0x0010_0000, 0, name.as_ptr());
        if !h.is_null() {
            CloseHandle(h);
        }
        !h.is_null()
    };
    if running {
        use windows_sys::Win32::System::Threading::{OpenEventW, SetEvent, EVENT_MODIFY_STATE};
        let event: Vec<u16> = format!("{mutex}.Wake")
            .encode_utf16()
            .chain(Some(0))
            .collect();
        // SAFETY: OpenEventW receives a terminated name, and we own this handle.
        unsafe {
            let wake = OpenEventW(EVENT_MODIFY_STATE, 0, event.as_ptr());
            if !wake.is_null() {
                SetEvent(wake);
                CloseHandle(wake);
            }
        }
        return;
    }
    if !crate::desktop::verified(root) {
        return;
    }
    // The resident overlay must never inherit the stdio client's pipe handles.
    let encode = |s: &std::ffi::OsStr| s.encode_wide().chain(Some(0)).collect::<Vec<u16>>();
    let app = encode(root.file(crate::desktop::HELPER).as_os_str());
    let cwd = encode(std::env::temp_dir().as_os_str());
    let mut command = encode(std::ffi::OsStr::new(&format!(
        "KeebzyDesktop.exe --overlay {mutex}"
    )));
    // SAFETY: owned NUL-terminated buffers live throughout CreateProcessW, which
    // has a mutable command line, no inherited handles and zeroed output structs.
    unsafe {
        let mut info: PROCESS_INFORMATION = std::mem::zeroed();
        let mut startup: STARTUPINFOW = std::mem::zeroed();
        startup.cb = std::mem::size_of::<STARTUPINFOW>() as u32;
        if CreateProcessW(
            app.as_ptr(),
            command.as_mut_ptr(),
            std::ptr::null(),
            std::ptr::null(),
            0,
            DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP,
            std::ptr::null(),
            cwd.as_ptr(),
            &startup,
            &mut info,
        ) != 0
        {
            CloseHandle(info.hProcess);
            CloseHandle(info.hThread);
        }
    }
}

#[cfg(unix)]
fn show_overlay(root: &Root, _: &str) {
    use std::process::Stdio;
    if crate::desktop::visible(root) || !crate::desktop::verified(root) {
        return;
    }
    if let Ok(mut command) = crate::unix::companion(root) {
        if let Ok(mut process) = command
            .arg("--overlay")
            .stdin(Stdio::null())
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .spawn()
        {
            std::thread::spawn(move || {
                let _ = process.wait();
            });
        }
    }
}
#[cfg(not(any(windows, unix)))]
fn show_overlay(_: &Root, _: &str) {}

#[cfg(test)]
mod tests {
    use super::Board;
    use crate::state::Root;
    use serde_json::{json, Value};
    use std::{fs, time::Duration};

    #[test]
    fn activity_publication_recovers_only_from_bounded_sharing_failures() {
        let mut calls = 0;
        super::publish_activity(|| {
            calls += 1;
            if calls == 1 {
                Err(std::io::Error::from_raw_os_error(32))
            } else {
                Ok(())
            }
        })
        .unwrap();
        assert_eq!(calls, 2);
        for (code, expected) in [(32, 4), (112, 1)] {
            calls = 0;
            let error = super::publish_activity(|| {
                calls += 1;
                Err(std::io::Error::from_raw_os_error(code))
            })
            .unwrap_err();
            assert_eq!(calls, expected);
            assert_eq!(error.raw_os_error(), Some(code));
        }
    }

    #[test]
    fn task_boundaries_distinguish_thinking_completion_failure_and_disconnect() {
        let root = Root(
            std::env::temp_dir().join(format!("keebzy-lifecycle-{}", crate::state::random_hex(8))),
        );
        let board = Board::new(&root, false);
        let state = || serde_json::from_slice::<Value>(&fs::read(&board.file).unwrap()).unwrap();
        let start = |key: &str, tool: &str| {
            board
                .begin(key, "Same agent", tool, false, "Named task")
                .unwrap();
        };
        for key in ["a", "b"] {
            start(key, "list_pages");
            board.end(key, &Ok(json!({"title":"untrusted page title"})), false);
        }
        assert_eq!(state()["agents"].as_array().unwrap().len(), 2);
        assert_eq!(state()["agents"][0]["busy"], false);
        assert!(!state().to_string().contains("untrusted"));
        start("a", "presence_finish");
        board.end("a", &Ok(json!({})), false);
        assert_eq!(state()["retired"]["a"], "complete");
        assert_eq!(state()["agents"][0]["modeKey"], "b");
        board.close("b");
        assert_eq!(state()["retired"]["b"], "disconnected");
        for (key, result, cancelled, reason) in [
            ("a", Ok(json!({})), true, "cancelled"),
            ("b", Err("input_busy".into()), false, "failed"),
            (
                "c",
                Ok(json!({"ok":false,"uncertain":true})),
                false,
                "uncertain",
            ),
            ("d", Ok(json!({})), false, "complete"),
        ] {
            start(key, "click");
            assert!(state()["retired"].get(key).is_none());
            board.end(key, &result, cancelled);
            board.complete(key);
            assert_eq!(state()["retired"][key], reason);
        }
        assert!(state()["agents"].as_array().unwrap().is_empty());
        assert!(!state().to_string().contains("Named task"));
        drop(board);
        let _ = fs::remove_dir_all(&root.0);
    }

    #[test]
    fn activity_uses_persisted_color_and_publishes_agent_key() {
        let root = Root(
            std::env::temp_dir().join(format!("keebzy-activity-{}", crate::state::random_hex(8))),
        );
        fs::create_dir_all(root.state("activity")).unwrap();
        let board = Board::new(&root, false);
        let auto = crate::colors::resolve(&root, "Fixture agent", &[]);
        board
            .begin("a", "Fixture agent", "list_windows", true, "Trusted task")
            .unwrap();
        board.end("a", &Ok(json!({"title": "Window"})), false);
        let file = root
            .state("activity")
            .join(format!("{}.json", std::process::id()));
        let doc: Value = serde_json::from_slice(&fs::read(&file).unwrap()).unwrap();
        assert_eq!(doc["agents"][0]["color"], auto);
        assert_eq!(doc["agents"][0]["title"], "Trusted task");
        assert!(!doc.to_string().contains("Window"));
        assert_eq!(
            doc["agents"][0]["agentKey"],
            crate::colors::key("Fixture agent")
        );
        let chosen = if auto == "yellow" { "red" } else { "yellow" };
        crate::colors::set_color(&root, "Fixture agent", chosen).unwrap();
        board
            .begin("a", "Fixture agent", "list_windows", true, "")
            .unwrap();
        let doc: Value = serde_json::from_slice(&fs::read(&file).unwrap()).unwrap();
        assert_eq!(doc["agents"][0]["color"], chosen);
        drop(board);
        std::thread::sleep(Duration::from_millis(5));
        let _ = fs::remove_dir_all(&root.0);
    }
}
