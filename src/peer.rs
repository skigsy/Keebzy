//! Read-only Windows controller observer. Only the session
//! identity and a file cursor survive a check. Never control the other app.
use serde_json::Value;
use std::{
    fs::File,
    io::{self, Read, Seek, SeekFrom},
    path::PathBuf,
    time::SystemTime,
};

pub fn message(code: &str) -> String {
    let why = if code == "peer_control" {
        "Another app is controlling this PC"
    } else {
        "Keebzy cannot verify controller status"
    };
    format!("{code}: {why}. Wait for control to return, then observe again. Do not switch drivers or replay an action.")
}

#[derive(Default)]
pub struct Monitor {
    enabled: bool,
    automatic: bool,
    external: bool,
    path: Option<PathBuf>,
    created: Option<SystemTime>,
    offset: u64,
    session: Option<(u32, String)>,
    unavailable: bool,
    pub revision: u64,
}

impl Monitor {
    pub fn new(config: &Value) -> Self {
        // Preserve the privacy setting of older installs with no selection.
        let enabled = !config["yield_to"].is_null() && config["yield_to"] != "off";
        let automatic = config["yield_to"] == "auto";
        let path = (automatic || config["yield_to"] == "muse")
            .then(|| std::env::var_os("LOCALAPPDATA"))
            .flatten()
            .map(PathBuf::from)
            .filter(|p| p.is_absolute())
            .map(|p| p.join("Packages/Facebook.Muse_8xx8rvfyw5nnt/LocalState/logs/debug.jsonl"));
        Self {
            enabled,
            automatic,
            path,
            ..Self::default()
        }
    }

    pub fn enabled(&self) -> bool {
        self.enabled
    }

    pub fn check(&mut self) -> Option<&'static str> {
        if !self.enabled {
            return None;
        }
        let signal = external_control();
        if let Ok(active) = signal {
            if active != self.external {
                self.external = active;
                self.revision += 1;
            }
        }
        let failed = signal.is_err() || self.poll().is_err();
        if self.unavailable != failed {
            self.revision += 1;
            self.unavailable = failed;
        }
        if failed {
            Some("peer_unavailable")
        } else {
            (self.external || self.session.is_some()).then_some("peer_control")
        }
    }

    fn poll(&mut self) -> io::Result<()> {
        if cfg!(unix) && self.automatic && self.path.is_none() {
            return Ok(());
        }
        let path = self.path.as_ref().ok_or(io::ErrorKind::NotFound)?;
        let mut file = match File::open(path) {
            Err(e) if self.automatic && e.kind() == io::ErrorKind::NotFound => {
                // Muse is optional. Preserve a known session through rotation.
                self.created = None;
                self.offset = 0;
                return self.check_process();
            }
            other => other?,
        };
        let meta = file.metadata()?;
        let created = meta.created().ok();
        if self.created != created || meta.len() < self.offset {
            self.offset = 0;
            self.created = created;
            // Rotation alone is not proof that a live session ended.
        }
        // Keep allocations bounded even when opening an existing log.
        let mut buf = Vec::new();
        while meta.len() > self.offset {
            let before = self.offset;
            file.seek(SeekFrom::Start(self.offset))?;
            buf.clear();
            (&mut file)
                .take((meta.len() - before).min(1024 * 1024))
                .read_to_end(&mut buf)?;
            for line in buf.split_inclusive(|b| *b == b'\n') {
                if !line.ends_with(b"\n") {
                    break;
                }
                self.apply(line);
                self.offset += line.len() as u64;
            }
            // Re-read an incomplete last record on the next check. A partial
            // tail is normal while another app is writing its log; it is not
            // evidence that the controller cannot be observed.
            if self.offset == before {
                break;
            }
        }
        self.check_process()
    }

    fn check_process(&mut self) -> io::Result<()> {
        if let Some((pid, _)) = &self.session {
            if !running(*pid)? {
                self.session = None;
                self.revision += 1;
            }
        }
        Ok(())
    }

    fn apply(&mut self, line: &[u8]) {
        let Ok(text) = std::str::from_utf8(line) else {
            return;
        };
        if !text.contains("computer_session_") && !text.contains("[Instance] pid=") {
            return;
        }
        let Ok(doc) = serde_json::from_str::<Value>(text) else {
            return;
        };
        let Some(msg) = doc["message"].as_str() else {
            return;
        };
        let Some(pid) = doc["pid"]
            .as_u64()
            .and_then(|v| u32::try_from(v).ok())
            .filter(|v| *v > 0)
        else {
            return;
        };
        if msg.starts_with("[Instance] pid=") {
            if self.session.as_ref().is_some_and(|(old, _)| *old != pid) {
                self.session = None;
                self.revision += 1;
            }
        } else if let Some(fields) = msg.strip_prefix("[Event] node/computer_session_started ") {
            let id = fields
                .split_ascii_whitespace()
                .find_map(|s| s.strip_prefix("session_id="))
                .unwrap_or("");
            self.session = Some((pid, id.chars().take(128).collect()));
            self.revision += 1;
        } else if let Some(payload) = msg.strip_prefix("[hatch_node_operations] ") {
            let Ok(event) = serde_json::from_str::<Value>(payload) else {
                return;
            };
            if event["event_type"] == "computer_session_ended"
                && self.session.as_ref().is_some_and(|(p, id)| {
                    *p == pid && !id.is_empty() && event["session_id"] == *id
                })
            {
                self.session = None;
                self.revision += 1;
            }
        }
    }
}

#[cfg(windows)]
fn external_control() -> io::Result<bool> {
    use windows_sys::Win32::{Foundation::CloseHandle, System::Threading::OpenEventW};
    // SAFETY: the name is static and NUL-terminated. Existence is the signal.
    // Ask only for SYNCHRONIZE and never retain a handle between checks.
    unsafe {
        let h = OpenEventW(
            0x100000,
            0,
            windows_sys::w!("Local\\Keebzy.ExternalControl.v1"),
        );
        if h.is_null() {
            let error = io::Error::last_os_error();
            return if error.kind() == io::ErrorKind::NotFound {
                Ok(false)
            } else {
                Err(error)
            };
        }
        CloseHandle(h);
        Ok(true)
    }
}

#[cfg(not(windows))]
fn external_control() -> io::Result<bool> {
    Ok(false)
}

#[cfg(windows)]
fn running(pid: u32) -> io::Result<bool> {
    use windows_sys::Win32::{
        Foundation::{CloseHandle, ERROR_INVALID_PARAMETER},
        System::Threading::{
            OpenProcess, QueryFullProcessImageNameW, PROCESS_QUERY_LIMITED_INFORMATION,
        },
    };
    let mut image = [0u16; 1024];
    let mut size = image.len() as u32;
    // SAFETY: query only, output length is in UTF-16 units. Close the owned
    // handle even if the process exited between the two calls.
    unsafe {
        let process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
        if process.is_null() {
            let err = io::Error::last_os_error();
            return if err.raw_os_error() == Some(ERROR_INVALID_PARAMETER as i32) {
                Ok(false)
            } else {
                Err(err)
            };
        }
        let ok = QueryFullProcessImageNameW(process, 0, image.as_mut_ptr(), &mut size);
        let err = io::Error::last_os_error();
        CloseHandle(process);
        if ok == 0 {
            return Err(err);
        }
    }
    Ok(String::from_utf16_lossy(&image[..size as usize])
        .rsplit('\\')
        .next()
        .is_some_and(|s| s.eq_ignore_ascii_case("Muse.Root.exe")))
}

#[cfg(not(windows))]
fn running(_: u32) -> io::Result<bool> {
    Err(io::ErrorKind::Unsupported.into())
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn only_matching_end_or_new_process_releases() {
        let mut monitor = Monitor::default();
        let event =
            |pid, message: &str| serde_json::to_vec(&json!({"pid":pid,"message":message})).unwrap();
        monitor.apply(&event(42, "[Approval] opened for computer.control"));
        assert!(monitor.session.is_none());
        monitor.apply(&event(
            42,
            "[Event] node/computer_session_started session_id=cc-1",
        ));
        monitor.apply(b"invalid computer_session_ended");
        let end = r#"[hatch_node_operations] {"event_type":"computer_session_ended","session_id":"cc-1"}"#;
        monitor.apply(&event(43, end));
        monitor.apply(&event(42, &end.replace("cc-1", "cc-2")));
        assert_eq!(monitor.session, Some((42, "cc-1".into())));
        monitor.apply(&event(42, end));
        assert!(monitor.session.is_none());
        monitor.apply(&event(
            42,
            "[Event] node/computer_session_started session_id=cc-2",
        ));
        monitor.apply(&event(43, "[Instance] pid=43"));
        assert!(monitor.session.is_none());
        assert_eq!(monitor.revision, 4);
    }

    #[test]
    fn auto_without_muse_and_explicit_opt_out() {
        let mut auto = Monitor::new(&json!({"yield_to":"auto"}));
        auto.path = Some(std::env::temp_dir().join(crate::state::random_hex(16)));
        assert!(auto.enabled());
        assert!(auto.poll().is_ok());
        let mut off = Monitor::new(&json!({"yield_to":"off"}));
        assert!(off.path.is_none() && !off.enabled());
        assert_eq!(off.check(), None);
    }

    // The matching process check uses the Windows image path. On Unix,
    // requesting that signal explicitly must fail closed.
    #[cfg(unix)]
    #[test]
    fn windows_session_cannot_be_verified_on_unix() {
        let mut monitor = Monitor {
            session: Some((42, "fixture".to_owned())),
            ..Monitor::default()
        };
        assert_eq!(
            monitor.check_process().unwrap_err().kind(),
            io::ErrorKind::Unsupported
        );
        assert!(monitor.session.is_some());
    }

    #[cfg(windows)]
    #[test]
    fn partial_tail_waits_without_becoming_unavailable_or_changing_revision() {
        let mut monitor = Monitor::new(&json!({"yield_to":"auto"}));
        let file = std::env::temp_dir().join(crate::state::random_hex(16));
        monitor.path = Some(file.clone());
        monitor.enabled = true;
        let started =
            r#"{"pid":42,"message":"[Event] node/computer_session_started session_id=cc-1"}"#;
        std::fs::write(&file, format!("{started}\n{{\"pid\":42")).unwrap();
        assert_eq!(monitor.check(), None);
        let revision = monitor.revision;
        for _ in 0..4 {
            assert_eq!(monitor.check(), None);
            assert_eq!(monitor.revision, revision);
        }
        // Finishing the line later is observed without losing the cursor.
        std::fs::write(
            &file,
            format!(
                "{started}\n{}\n",
                r#"{"pid":42,"message":"[Event] unrelated"}"#
            ),
        )
        .unwrap();
        assert_eq!(monitor.check(), None);
        assert_eq!(monitor.revision, revision);
        std::fs::remove_file(file).unwrap();
    }

    #[test]
    fn disabled_missing_partial_large_and_truncated_log() {
        let mut m = Monitor::new(&json!({}));
        assert!(m.path.is_none());
        assert_eq!(m.check(), None);
        let file = std::env::temp_dir().join(crate::state::random_hex(16));
        m.enabled = true;
        m.path = Some(file.clone());
        assert_eq!(m.check(), Some("peer_unavailable"));
        let records = "{}\n".repeat(350000);
        std::fs::write(&file, format!("{records}{{")).unwrap();
        assert_eq!(m.check(), None);
        assert_eq!(m.offset, records.len() as u64);
        std::fs::write(&file, format!("{records}{{}}\n")).unwrap();
        assert_eq!(m.check(), None);
        std::fs::write(&file, "{}\n").unwrap();
        assert_eq!(m.check(), None);
        assert_eq!(m.offset, 3);
        std::fs::remove_file(file).unwrap();
    }
}
