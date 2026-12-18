//! The native adapter has only its parent's stdio channel. No service or network listener.
use crate::state::{self, Root};
use serde_json::{json, Value};
use std::{
    fs,
    io::{self, BufRead, BufReader, Write},
    path::{Path, PathBuf},
    process::{Child, Command, Stdio},
    sync::{
        atomic::{AtomicBool, Ordering},
        mpsc,
    },
    thread,
    time::{Duration, Instant},
};

const SOURCE: &str = include_str!("Desktop.cs");
const OVERLAY: &str = include_str!("Overlay.cs");
/// Embedded in the helper as a resource: the approved Keebzy wordmark.
const WORDMARK: (&str, &[u8]) = (
    "KeebzyWordmark.png",
    include_bytes!("../extension/keebzy-wordmark.png"),
);
/// Embedded in the helper as resources: Inter, SIL Open Font License 1.1.
const FONTS: [(&str, &[u8]); 2] = [
    (
        "Inter-Regular.ttf",
        include_bytes!("../assets/fonts/Inter-Regular.ttf"),
    ),
    (
        "Inter-SemiBold.ttf",
        include_bytes!("../assets/fonts/Inter-SemiBold.ttf"),
    ),
];
pub const HELPER: &str = "KeebzyDesktop.exe";

fn framework() -> PathBuf {
    PathBuf::from(std::env::var_os("SystemRoot").unwrap_or_default())
        .join(r"Microsoft.NET\Framework64\v4.0.30319")
}
pub fn available() -> bool {
    cfg!(all(windows, target_arch = "x86_64"))
        && [
            "csc.exe",
            "WPF/UIAutomationClient.dll",
            "WPF/UIAutomationTypes.dll",
            "WPF/WindowsBase.dll",
            "System.Windows.Forms.dll",
            "System.Web.Extensions.dll",
        ]
        .iter()
        .all(|name| framework().join(name).is_file())
}

pub fn build(root: &Path) -> io::Result<String> {
    let dir = framework();
    let src = root.join("state").join("Desktop.cs");
    let overlay = root.join("state").join("Overlay.cs");
    let exe = root.join(HELPER);
    fs::write(&src, SOURCE)?;
    fs::write(&overlay, OVERLAY)?;
    let mut resources: Vec<(&str, PathBuf)> = Vec::new();
    for (name, bytes) in FONTS.iter() {
        let path = root.join("state").join(name);
        fs::write(&path, bytes)?;
        resources.push((*name, path));
    }
    let mark = root.join("state").join(WORDMARK.0);
    fs::write(&mark, WORDMARK.1)?;
    resources.push((WORDMARK.0, mark));
    let mut compiler = Command::new(dir.join("csc.exe"));
    compiler.args([
        "/nologo",
        "/target:winexe",
        "/optimize+",
        "/platform:x64",
        "/r:System.Drawing.dll",
        "/r:System.Windows.Forms.dll",
        "/r:System.Web.Extensions.dll",
    ]);
    for reference in [
        "UIAutomationClient.dll",
        "UIAutomationTypes.dll",
        "WindowsBase.dll",
    ] {
        compiler.arg(format!("/r:{}", dir.join("WPF").join(reference).display()));
    }
    for (name, path) in &resources {
        compiler.arg(format!("/resource:{},{}", path.display(), name));
    }
    let output = compiler
        .arg(format!("/out:{}", exe.display()))
        .arg(&src)
        .arg(&overlay)
        .output()?;
    fs::remove_file(src)?;
    fs::remove_file(overlay)?;
    for (_, path) in resources {
        fs::remove_file(path)?;
    }
    if !output.status.success() {
        return Err(io::Error::other(format!(
            "desktop compilation failed: {} {}",
            String::from_utf8_lossy(&output.stdout),
            String::from_utf8_lossy(&output.stderr)
        )));
    }
    Ok(state::sha256_hex(&fs::read(exe)?))
}

/// The overlay runs from the helper and exits by itself a few seconds after
/// the last conversation closes. Wait for that before replacing or deleting it.
pub fn wait_until_free(root: &Path) {
    let exe = root.join(HELPER);
    let deadline = Instant::now() + Duration::from_secs(8);
    while exe.exists()
        && fs::OpenOptions::new().write(true).open(&exe).is_err()
        && Instant::now() < deadline
    {
        thread::sleep(Duration::from_millis(100));
    }
}

pub fn verified(root: &Root) -> bool {
    let Ok(cfg) = root.config() else { return false };
    fs::read(root.file(HELPER))
        .is_ok_and(|bytes| cfg["desktop_sha256"] == state::sha256_hex(&bytes))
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
        let mut command = Command::new(root.file(HELPER));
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
        cancel: &AtomicBool,
    ) -> Result<Value, String> {
        if cancel.load(Ordering::Acquire) {
            return Err("request_cancelled".into());
        }
        let blocked = self.monitor.check();
        let revision = self.monitor.revision;
        let write = matches!(
            name,
            "desktop_action" | "desktop_fill" | "focus_window" | "press_key"
        );
        let input = matches!(name, "desktop_action" | "desktop_fill" | "press_key");
        if self.monitor.enabled() && write {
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
        let request = json!({"client":client,"op":name,"args":args,"epoch":epoch,
            "check_peer":self.monitor.enabled(),"protected":self.protected});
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
        writeln!(self.proc.stdin.as_mut().unwrap(), "{request}").map_err(|_| uncertain)?;
        let deadline = Instant::now() + Duration::from_secs(if input { 55 } else { 15 });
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
            match reply {
                Ok(value) if value["check_peer"] == true && input => {
                    // The helper is waiting before dispatch. Dropping it on
                    // refusal discards the review and its observation tokens.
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
