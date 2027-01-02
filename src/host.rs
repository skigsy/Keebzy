//! Native messaging host. The browser starts the Keebzy executable directly,
//! with the extension origin as its first argument. One process serves one
//! browser profile, and only the paired profile publishes the rendezvous file.
use crate::state::{self, Control, Root};
use serde_json::{json, Value};
use std::{
    collections::HashMap,
    fs,
    io::{self, BufRead, BufReader, Read, Write},
    net::{Shutdown, TcpListener, TcpStream},
    sync::{
        atomic::{AtomicBool, Ordering},
        mpsc, Arc,
    },
    thread,
    time::{Duration, Instant},
};

const MAX_HANDSHAKE: u64 = 256 * 1024;
pub const MAX_COMMAND: usize = 900_000;
const MAX_NATIVE_MESSAGE: usize = 4 * 1024 * 1024;
const MAX_PEERS: usize = 16;
/// External color edits (the desktop overlay writes records directly) are
/// scanned at most this often. Direct owner changes through the host are
/// pushed immediately without waiting for the throttle.
const COLORS_REFRESH: Duration = Duration::from_millis(750);

fn colors_visible(has_profile: bool, paired: &str) -> bool {
    has_profile && paired == "this"
}

fn colors_due(has_sent: bool, checked: Option<Instant>, now: Instant, force: bool) -> bool {
    force || !has_sent || checked.is_none_or(|at| now.duration_since(at) >= COLORS_REFRESH)
}

/// The only methods the extension implements. Anything else drops the client.
pub const METHODS: &[&str] = &[
    "pages",
    "wait",
    "append",
    "finish",
    "open",
    "navigate",
    "snapshot",
    "click",
    "fill",
    "fill_form",
    "verified",
    "close",
    "hover",
    "scroll",
    "screenshot",
    "key",
    "back",
    "reload",
    "status",
];

enum Event {
    Browser(io::Result<Option<Value>>),
    Joined(String, TcpStream),
    Line(String, Value),
    Left(String),
}

fn read_native(input: &mut impl Read) -> io::Result<Option<Value>> {
    let mut size = [0; 4];
    match input.read_exact(&mut size) {
        Ok(()) => {}
        Err(e) if e.kind() == io::ErrorKind::UnexpectedEof => return Ok(None),
        Err(e) => return Err(e),
    }
    let len = u32::from_le_bytes(size) as usize;
    if len > MAX_NATIVE_MESSAGE {
        return Err(io::ErrorKind::InvalidData.into());
    }
    let mut body = vec![0; len];
    input.read_exact(&mut body)?;
    Ok(Some(serde_json::from_slice(&body)?))
}

fn write_native(body: &Value) -> io::Result<()> {
    let bytes = body.to_string();
    let mut out = io::stdout().lock();
    out.write_all(&(bytes.len() as u32).to_le_bytes())?;
    out.write_all(bytes.as_bytes())?;
    out.flush()
}

pub fn read_line(reader: &mut BufReader<TcpStream>) -> io::Result<String> {
    read_bounded_line(reader, MAX_HANDSHAKE)
}

// An authenticated command can contain a whole form. Count the newline
// separately so the limit matches the client's serialized JSON byte count.
fn read_command(reader: &mut impl BufRead) -> io::Result<String> {
    read_bounded_line(reader, MAX_COMMAND as u64 + 1)
}

/// Serialize once before touching a pipe or socket. Formatting a Value
/// directly into an unbuffered writer sends each piece separately.
pub(crate) fn write_json_line(writer: &mut impl Write, body: &Value) -> io::Result<()> {
    let mut bytes = serde_json::to_vec(body)?;
    bytes.push(b'\n');
    writer.write_all(&bytes)
}

// Only authenticated host replies can carry frames.
pub fn read_reply(reader: &mut BufReader<TcpStream>) -> io::Result<String> {
    read_bounded_line(reader, MAX_NATIVE_MESSAGE as u64 + 1)
}

fn read_bounded_line(reader: &mut impl BufRead, limit: u64) -> io::Result<String> {
    let mut line = String::new();
    if reader.take(limit).read_line(&mut line)? == 0 {
        return Err(io::ErrorKind::UnexpectedEof.into());
    }
    if !line.ends_with('\n') {
        return Err(io::ErrorKind::InvalidData.into());
    }
    line.pop();
    Ok(line)
}

/// Challenge, client proof, then a host proof, all before the client is registered.
fn handshake(stream: &TcpStream, key: &str) -> io::Result<()> {
    stream.set_read_timeout(Some(Duration::from_secs(5)))?;
    stream.set_write_timeout(Some(Duration::from_secs(2)))?;
    let mut reader = BufReader::new(stream.try_clone()?);
    let mut writer = stream.try_clone()?;
    let challenge = state::random_hex(32);
    writer.write_all(format!("{challenge}\n").as_bytes())?;
    if !state::same(
        &read_line(&mut reader)?,
        &state::hmac_hex(key, &[&challenge]),
    ) {
        return Err(io::ErrorKind::PermissionDenied.into());
    }
    writeln!(writer, "ready")?;
    let prove: Value = serde_json::from_str(&read_line(&mut reader)?)?;
    let nonce = prove["nonce"].as_str().filter(|n| state::is_hex(n, 32));
    let nonce = nonce.ok_or(io::ErrorKind::InvalidData)?;
    write_json_line(
        &mut writer,
        &json!({"proof": state::hmac_hex(key, &["host:", nonce])}),
    )?;
    stream.set_read_timeout(None)
}

fn serve(listener: TcpListener, key: String, open: Arc<AtomicBool>, tx: mpsc::Sender<Event>) {
    let _ = listener.set_nonblocking(false);
    while open.load(Ordering::Relaxed) {
        let stream = match listener.accept() {
            Ok((stream, _)) => stream,
            Err(_) => break,
        };
        if !open.load(Ordering::Relaxed) {
            break;
        }
        let (key, tx) = (key.clone(), tx.clone());
        thread::spawn(move || {
            if stream.set_nonblocking(false).is_err() || handshake(&stream, &key).is_err() {
                return;
            }
            let id = state::random_hex(8);
            let Ok(write) = stream.try_clone() else {
                return;
            };
            if tx.send(Event::Joined(id.clone(), write)).is_err() {
                return;
            }
            let mut reader = BufReader::new(stream);
            while let Ok(line) = read_command(&mut reader) {
                let Ok(v) = serde_json::from_str(&line) else {
                    break;
                };
                if tx.send(Event::Line(id.clone(), v)).is_err() {
                    break;
                }
            }
            let _ = tx.send(Event::Left(id));
        });
    }
}

struct Host {
    mode_dir: std::path::PathBuf,
    subjects: HashMap<String, Value>,
    reviews: crate::host_reviews::Queue,
    root: Root,
    tx: mpsc::Sender<Event>,
    peers: HashMap<String, TcpStream>,
    /// SHA-256 of this profile's secret, from its hello.
    profile: Option<String>,
    extension_version: Option<String>,
    paired: &'static str,
    control: Control,
    published: Option<(String, Arc<AtomicBool>, u16)>,
    sent: Value,
    colors_sent: Option<Value>,
    colors_checked: Option<Instant>,
}

fn control_status(local: &Control) -> &'static str {
    if local.stopped && local.changed_ms != u64::MAX {
        "stopped"
    } else if local.stopped {
        "offline"
    } else {
        "running"
    }
}

impl Host {
    fn serving(&self) -> bool {
        self.paired == "this" && self.published.is_some()
    }

    fn send_peer(&mut self, id: &str, body: &Value) {
        let ok = match self.peers.get_mut(id) {
            Some(stream) => write_json_line(stream, body).is_ok(),
            None => return,
        };
        if !ok {
            self.drop_peer(id);
        }
    }

    fn drop_peer(&mut self, id: &str) {
        self.subjects.remove(id);
        self.reviews.clear(id);
        if let Some(stream) = self.peers.remove(id) {
            let _ = stream.shutdown(Shutdown::Both);
            let _ = write_native(&json!({"peer": id, "op": "disconnect"}));
        }
    }

    fn broadcast(&mut self, body: &Value) {
        for id in self.peers.keys().cloned().collect::<Vec<_>>() {
            self.send_peer(&id, body);
        }
    }

    fn publish(&mut self) -> io::Result<()> {
        let listener = TcpListener::bind(("127.0.0.1", 0))?;
        let key = state::random_hex(32);
        let port = listener.local_addr()?.port();
        let body = json!({"port": port, "key": key, "pid": std::process::id()}).to_string();
        state::write_atomic(&self.root.state("bridge.json"), body.as_bytes())?;
        let open = Arc::new(AtomicBool::new(true));
        let (flag, tx) = (open.clone(), self.tx.clone());
        thread::spawn(move || serve(listener, key, flag, tx));
        self.published = Some((body, open, port));
        Ok(())
    }

    /// Remove the rendezvous file only if it is still ours.
    fn unpublish(&mut self) {
        if let Some((body, open, port)) = self.published.take() {
            open.store(false, Ordering::Relaxed);
            let _ = TcpStream::connect(("127.0.0.1", port));
            let path = self.root.state("bridge.json");
            if fs::read(&path).ok().as_deref() == Some(body.as_bytes()) {
                let _ = fs::remove_file(path);
            }
        }
        for id in self.peers.keys().cloned().collect::<Vec<_>>() {
            self.drop_peer(&id);
        }
    }

    /// Re-read shared state, publish or withdraw, and tell everyone what changed.
    fn refresh(&mut self) -> io::Result<()> {
        let mut control = self.root.control();
        let state = control_status(&control);
        control.stopped = state != "running";
        if control != self.control || self.sent["status"]["control"] != state {
            self.broadcast(&json!({"control": state}));
        }
        let paired = match (&self.profile, self.root.paired()) {
            (None, _) => "unknown",
            (Some(mine), Ok(Some(p))) if state::same(mine, &p) => "this",
            (Some(_), Ok(Some(_))) => "other",
            (Some(_), Ok(None)) => "none",
            (Some(_), Err(_)) => "unreadable",
        };
        if paired == "this" && self.published.is_none() {
            self.publish()?;
        } else if paired != "this" && self.published.is_some() {
            self.unpublish();
        }
        self.paired = paired;
        self.control = control;
        let doc = crate::policy::load(&self.mode_dir);
        for peer in self.subjects.keys().cloned().collect::<Vec<_>>() {
            let subject = &self.subjects[&peer];
            let key = subject["modeKey"].as_str().unwrap_or_default();
            let integration = subject["modeIntegration"].as_str().unwrap_or_default();
            if control.stopped || crate::policy::suspended(&self.root, key) {
                self.reviews.clear(&peer);
                if !control.stopped {
                    self.drop_peer(&peer);
                }
                continue;
            }
            let next = crate::policy::resolve(&doc, key, integration);
            if next["mode"] != subject["mode"] || next["modeSource"] != subject["modeSource"] {
                self.reviews.clear(&peer);
                write_native(&json!({"peer": peer, "policy": next}))?;
                if subject["call"].is_string() {
                    self.drop_peer(&peer);
                } else {
                    self.subjects.insert(peer, next);
                }
            }
        }
        let (replies, beats) = self.reviews.poll();
        for reply in replies {
            write_native(&reply)?;
        }
        for (peer, msg) in beats {
            self.send_peer(&peer, &msg);
        }
        let status = json!({"status": {
            "defaultMode": if paired == "this" { doc["default"].clone() } else { Value::Null },
            "paired": paired,
            "control": state,
            "version": env!("CARGO_PKG_VERSION"),
            "extensionVersion": self.extension_version,
        }});
        if status != self.sent {
            write_native(&status)?;
            self.sent = status;
        }
        Ok(())
    }

    fn sync_colors(&mut self, force: bool) -> io::Result<()> {
        if !colors_visible(self.profile.is_some(), self.paired) {
            self.colors_checked = None;
            if self.colors_sent.take().is_some() {
                write_native(&json!({"colors": {}}))?;
            }
            return Ok(());
        }
        let now = Instant::now();
        if !colors_due(self.colors_sent.is_some(), self.colors_checked, now, force) {
            return Ok(());
        }
        let snapshot = crate::colors::snapshot(&self.root);
        let changed = self.colors_sent.as_ref() != Some(&snapshot);
        if changed {
            write_native(&json!({"colors": snapshot.clone()}))?;
        }
        self.colors_sent = Some(snapshot);
        self.colors_checked = Some(now);
        Ok(())
    }

    fn color_request(&self, msg: &Value) -> Result<(String, bool), &'static str> {
        if self.paired != "this" {
            return Err("not_paired");
        }
        let agent = msg["agent"]
            .as_str()
            .and_then(crate::colors::clean_label)
            .ok_or("bad_agent")?;
        match msg["action"].as_str().unwrap_or("") {
            "resolve" => {
                let avoid: Vec<String> = msg["avoid"]
                    .as_array()
                    .map(|list| {
                        list.iter()
                            .filter_map(Value::as_str)
                            .filter(|c| crate::colors::usable(c))
                            .map(str::to_owned)
                            .collect()
                    })
                    .unwrap_or_default();
                let color = crate::colors::resolve(&self.root, &agent, &avoid);
                let custom = crate::colors::custom(&self.root, &agent);
                Ok((color, custom))
            }
            "set" => {
                let color = msg["color"].as_str().ok_or("bad_color")?;
                crate::colors::set_color(&self.root, &agent, color).map(|c| (c, true))
            }
            "reset" => crate::colors::reset_color(&self.root, &agent).map(|c| (c, false)),
            _ => Err("bad_action"),
        }
    }

    fn on_browser(&mut self, msg: Value) -> io::Result<()> {
        let secret = msg["secret"].as_str().filter(|s| state::is_hex(s, 64));
        match msg["op"].as_str() {
            Some("hello") => {
                let Some(secret) = secret else { return Ok(()) };
                let profile = state::sha256_hex(secret.as_bytes());
                if matches!(self.root.paired(), Ok(None)) {
                    match self.root.pair(&profile, false) {
                        Ok(()) => self.root.audit("host", "owner", "pair", "first_profile")?,
                        Err(e) if e.kind() == io::ErrorKind::AlreadyExists => {}
                        Err(e) => return Err(e),
                    }
                }
                self.profile = Some(profile);
                self.extension_version = msg["version"].as_str().and_then(crate::state::label);
            }
            Some("pair") => {
                let mine = secret.map(|s| state::sha256_hex(s.as_bytes()));
                if mine.is_none() || mine != self.profile {
                    return Ok(());
                }
                self.root.audit("host", "owner", "pair", "replaced")?;
                self.root.pair(mine.as_deref().unwrap(), true)?;
            }
            Some("ownerMode") if self.serving() => {
                let subject = msg["peer"].as_str().and_then(|p| self.subjects.get(p));
                if crate::policy::set(
                    &self.mode_dir,
                    msg["scope"].as_str().unwrap_or_default(),
                    subject,
                    &msg["mode"],
                )
                .is_ok()
                {
                    let _ = self.root.audit("host", "owner", "mode", "changed");
                }
            }
            Some("review" | "reviewProgress" | "withdrawReview") if self.serving() => {
                if let Some(peer) = msg["peer"].as_str() {
                    if let Some(subject) = self.subjects.get(peer) {
                        self.reviews.update(&msg, peer, subject, &subject["call"]);
                    }
                }
            }
            Some("stop") => {
                let via = msg["via"]
                    .as_str()
                    .filter(|v| matches!(*v, "popup" | "page" | "esc"))
                    .unwrap_or("owner");
                self.root.set_control(true, via)?;
                let _ = self.root.audit("host", "owner", "stop", via);
            }
            Some("resume") if self.paired == "this" => {
                self.root.audit("host", "owner", "resume", "popup")?;
                self.root.set_control(false, "popup")?;
            }
            Some("color") => {
                let (reply, changed) = match self.color_request(&msg) {
                    Ok((color, custom)) => (
                        json!({"id": msg["id"].clone(), "ok": true, "color": color, "custom": custom}),
                        true,
                    ),
                    Err(code) => (
                        json!({"id": msg["id"].clone(), "ok": false, "code": code}),
                        false,
                    ),
                };
                write_native(&json!({"colorReply": reply}))?;
                self.refresh()?;
                if changed {
                    self.sync_colors(true)?;
                }
                return Ok(());
            }
            _ => {
                if let (Some(peer), Some(data)) = (msg["peer"].as_str(), msg.get("data")) {
                    if let Some(s) = self.subjects.get_mut(peer) {
                        if s["call"] != data["id"] {
                            return Ok(());
                        }
                        if data.get("progress").is_none() {
                            s["call"] = Value::Null;
                        }
                    }
                    self.send_peer(peer, data);
                }
                return Ok(());
            }
        }
        self.refresh()
    }

    fn on_peer(&mut self, id: &str, msg: Value) -> io::Result<()> {
        if !self.peers.contains_key(id) {
            return Ok(());
        }
        let method = msg["method"].as_str().unwrap_or("");
        let call = msg["id"].as_str().filter(|c| state::is_hex(c, 32));
        let (Some("command"), Some(call)) = (msg["op"].as_str(), call) else {
            self.drop_peer(id);
            return Ok(());
        };
        if !METHODS.contains(&method) {
            let _ = self
                .root
                .audit("host", "unknown", "unknown_method", "refused");
            self.drop_peer(id);
            return Ok(());
        }
        let state = control_status(&self.root.control());
        if method == "status" {
            let result = json!({
                "hostVersion": env!("CARGO_PKG_VERSION"),
                "extensionVersion": self.extension_version,
                "paired": self.paired,
                "control": state,
            });
            self.send_peer(id, &json!({"id": call, "result": result}));
            return Ok(());
        }
        let client = msg["client"]
            .as_str()
            .and_then(state::label)
            .unwrap_or_else(|| state::DEFAULT_LABEL.into());
        let refuse = |code: &str| json!({"id": call, "error": {"code": code}});
        if state != "running" {
            let code = if state == "stopped" {
                "stopped"
            } else {
                "control_offline"
            };
            let _ = self.root.audit("host", &client, method, code);
            self.send_peer(id, &refuse(code));
        } else if !self.serving() {
            self.send_peer(id, &refuse("not_paired"));
        } else if self
            .root
            .audit("host", &client, method, "forwarded")
            .is_err()
        {
            self.send_peer(id, &refuse("audit_unavailable"));
        } else {
            let read = matches!(method, "pages" | "snapshot" | "wait" | "screenshot")
                && msg["params"]["allowDebugger"] != true;
            if msg["adapterVersion"] != env!("CARGO_PKG_VERSION")
                || self.extension_version.as_deref() != Some(env!("CARGO_PKG_VERSION"))
            {
                self.send_peer(id, &refuse("stale_adapter"));
                return Ok(());
            }
            let key = msg["modeKey"].as_str().unwrap_or_default();
            let integration = msg["modeIntegration"].as_str().unwrap_or_default();
            if key.is_empty()
                || integration.is_empty()
                || key.len() != 36
                || !state::is_hex(&key.replace('-', ""), 32)
                || crate::policy::suspended(&self.root, key)
                || self.subjects.get(id).is_some_and(|p| {
                    p["modeKey"] != key
                        || p["modeIntegration"] != integration
                        || p["call"].is_string()
                })
            {
                self.send_peer(id, &refuse("identity_changed"));
                return Ok(());
            }
            let mut subject =
                crate::policy::resolve(&crate::policy::load(&self.mode_dir), key, integration);
            if !read && !crate::desktop::visible(&self.root) {
                self.send_peer(id, &refuse("controller_unavailable"));
                return Ok(());
            }
            if subject["mode"] == "passenger" && !read {
                self.send_peer(id, &refuse("passenger_read_only"));
                return Ok(());
            }
            let color = crate::desktop::overlay(&self.root)["hexColors"][key].clone();
            subject["client"] = json!(client);
            subject["call"] = json!(call);
            subject["read"] = json!(read);
            let data = json!({
                "op": "command", "id": call, "method": method,
                "mode": subject["mode"], "modeSource": subject["modeSource"], "modeKey": key,
                "modeRevision": subject["modeRevision"], "modeIntegration": integration, "colorHex": color,
                "taskTitle": msg["taskTitle"].as_str().and_then(state::task_title),
                "params": msg["params"], "client": client,
                "reset_observations": msg["reset_observations"] == true
            });
            if subject["mode"] != "passenger" && needs_display(method, &msg["params"]) {
                request_display();
            }
            self.subjects.insert(id.to_owned(), subject);
            write_native(&json!({"peer": id, "data": data}))?;
        }
        Ok(())
    }
}

fn needs_display(method: &str, params: &Value) -> bool {
    method == "screenshot" || (method == "open" && params["visualWindow"] == true)
}

fn request_display() {
    #[cfg(windows)]
    {
        #[link(name = "kernel32")]
        extern "system" {
            fn SetThreadExecutionState(flags: u32) -> u32;
        }
        const ES_DISPLAY_REQUIRED: u32 = 2;
        unsafe {
            SetThreadExecutionState(ES_DISPLAY_REQUIRED);
        }
    }
}

pub fn run(origin: &str) -> io::Result<()> {
    let root = Root::of_exe()?;
    let _guard = crate::state::installation_guard(&root.0, false)?;
    let config = root.config()?;
    let id = config["extension_id"].as_str().unwrap_or_default();
    if id.is_empty() || origin != format!("chrome-extension://{id}/") {
        return Ok(());
    }
    let (tx, rx) = mpsc::channel();
    let input = tx.clone();
    thread::spawn(move || {
        let mut stdin = io::stdin().lock();
        loop {
            let msg = read_native(&mut stdin);
            let end = !matches!(msg, Ok(Some(_)));
            if input.send(Event::Browser(msg)).is_err() || end {
                break;
            }
        }
    });
    let mode_dir = crate::policy::directory(&root);
    let mut host = Host {
        reviews: crate::host_reviews::Queue::new(&mode_dir),
        mode_dir,
        subjects: HashMap::new(),
        root,
        tx,
        peers: HashMap::new(),
        profile: None,
        extension_version: None,
        paired: "unknown",
        control: Control {
            stopped: false,
            changed_ms: 0,
        },
        published: None,
        sent: Value::Null,
        colors_sent: None,
        colors_checked: None,
    };
    let result = (|| -> io::Result<()> {
        loop {
            match rx.recv_timeout(Duration::from_millis(250)) {
                Ok(Event::Browser(Ok(Some(msg)))) => host.on_browser(msg)?,
                Ok(Event::Browser(_)) | Err(mpsc::RecvTimeoutError::Disconnected) => return Ok(()),
                Ok(Event::Joined(id, mut stream)) => {
                    if !host.serving() {
                        let _ = stream.shutdown(Shutdown::Both);
                    } else if host.peers.len() >= MAX_PEERS {
                        let _ = writeln!(stream, "full");
                        let _ = stream.shutdown(Shutdown::Both);
                    } else if writeln!(stream, "accepted").is_ok() {
                        host.peers.insert(id, stream);
                    }
                }
                Ok(Event::Line(id, msg)) => {
                    host.refresh()?;
                    host.on_peer(&id, msg)?;
                    continue;
                }
                Ok(Event::Left(id)) => host.drop_peer(&id),
                Err(mpsc::RecvTimeoutError::Timeout) => {}
            }
            if host.profile.is_some() {
                host.refresh()?;
                host.sync_colors(false)?;
            }
        }
    })();
    host.unpublish();
    result
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn snapshot_is_sent_as_a_single_frame() {
        #[derive(Default)]
        struct Socket {
            writes: usize,
            bytes: Vec<u8>,
        }
        impl Write for Socket {
            fn write(&mut self, data: &[u8]) -> io::Result<usize> {
                self.writes += 1;
                self.bytes.extend_from_slice(data);
                Ok(data.len())
            }
            fn flush(&mut self) -> io::Result<()> {
                Ok(())
            }
        }
        let controls: Vec<_> = (0..300)
            .map(|i| json!({"uid":i,"role":"button","name":"A\nB"}))
            .collect();
        let body = json!({"result":{"controls":controls}});
        let mut socket = Socket::default();
        write_json_line(&mut socket, &body).unwrap();
        assert_eq!(socket.bytes, format!("{body}\n").as_bytes());
        assert_eq!(socket.writes, 1);
    }

    #[test]
    fn authenticated_commands_accept_the_full_client_limit() {
        let frame = format!("{}\n", "x".repeat(900_000));
        assert_eq!(read_command(&mut frame.as_bytes()).unwrap().len(), 900_000);
        let too_large = format!("x{frame}");
        assert_eq!(
            read_command(&mut too_large.as_bytes()).unwrap_err().kind(),
            io::ErrorKind::InvalidData
        );
        assert!(read_bounded_line(&mut frame.as_bytes(), MAX_HANDSHAKE).is_err());
    }

    #[test]
    fn disconnect_is_distinct_from_a_malformed_handshake() {
        for (input, expected) in [
            ("", io::ErrorKind::UnexpectedEof),
            ("partial", io::ErrorKind::InvalidData),
        ] {
            assert_eq!(
                read_bounded_line(&mut input.as_bytes(), MAX_HANDSHAKE)
                    .unwrap_err()
                    .kind(),
                expected
            );
        }
    }

    #[test]
    fn unavailable_control_never_implies_owner_intent() {
        let mut local = Control {
            stopped: false,
            changed_ms: 0,
        };
        assert_eq!(control_status(&local), "running");
        local.stopped = true;
        local.changed_ms = u64::MAX;
        assert_eq!(control_status(&local), "offline");
        local.changed_ms = 1;
        assert_eq!(control_status(&local), "stopped");
    }

    #[test]
    fn only_visual_browser_operations_request_display() {
        let visual = json!({"visualWindow":true});
        for method in ["pages", "snapshot", "wait", "click", "finish"] {
            assert!(!needs_display(method, &visual));
        }
        assert!(!needs_display("open", &json!({})));
        assert!(needs_display("open", &visual));
        assert!(needs_display("screenshot", &Value::Null));
    }

    #[test]
    fn only_the_paired_profile_with_a_hello_may_receive_color_records() {
        assert!(!colors_visible(true, "other"));
        assert!(!colors_visible(true, "unknown"));
        assert!(!colors_visible(false, "this"));
        assert!(colors_visible(true, "this"));
    }

    #[test]
    fn external_color_scans_are_throttled_but_direct_owner_changes_are_immediate() {
        let start = Instant::now();
        assert!(colors_due(false, None, start, false));
        assert!(colors_due(true, None, start, false));
        assert!(!colors_due(true, Some(start), start, false));
        assert!(!colors_due(
            true,
            Some(start),
            start + Duration::from_millis(749),
            false
        ));
        assert!(colors_due(
            true,
            Some(start),
            start + Duration::from_millis(750),
            false
        ));
        assert!(colors_due(
            true,
            Some(start),
            start + Duration::from_millis(1),
            true
        ));
    }
}
