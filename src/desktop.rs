//! The native adapter has only its parent's stdio channel. No service or network listener.
use crate::state::{self, Root};
use serde_json::{json, Value};
use std::{
    fs,
    io::{self, BufRead, BufReader, Write},
    path::{Path, PathBuf},
    process::{Child, Stdio},
    sync::{
        atomic::{AtomicBool, Ordering},
        mpsc,
    },
    thread,
    time::{Duration, Instant},
};

#[cfg(unix)]
const BINARY: &[u8] = include_bytes!("companion.py");
#[cfg(unix)]
pub const HELPER: &str = "companion.py";
#[cfg(not(unix))]
const BINARY: &[u8] = include_bytes!(concat!(env!("OUT_DIR"), "/KeebzyDesktop.exe"));
#[cfg(not(unix))]
pub const HELPER: &str = "KeebzyDesktop.exe";

fn framework() -> PathBuf {
    PathBuf::from(std::env::var_os("SystemRoot").unwrap_or_default())
        .join(r"Microsoft.NET\Framework64\v4.0.30319")
}
pub fn available() -> bool {
    if cfg!(any(target_os = "macos", target_os = "linux")) {
        return true;
    }
    !BINARY.is_empty()
        && cfg!(all(windows, target_arch = "x86_64"))
        && [
            "System.Drawing.dll",
            "WPF/UIAutomationClient.dll",
            "WPF/UIAutomationTypes.dll",
            "WPF/WindowsBase.dll",
            "System.Windows.Forms.dll",
            "System.Web.Extensions.dll",
        ]
        .iter()
        .all(|name| framework().join(name).is_file())
}

pub fn payload() -> io::Result<&'static [u8]> {
    if !available() {
        return Err(io::Error::other("desktop_unavailable"));
    }
    Ok(BINARY)
}
pub fn build(root: &Path) -> io::Result<String> {
    if !available() {
        return Err(io::Error::other("desktop_unavailable"));
    }
    let exe = root.join(HELPER);
    fs::write(&exe, BINARY)?;
    if fs::read(exe)? != BINARY {
        return Err(io::Error::other("desktop_copy_failed"));
    }
    Ok(state::sha256_hex(BINARY))
}

/// Only the exclusive installer may retire the persistent owner surface.
pub fn wait_until_free(root: &Path) -> Result<(), String> {
    let exe = root.join(HELPER);
    let signal = root.join("state/overlay.shutdown");
    if !exe.exists() {
        return Ok(());
    }
    let _ = state::write_atomic(&signal, b"1");
    let deadline = Instant::now() + Duration::from_secs(8);
    while exe.exists() {
        #[cfg(unix)]
        let busy = fs::File::open(root.join("state/overlay.lock"))
            .is_ok_and(|lock| lock.try_lock().is_err());
        #[cfg(not(unix))]
        let busy = fs::OpenOptions::new().write(true).open(&exe).is_err();
        if !busy {
            break;
        }
        if Instant::now() >= deadline {
            return Err("Owner controls are still running.".into());
        }
        thread::sleep(Duration::from_millis(100));
    }
    let _ = fs::remove_file(signal);
    Ok(())
}

pub fn verified(root: &Root) -> bool {
    let Ok(cfg) = root.config() else { return false };
    fs::read(root.file(HELPER))
        .is_ok_and(|bytes| bytes == BINARY && cfg["desktop_sha256"] == state::sha256_hex(BINARY))
}

pub fn overlay(root: &Root) -> Value {
    fs::read(root.state("overlay.json"))
        .ok()
        .and_then(|b| serde_json::from_slice(b.strip_prefix(&[239, 187, 191]).unwrap_or(&b)).ok())
        .unwrap_or_default()
}

pub fn visible(root: &Root) -> bool {
    // Sharing contention can make the path briefly inaccessible. Retry a
    // missing heartbeat only, never a stale or explicitly hidden surface.
    let mut v = overlay(root);
    for _ in 0..6 {
        if !v.is_null() {
            break;
        }
        thread::sleep(Duration::from_millis(8));
        v = overlay(root);
    }
    current_report(&v, None, state::now_ms()) && visible_window(root, &v)
}

fn current_report(report: &Value, key: Option<&str>, now: u64) -> bool {
    report["visible"] == true
        && report["heartbeat_ms"]
            .as_u64()
            .is_some_and(|stamp| now.abs_diff(stamp) <= 4000)
        && key.is_none_or(|id| report["colors"][id].is_number())
}

#[cfg(windows)]
fn visible_window(root: &Root, v: &Value) -> bool {
    use windows_sys::Win32::{
        Foundation::CloseHandle,
        System::Threading::{
            OpenProcess, QueryFullProcessImageNameW, PROCESS_QUERY_LIMITED_INFORMATION,
        },
    };
    let Some(pid) = v["pid"].as_u64().and_then(|p| u32::try_from(p).ok()) else {
        return false;
    };
    use windows_sys::Win32::UI::WindowsAndMessaging::{GetWindowThreadProcessId, IsWindowVisible};
    let Some(hwnd) = v["hwnd"].as_i64().filter(|h| *h != 0) else {
        return false;
    };
    let mut owner = 0;
    // SAFETY: Windows validates the opaque HWND and writes one process ID.
    unsafe {
        if IsWindowVisible(hwnd as _) == 0
            || GetWindowThreadProcessId(hwnd as _, &mut owner) == 0
            || owner != pid
        {
            return false;
        }
    }
    let mut image = [0u16; 32768];
    let mut length = image.len() as u32;
    // SAFETY: query-only handle, bounded UTF-16 output, handle always closed.
    unsafe {
        let handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
        if handle.is_null() {
            return false;
        }
        let ok = QueryFullProcessImageNameW(handle, 0, image.as_mut_ptr(), &mut length);
        CloseHandle(handle);
        if ok == 0 {
            return false;
        }
    }
    let path = String::from_utf16_lossy(&image[..length as usize]);
    fs::canonicalize(path)
        .is_ok_and(|p| fs::canonicalize(root.file(HELPER)).is_ok_and(|expected| expected == p))
}
#[cfg(not(windows))]
fn visible_window(root: &Root, report: &Value) -> bool {
    #[cfg(unix)]
    {
        crate::unix::live(root, report)
    }
    #[cfg(not(unix))]
    false
}

pub fn ready(root: &Root) -> bool {
    let end = Instant::now() + Duration::from_secs(2);
    while !visible(root) {
        if Instant::now() >= end {
            return false;
        }
        thread::sleep(Duration::from_millis(40));
    }
    true
}

/// A tray-only process, a retiring capsule, or another task's presentation
/// does not acknowledge the newly published lane.
pub fn ready_for(root: &Root, key: &str) -> bool {
    let end = Instant::now() + Duration::from_secs(3);
    loop {
        let report = overlay(root);
        // Never combine a retired lane with a different, newer heartbeat.
        if current_report(&report, Some(key), state::now_ms()) && visible_window(root, &report) {
            return true;
        }
        if Instant::now() >= end {
            return false;
        }
        thread::sleep(Duration::from_millis(15));
    }
}

#[test]
fn owner_report_requires_one_fresh_visible_snapshot_with_the_requested_lane() {
    let lane = Some("client");
    let mut report = json!({"visible":true,"heartbeat_ms":5000,"colors":{"client":0}});
    assert!(current_report(&report, lane, 9000));
    assert!(!current_report(&report, lane, 9001));
    assert!(!current_report(&report, lane, 999));
    assert!(!current_report(&report, Some("other"), 5000));
    report["visible"] = json!(false);
    assert!(!current_report(&report, lane, 5000));
    assert!(!current_report(&report, None, 5000));
    report["visible"] = json!(true);
    report["colors"] = json!({});
    assert!(!current_report(&report, lane, 5000));
    assert!(current_report(&report, None, 5000));
    report["heartbeat_ms"] = Value::Null;
    assert!(!current_report(&report, None, 5000));
}

fn cursor_title(root: &Root, key: &Value) -> String {
    let file = root
        .state("activity")
        .join(format!("{}.json", std::process::id()));
    let doc: Value = fs::read(file)
        .ok()
        .and_then(|bytes| serde_json::from_slice(&bytes).ok())
        .unwrap_or_default();
    doc["agents"]
        .as_array()
        .into_iter()
        .flatten()
        .find(|a| a["modeKey"] == *key)
        .and_then(|a| {
            a["title"]
                .as_str()
                .filter(|t| !t.is_empty())
                .or_else(|| a["action"].as_str())
        })
        .unwrap_or_default()
        .to_owned()
}

pub struct Desktop {
    monitor: crate::peer::Monitor,
    observed_revision: Option<u64>,
    protected: Value,
    proc: Child,
    replies: mpsc::Receiver<Value>,
}

impl Drop for Desktop {
    fn drop(&mut self) {
        let _ = self.proc.kill();
        let _ = self.proc.wait();
    }
}

impl Desktop {
    pub fn start(root: &Root) -> Result<Self, String> {
        let config = root.config().map_err(|_| "desktop_unavailable")?;
        let monitor = crate::peer::Monitor::new(&config);
        if !verified(root) {
            return Err("desktop_unavailable: verify the native adapter. Nothing sent.".into());
        }
        #[cfg(unix)]
        let mut command = crate::unix::companion(root).map_err(|e| e.to_string())?;
        #[cfg(not(unix))]
        let mut command = std::process::Command::new(root.file(HELPER));
        command
            .current_dir(&root.0)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::null());
        #[cfg(feature = "test-harness")]
        if let Ok(mode) = std::env::var("KEEBZY_TEST_DESKTOP_MODE") {
            if matches!(mode.as_str(), "approve" | "lease" | "deny") {
                command.arg(format!("--test-auto-{mode}"));
            }
        }
        let mut proc = command
            .spawn()
            .map_err(|e| format!("desktop_unavailable: {e}"))?;
        let output = proc.stdout.take().unwrap();
        let (tx, replies) = mpsc::channel();
        thread::spawn(move || {
            for line in BufReader::new(output).lines().map_while(Result::ok) {
                let Ok(v) = serde_json::from_str(&line) else {
                    break;
                };
                if tx.send(v).is_err() {
                    break;
                }
            }
        });
        Ok(Self {
            proc,
            replies,
            monitor,
            observed_revision: None,
            protected: config["protected_apps"].clone(),
        })
    }

    #[allow(clippy::too_many_arguments)]
    pub fn call(
        &mut self,
        root: &Root,
        closed: &AtomicBool,
        client: &str,
        name: &str,
        args: &Value,
        epoch: u64,
        policy: &Value,
        cancel: &AtomicBool,
    ) -> Result<Value, String> {
        if cancel.load(Ordering::Acquire) {
            return Err("request_cancelled".into());
        }
        let blocked = self.monitor.check();
        let revision = self.monitor.revision;
        let input = matches!(
            name,
            "desktop_action" | "desktop_fill" | "focus_window" | "press_key" | "clipboard_write"
        );
        if self.monitor.enabled() && input {
            // Preflight refused before sending anything. Preserve the helper's
            // current window tokens for a fresh control observation.
            if let Some(reason) = blocked {
                return Ok(json!({"error":crate::peer::message(reason)}));
            }
            if self.observed_revision != Some(revision) {
                return Ok(
                    json!({"error":"observe_windows_first: Get a fresh window state before acting."}),
                );
            }
        }
        // Serialize Unix reviews and native writes across MCP processes.
        #[cfg(unix)]
        let _turn = if input {
            let lock = fs::OpenOptions::new()
                .read(true)
                .write(true)
                .create(true)
                .truncate(false)
                .open(root.state("desktop.lock"))
                .map_err(|_| "desktop_lock_unavailable")?;
            lock.try_lock()
                .map_err(|_| "desktop_busy: observe again when the current action finishes")?;
            Some(lock)
        } else {
            None
        };
        let request = json!({"mode":policy["mode"],"modeKey":policy["modeKey"],"modeIntegration":policy["modeIntegration"],"modeRevision":policy["modeRevision"],"modeSource":policy["modeSource"],"client":client,"op":name,"args":args,"epoch":epoch,
            "title":cursor_title(root,&policy["modeKey"]),"color":crate::colors::effective_color(root,client),
            "check_peer":cfg!(unix)||self.monitor.enabled(),"protected":self.protected});
        let uncertain = if input {
            "desktop_interrupted: check the window. An action may have happened. Never replay it."
        } else {
            "desktop_interrupted: observation unavailable. Start again with list_windows."
        };
        if closed.load(Ordering::Acquire) {
            return Err("client_closed".into());
        }
        if cancel.load(Ordering::Acquire) {
            return Err("request_cancelled".into());
        }
        crate::host::write_json_line(self.proc.stdin.as_mut().unwrap(), &request)
            .map_err(|_| uncertain)?;
        let mut budget = Duration::from_secs(if input { 55 } else { 15 });
        if let Some(end) = args["deadlineMs"].as_u64() {
            budget = budget.min(Duration::from_millis(end.saturating_sub(state::now_ms())));
        }
        let mut deadline = Instant::now() + budget;
        loop {
            let reply = self.replies.recv_timeout(Duration::from_millis(60));
            if cancel.load(Ordering::Acquire) {
                return Err("request_cancelled".into());
            }
            let control = root.control();
            if control.stopped || control.changed_ms != epoch {
                return Err("stopped: owner control changed. End this turn. Any in-flight input is uncertain.".into());
            }
            if closed.load(Ordering::Acquire) || Instant::now() > deadline {
                return Err(uncertain.into());
            }
            let key = policy["modeKey"].as_str().unwrap_or_default();
            let current = crate::policy::selected(root, key);
            if crate::policy::suspended(root, key)
                || current["mode"] != policy["mode"]
                || current["modeSource"] != policy["modeSource"]
                || (cfg!(unix) && current["modeRevision"] != policy["modeRevision"])
            {
                return Err("mode_changed: Reobserve. Do not repeat uncertain input.".into());
            }
            match reply {
                Ok(value) if value["reviewPending"] == true && policy["mode"] == "copilot" => {
                    deadline = Instant::now() + budget;
                }
                Ok(value) if value["check_peer"] == true && input => {
                    // The helper is waiting before dispatch. Dropping it on
                    // refusal discards the review and its observation tokens.
                    if cfg!(unix)
                        && (!visible(root)
                            || root
                                .config()
                                .ok()
                                .is_none_or(|cfg| cfg["protected_apps"] != self.protected))
                    {
                        return Err("controller_changed: observe again".into());
                    }
                    if let Some(reason) = self.monitor.check() {
                        return Err(crate::peer::message(reason));
                    }
                    if revision != self.monitor.revision {
                        return Err(
                            "observe_windows_first: Controller status changed during review."
                                .into(),
                        );
                    }
                    writeln!(self.proc.stdin.as_mut().unwrap(), "continue")
                        .map_err(|_| uncertain)?;
                }
                Ok(value) if name == "get_window_state" && value.get("error").is_none() => {
                    // A failed read minted no controls. Let the helper explain
                    // stale windows itself unless the peer actually changed.
                    self.observed_revision = blocked.is_none().then_some(revision);
                    return Ok(value);
                }
                // Input that returns the window afterwards also observed it.
                Ok(value) if value.get("after").is_some_and(Value::is_object) => {
                    self.observed_revision = (blocked.is_none()
                        && self.monitor.check().is_none()
                        && self.monitor.revision == revision)
                        .then_some(revision);
                    return Ok(value);
                }
                Ok(value) => return Ok(value),
                Err(mpsc::RecvTimeoutError::Timeout) => continue,
                _ => return Err(uncertain.into()),
            }
        }
    }
}
