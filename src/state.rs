//! Core state shared by the native host and the MCP server. Everything lives
//! under one install root, so a test install is isolated by its folder.
use hmac::{Hmac, Mac};
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use std::{
    collections::HashMap,
    fs,
    io::{self, Write},
    path::{Path, PathBuf},
    sync::{Mutex, OnceLock},
    time::{Duration, SystemTime, UNIX_EPOCH},
};

pub const CONFIG: &str = "keebzy.json";
pub const DEFAULT_LABEL: &str = "AI agent";

/// Keep removal from cutting a live session off from its Stop state. Windows
/// denies a writer while any reader is active. The remover can delete its handle.
pub fn installation_guard(root: &Path, removing: bool) -> io::Result<fs::File> {
    let mut opts = fs::OpenOptions::new();
    opts.read(true).write(true).create(true).truncate(false);
    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        const SHARE_READ_WRITE: u32 = 3;
        const SHARE_DELETE: u32 = 4;
        opts.share_mode(if removing {
            SHARE_DELETE
        } else {
            SHARE_READ_WRITE
        });
    }
    let file = opts.open(root.join("state/installation.lock"))?;
    #[cfg(unix)]
    if removing {
        file.try_lock()?;
    } else {
        file.try_lock_shared()?;
    }
    Ok(file)
}

pub fn now_ms() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis() as u64)
        .unwrap_or(0)
}

pub fn hex(bytes: &[u8]) -> String {
    bytes.iter().map(|b| format!("{b:02x}")).collect()
}

pub fn random_hex(len: usize) -> String {
    let mut bytes = vec![0; len];
    getrandom::fill(&mut bytes).expect("operating system random source");
    hex(&bytes)
}

pub fn uuid() -> String {
    let s = random_hex(16);
    format!(
        "{}-{}-{}-{}-{}",
        &s[..8],
        &s[8..12],
        &s[12..16],
        &s[16..20],
        &s[20..]
    )
}

pub fn is_hex(s: &str, len: usize) -> bool {
    s.len() == len && s.bytes().all(|b| b.is_ascii_hexdigit())
}

pub fn sha256_hex(data: &[u8]) -> String {
    hex(&Sha256::digest(data))
}

pub fn hmac_hex(key: &str, parts: &[&str]) -> String {
    let mut mac = Hmac::<Sha256>::new_from_slice(key.as_bytes()).expect("any key length");
    for part in parts {
        mac.update(part.as_bytes());
    }
    hex(&mac.finalize().into_bytes())
}

/// Constant-time comparison for equal-length digests.
pub fn same(a: &str, b: &str) -> bool {
    a.len() == b.len()
        && a.bytes()
            .zip(b.bytes())
            .fold(0u8, |acc, (x, y)| acc | (x ^ y))
            == 0
}

pub fn write_atomic(path: &Path, bytes: &[u8]) -> io::Result<()> {
    let tmp = path.with_extension(format!("tmp-{}", random_hex(4)));
    fs::write(&tmp, bytes)?;
    fs::rename(&tmp, path).inspect_err(|_| {
        let _ = fs::remove_file(&tmp);
    })
}

/// Titles are display-only. Drop suspicious metadata before truncation,
/// including URLs, likely access keys, credentials and bidi overrides.
pub fn task_title(raw: &str) -> Option<String> {
    if raw.len() > 2048
        || raw.chars().any(|c| {
            c.is_control() || matches!(c, '\u{202a}'..='\u{202e}' | '\u{2066}'..='\u{2069}')
        })
    {
        return None;
    }
    let title = raw.split_whitespace().collect::<Vec<_>>().join(" ");
    let lower = title.to_ascii_lowercase();
    let folded = lower.replace(['_', '-', ' '], "");
    if title.is_empty()
        || lower.contains("://")
        || lower.contains("bearer ")
        || ["password", "passcode", "token", "secret", "apikey"]
            .iter()
            .any(|key| folded.contains(&format!("{key}:")) || folded.contains(&format!("{key}=")))
        || lower
            .split(|c: char| !c.is_ascii_alphanumeric() && !matches!(c, '-' | '_'))
            .any(|word| {
                word.len() >= 36
                    || (word.len() >= 15
                        && ["sk-", "ghp_", "github_pat_"]
                            .iter()
                            .any(|p| word.starts_with(p)))
            })
    {
        return None;
    }
    Some(title.chars().take(120).collect())
}

#[test]
fn titles_are_bounded_and_never_show_sensitive_metadata() {
    assert_eq!(
        task_title("  Review   invoices  ").as_deref(),
        Some("Review invoices")
    );
    assert_eq!(task_title(&"✓".repeat(150)).unwrap().chars().count(), 120);
    for text in [
        "",
        "abc\u{202e}def",
        "login\nCode",
        "see https://example.org",
        "API-Key = sample",
        "Bearer sample",
        "Secret: sample",
    ] {
        assert!(task_title(text).is_none());
    }
}

/// A display label: printable, trimmed, at most 40 characters.
pub fn label(raw: &str) -> Option<String> {
    let text: String = raw.chars().filter(|c| !c.is_control()).collect();
    let text: String = text.trim().chars().take(40).collect();
    (!text.is_empty()).then_some(text)
}

/// The name people know an agent app by, from the name its MCP client reports.
/// Unknown clients keep their own (sanitized) name.
pub fn client_label(raw: &str) -> Option<String> {
    let name = label(raw)?;
    let lower = name.to_ascii_lowercase();
    let key = ["-mcp-client", "-client", "-vscode", " mcp client"]
        .iter()
        .fold(lower.as_str(), |k, suffix| {
            k.strip_suffix(suffix).unwrap_or(k)
        });
    let known = match key {
        "claude-code" | "claude code" => "Claude Code",
        "claude-ai" | "claude" | "claude-desktop" => "Claude",
        "codex" | "codex-cli" | "openai-codex" => "Codex",
        "cursor" => "Cursor",
        "visual studio code" | "vscode" | "github-copilot" | "copilot" => "VS Code",
        "windsurf" | "codeium" => "Windsurf",
        "cline" => "Cline",
        "roo-code" | "roo code" => "Roo Code",
        "gemini-cli" | "gemini" => "Gemini CLI",
        "antigravity" => "Antigravity",
        "t3code" | "t3-code" | "t3 code" => "T3 Code",
        "orca" => "Orca",
        "zed" => "Zed",
        "goose" => "Goose",
        "continue" => "Continue",
        "opencode" => "OpenCode",
        _ => return Some(name),
    };
    Some(known.to_owned())
}

/// The agent app hosting this MCP server, when the host announces itself in
/// the environment. Shown instead of the inner client's name.
pub fn host_app() -> Option<String> {
    if let Some(name) = std::env::var("KEEBZY_CLIENT").ok().and_then(|v| label(&v)) {
        return Some(name);
    }
    std::env::var_os("T3CODE_THREAD_ID")
        .filter(|v| !v.is_empty())
        .map(|_| "T3 Code".to_owned())
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Control {
    pub stopped: bool,
    /// When the state last changed. Input after a resume needs a later observation.
    pub changed_ms: u64,
}

#[derive(Clone, Debug)]
pub struct Root(pub PathBuf);

impl Root {
    pub fn of_exe() -> io::Result<Self> {
        let exe = std::env::current_exe()?;
        Ok(Root(
            exe.parent().ok_or(io::ErrorKind::NotFound)?.to_path_buf(),
        ))
    }

    pub fn file(&self, name: &str) -> PathBuf {
        self.0.join(name)
    }

    pub fn state(&self, name: &str) -> PathBuf {
        self.0.join("state").join(name)
    }

    pub fn config(&self) -> io::Result<Value> {
        let config: Value = serde_json::from_slice(&fs::read(self.file(CONFIG))?)?;
        if config["schema"] != 1 {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "unsupported install",
            ));
        }
        Ok(config)
    }

    /// Missing means running. Anything unreadable counts as stopped.
    pub fn control(&self) -> Control {
        let closed = Control {
            stopped: true,
            changed_ms: u64::MAX,
        };
        match fs::read(self.state("control.json")) {
            Err(e) if e.kind() == io::ErrorKind::NotFound => Control {
                stopped: false,
                changed_ms: 0,
            },
            Err(_) => closed,
            Ok(bytes) => match serde_json::from_slice::<Value>(&bytes) {
                Ok(v)
                    if (v["state"] == "running" || v["state"] == "stopped")
                        && v["changed_ms"]
                            .as_u64()
                            .is_some_and(|ts| ts > 0 && ts <= i64::MAX as u64) =>
                {
                    Control {
                        stopped: v["state"] == "stopped",
                        changed_ms: v["changed_ms"].as_u64().unwrap_or(u64::MAX),
                    }
                }
                _ => closed,
            },
        }
    }

    pub fn set_control(&self, stopped: bool, by: &str) -> io::Result<Control> {
        let changed_ms = now_ms();
        let state = if stopped { "stopped" } else { "running" };
        let body = json!({"state": state, "changed_ms": changed_ms, "by": by}).to_string();
        write_atomic(&self.state("control.json"), body.as_bytes())?;
        Ok(Control {
            stopped,
            changed_ms,
        })
    }

    /// The SHA-256 of the paired profile's secret, if a profile is paired.
    pub fn paired(&self) -> io::Result<Option<String>> {
        match fs::read(self.state("pairing.json")) {
            Ok(bytes) => {
                let v: Value = serde_json::from_slice(&bytes)?;
                match v["profile"].as_str() {
                    Some(p) if is_hex(p, 64) => Ok(Some(p.to_owned())),
                    _ => Err(io::ErrorKind::InvalidData.into()),
                }
            }
            Err(e) if e.kind() == io::ErrorKind::NotFound => Ok(None),
            Err(e) => Err(e),
        }
    }

    /// The first profile pairs on its own. Replacing it needs the owner in the popup.
    pub fn pair(&self, profile: &str, replace: bool) -> io::Result<()> {
        let body = json!({"profile": profile, "paired_ms": now_ms()}).to_string();
        if replace {
            return write_atomic(&self.state("pairing.json"), body.as_bytes());
        }
        let mut file = fs::OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(self.state("pairing.json"))?;
        file.write_all(body.as_bytes())
    }

    /// Metadata only: never page text, typed values, URLs or keys.
    /// Callers refuse to act when this fails.
    pub fn audit(&self, process: &str, client: &str, event: &str, outcome: &str) -> io::Result<()> {
        static DATABASES: OnceLock<Mutex<HashMap<PathBuf, rusqlite::Connection>>> = OnceLock::new();
        let path = self.state("audit.sqlite");
        let databases = DATABASES.get_or_init(|| Mutex::new(HashMap::new()));
        let mut open = databases
            .lock()
            .map_err(|_| io::Error::other("audit database unavailable"))?;
        if !open.contains_key(&path) {
            let db = rusqlite::Connection::open(&path).map_err(io::Error::other)?;
            db.busy_timeout(Duration::from_secs(3))
                .map_err(io::Error::other)?;
            db.execute_batch(
                "PRAGMA journal_mode=WAL;
                 PRAGMA synchronous=NORMAL;
                 CREATE TABLE IF NOT EXISTS events(ms INTEGER NOT NULL, process TEXT NOT NULL,
                   client TEXT NOT NULL, event TEXT NOT NULL, outcome TEXT NOT NULL);
                 CREATE INDEX IF NOT EXISTS events_age ON events(ms);",
            )
            .map_err(io::Error::other)?;
            open.insert(path.clone(), db);
        }
        let write = (|| -> rusqlite::Result<()> {
            let db = open.get_mut(&path).ok_or(rusqlite::Error::InvalidQuery)?;
            let now = now_ms() as i64;
            let tx = db.transaction()?;
            tx.execute(
                "INSERT INTO events VALUES(?1, ?2, ?3, ?4, ?5)",
                rusqlite::params![now, process, client, event, outcome],
            )?;
            // Prune legacy rows as well as new ones. Keep the latest 10,000 writes
            // within 30 days, even when the clock moves backwards or rows have gaps.
            tx.execute(
                "DELETE FROM events WHERE ms < ?1",
                [now - 30_i64 * 86_400_000],
            )?;
            tx.execute(
                "DELETE FROM events WHERE rowid <=
                        (SELECT rowid FROM events ORDER BY rowid DESC LIMIT 1 OFFSET 10000)",
                [],
            )?;
            tx.commit()
        })();
        if write.is_err() {
            // Reopen cleanly after a busy or corrupt handle.
            open.remove(&path);
        }
        write.map_err(io::Error::other)
    }
}
