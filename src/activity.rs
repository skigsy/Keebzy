//! What each conversation in this process is doing, published for the owner's
//! desktop overlay. Agent names, tool actions and page or window titles only:
//! never URLs, typed values or page text.
use crate::state::{self, Root};
use serde_json::{json, Value};
use std::{
    collections::BTreeMap,
    fs,
    path::PathBuf,
    sync::Mutex,
    time::{Duration, Instant},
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
    target: String,
    busy: bool,
    changed_ms: u64,
}

pub struct Board {
    root: Root,
    file: PathBuf,
    overlay: Option<(Root, String)>,
    inner: Mutex<(BTreeMap<String, Entry>, Option<Instant>)>,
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
            inner: Mutex::new((BTreeMap::new(), None)),
        };
        if let Some((root, mutex)) = &board.overlay {
            // The MCP process holds a shared installation lock. No exclusive upgrade can be in progress.
            let _ = fs::remove_file(root.state("overlay.shutdown"));
            board.publish(&BTreeMap::new());
            show_overlay(root, mutex);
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

    pub fn begin(&self, key: &str, label: &str, tool: &str, desktop: bool) {
        let Ok(mut inner) = self.inner.lock() else {
            return;
        };
        let avoid = self.avoid_colors(&inner.0, key);
        let color = crate::colors::resolve(&self.root, label, &avoid);
        let entry = inner.0.entry(key.to_owned()).or_insert_with(|| Entry {
            label: String::new(),
            color: color.clone(),
            desktop,
            action: "",
            target: String::new(),
            busy: false,
            changed_ms: 0,
        });
        if entry.desktop != desktop {
            entry.target.clear();
        }
        entry.label = label.to_owned();
        entry.color = color;
        entry.desktop = desktop;
        entry.action = action(tool);
        entry.busy = true;
        entry.changed_ms = state::now_ms();
        self.publish(&inner.0);
        if let Some((root, mutex)) = &self.overlay {
            if inner
                .1
                .is_none_or(|at| at.elapsed() > Duration::from_secs(2))
            {
                inner.1 = Some(Instant::now());
                show_overlay(root, mutex);
            }
        }
    }

    /// Titles come from the result the agent just received; reads that list
    /// many pages or windows keep the previous target.
    pub fn end(&self, key: &str, result: &Result<Value, String>) {
        let Ok(mut inner) = self.inner.lock() else {
            return;
        };
        let Some(entry) = inner.0.get_mut(key) else {
            return;
        };
        if let Ok(v) = result {
            let title = v["after"]["title"].as_str().or_else(|| v["title"].as_str());
            if let Some(title) = title {
                entry.target = title.chars().filter(|c| !c.is_control()).take(80).collect();
            }
        }
        entry.busy = false;
        entry.changed_ms = state::now_ms();
        self.publish(&inner.0);
    }

    pub fn close(&self, key: &str) {
        let Ok(mut inner) = self.inner.lock() else {
            return;
        };
        if inner.0.remove(key).is_some() {
            self.publish(&inner.0);
        }
    }

    fn publish(&self, agents: &BTreeMap<String, Entry>) {
        let agents: Vec<Value> = agents
            .iter()
            .map(|(key,e)| {
                let color = crate::colors::effective_color(&self.root, &e.label)
                    .filter(|c| crate::colors::usable(c))
                    .unwrap_or_else(|| e.color.clone());
                json!({"modeKey":key,"modeIntegration":crate::policy::integration(),"label": e.label, "agentKey": crate::colors::key(&e.label), "color": color,
                    "route": if e.desktop {"desktop"} else {"browser"}, "action": e.action,
                    "target": e.target, "busy": e.busy, "changed_ms": e.changed_ms})
            })
            .collect();
        let body = json!({"pid": std::process::id(), "agents": agents}).to_string();
        // Best effort: the overlay is a view, never a gate for the agent.
        let _ = state::write_atomic(&self.file, body.as_bytes());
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
    if running || !crate::desktop::verified(root) {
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

#[cfg(not(windows))]
fn show_overlay(_: &Root, _: &str) {}

#[cfg(test)]
mod tests {
    use super::Board;
    use crate::state::Root;
    use serde_json::{json, Value};
    use std::{fs, time::Duration};

    #[test]
    fn activity_uses_persisted_color_and_publishes_agent_key() {
        let root = Root(
            std::env::temp_dir().join(format!("keebzy-activity-{}", crate::state::random_hex(8))),
        );
        fs::create_dir_all(root.state("activity")).unwrap();
        let board = Board::new(&root, false);
        let auto = crate::colors::resolve(&root, "Fixture agent", &[]);
        board.begin("a", "Fixture agent", "list_windows", true);
        board.end("a", &Ok(json!({"title": "Window"})));
        let file = root
            .state("activity")
            .join(format!("{}.json", std::process::id()));
        let doc: Value = serde_json::from_slice(&fs::read(&file).unwrap()).unwrap();
        assert_eq!(doc["agents"][0]["color"], auto);
        assert_eq!(
            doc["agents"][0]["agentKey"],
            crate::colors::key("Fixture agent")
        );
        let chosen = if auto == "yellow" { "red" } else { "yellow" };
        crate::colors::set_color(&root, "Fixture agent", chosen).unwrap();
        board.begin("a", "Fixture agent", "list_windows", true);
        let doc: Value = serde_json::from_slice(&fs::read(&file).unwrap()).unwrap();
        assert_eq!(doc["agents"][0]["color"], chosen);
        drop(board);
        std::thread::sleep(Duration::from_millis(5));
        let _ = fs::remove_dir_all(&root.0);
    }
}
