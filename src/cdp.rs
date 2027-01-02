//! Direct Raw Chrome DevTools Protocol (CDP) browser transport.
//! Zero external WebSocket dependencies: loopback-only RFC 6455 over std::net::TcpStream.
//! Shares one WebSocket across all conversations in a `keebzy mcp` process, attaches lazily
//! per tab via `Target.attachToTarget(..., flatten: true)`, runs DOM helpers in isolated
//! worlds, supports isolated `BrowserContext`s (`isolated: true`), and enforces Keebzy's
//! core safeguards (Stop/Esc via `Runtime.addBinding`, blocked sites, password masking,
//! per-tab ownership, and no-replay readback).

use crate::state::Root;
use serde_json::{json, Value};
use std::{
    collections::{HashMap, HashSet},
    fs,
    io::{self, Read, Write},
    net::TcpStream,
    path::PathBuf,
    sync::{
        atomic::{AtomicBool, AtomicU64, Ordering},
        mpsc, Arc, Mutex,
    },
    thread,
    time::{Duration, Instant},
};

const MAX_FRAME_BYTES: usize = 32 * 1024 * 1024;

const ESC_STOP_SCRIPT: &str = r#"(() => {
  if (globalThis.__kcdpEscBound) return;
  globalThis.__kcdpEscBound = true;
  window.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && e.isTrusted && typeof globalThis.__keebzyStop === 'function') {
      globalThis.__keebzyStop('esc');
    }
  }, true);
})();"#;

const DOM_HELPER: &str = r#"((action) => {
  const S = globalThis.__kcdp || (globalThis.__kcdp = {
    doc: Math.random().toString(36).slice(2, 8).replace(/[^a-z0-9]/g, 'k') || 'k1',
    n: 0, ids: new Map(), uids: new WeakMap(),
  });
  const visible = (el) => {
    if (!el || !el.isConnected) return false;
    const style = getComputedStyle(el);
    if (style.display === 'none' || style.visibility === 'hidden' || style.opacity === '0') return false;
    const r = el.getBoundingClientRect();
    return r.width > 0 && r.height > 0;
  };
  const labelOf = (el) => {
    const aria = el.getAttribute('aria-label');
    if (aria) return aria.trim();
    if (el.id) {
      const lab = el.getRootNode().querySelector?.('label[for="' + CSS.escape(el.id) + '"]');
      if (lab) return lab.textContent.trim();
    }
    const wrap = el.closest?.('label');
    if (wrap) {
      const clone = wrap.cloneNode(true);
      clone.querySelectorAll('input,select,textarea,button').forEach(n => n.remove());
      const t = clone.textContent.trim();
      if (t) return t;
    }
    return (el.innerText || el.textContent || el.getAttribute('placeholder') || el.getAttribute('name') || '')
      .trim().replace(/\s+/g, ' ').slice(0, 120);
  };
  const isSensitive = (el) => {
    const type = (el.getAttribute('type') || '').toLowerCase();
    const ac = (el.getAttribute('autocomplete') || '').toLowerCase();
    return type === 'password' || /cc-number|cc-csc|current-password|new-password/.test(ac);
  };
  const uidFor = (el) => {
    let id = S.uids.get(el);
    if (!id) { id = S.doc + '-' + (++S.n); S.uids.set(el, id); S.ids.set(id, el); }
    return id;
  };
  const walk = (root, out) => {
    const nodes = root.querySelectorAll('a[href],button,input,select,textarea,[role="button"],[role="link"],[role="textbox"]');
    for (const el of nodes) {
      if (isSensitive(el) || !visible(el)) continue;
      const tag = el.tagName.toLowerCase();
      const role = el.getAttribute('role') || (
        tag === 'a' ? 'link' :
        tag === 'button' ? 'button' :
        tag === 'select' ? 'combobox' :
        tag === 'textarea' ? 'textbox' :
        tag === 'input' ? (
          el.type === 'checkbox' ? 'checkbox' :
          (el.type === 'submit' || el.type === 'button') ? 'button' : 'textbox'
        ) : tag
      );
      const item = { uid: uidFor(el), role, name: labelOf(el) };
      if (el.disabled) item.disabled = true;
      if (tag === 'input' || tag === 'textarea' || tag === 'select') {
        item.value = el.type === 'checkbox' ? String(el.checked) : String(el.value ?? '');
      }
      out.push(item);
    }
    for (const el of root.querySelectorAll('*')) {
      if (el.shadowRoot) walk(el.shadowRoot, out);
    }
  };
  const snapshot = (opts = {}) => {
    const all = [];
    walk(document, all);
    if (opts.controlQuery) {
      const q = String(opts.controlQuery).toLowerCase();
      const role = opts.controlRole ? String(opts.controlRole).toLowerCase() : null;
      const matched = all.filter(c => {
        if (role && c.role.toLowerCase() !== role) return false;
        const n = c.name.toLowerCase();
        return opts.controlExact ? n === q : n.includes(q);
      });
      const match = matched.length === 1 ? 'unique' : matched.length === 0 ? 'missing' : 'ambiguous';
      return { url: location.href, title: document.title, match, controls: matched.slice(0, 20) };
    }
    const offset = opts.offset || 0;
    const limit = opts.limit || 300;
    const textOffset = opts.textOffset || 0;
    const textLimit = opts.textLimit || 6000;
    const fullText = (document.body?.innerText || '').trim();
    return {
      url: location.href,
      title: document.title,
      text: fullText.slice(textOffset, textOffset + textLimit),
      controls: all.slice(offset, offset + limit),
      totalControls: all.length,
    };
  };
  const waitQuiet = (quietMs, maxMs, afterText) => new Promise((resolve) => {
    const start = performance.now();
    if (afterText && (document.body?.innerText || '').includes(afterText)) return resolve({ ms: 0 });
    let timer = null, done = false;
    const finish = () => {
      if (done) return;
      done = true;
      clearTimeout(timer);
      clearTimeout(cap);
      obs.disconnect();
      resolve({ ms: Math.round(performance.now() - start) });
    };
    const isDecorative = (node) => {
      let cur = node?.nodeType === 1 ? node : node?.parentElement;
      while (cur) {
        if (cur.getAttribute?.('aria-hidden') === 'true') return true;
        cur = cur.parentElement;
      }
      return false;
    };
    const arm = () => { clearTimeout(timer); timer = setTimeout(finish, quietMs); };
    const obs = new MutationObserver((records) => {
      if (afterText) {
        if ((document.body?.innerText || '').includes(afterText)) finish();
        return;
      }
      if (records.some(r => !isDecorative(r.target))) arm();
    });
    obs.observe(document.documentElement || document, { childList: true, subtree: true, characterData: true, attributes: true });
    const cap = setTimeout(finish, maxMs);
    if (!afterText) arm();
  });
  const setVal = (el, val, append = false) => {
    if (!el || !el.isConnected) return { ok: false, error: 'stale_uid' };
    if (isSensitive(el)) return { ok: false, error: 'owner_input_required' };
    if (el.disabled || el.readOnly) return { ok: false, error: 'read_only' };
    const tag = el.tagName.toLowerCase();
    if (tag === 'select') {
      if (append) return { ok: false, error: 'unsupported_append' };
      const opts = [...el.options].filter(o => o.label === val || o.value === val);
      if (opts.length !== 1 || opts[0].disabled) return { ok: false, error: 'no_option' };
      el.selectedIndex = opts[0].index;
      el.dispatchEvent(new Event('input', { bubbles: true }));
      el.dispatchEvent(new Event('change', { bubbles: true }));
      return { ok: true, value: opts[0].label };
    }
    if (tag === 'input' && ['checkbox', 'radio', 'file', 'submit', 'button', 'reset', 'image', 'hidden'].includes(el.type)) {
      return { ok: false, error: 'not_editable' };
    }
    const next = append ? String(el.value ?? '') + String(val) : String(val);
    if (el.isContentEditable) {
      el.textContent = next;
    } else {
      const proto = tag === 'textarea' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
      const setter = Object.getOwnPropertyDescriptor(proto, 'value')?.set;
      if (setter) setter.call(el, next);
      else el.value = next;
    }
    el.dispatchEvent(new Event('input', { bubbles: true }));
    el.dispatchEvent(new Event('change', { bubbles: true }));
    const actual = el.isContentEditable ? el.textContent : el.value;
    if (actual !== next) return { ok: false, error: 'value_mismatch' };
    return { ok: true, value: actual };
  };

  if (action.kind === 'snapshot') return snapshot(action);
  if (action.kind === 'settle') return waitQuiet(action.quiet ?? 200, action.max ?? 2500, action.afterText);
  if (action.kind === 'click') {
    const el = S.ids.get(action.uid);
    if (!el || !el.isConnected) return { ok: false, error: 'stale_uid' };
    if (isSensitive(el)) return { ok: false, error: 'owner_input_required' };
    if (!visible(el)) return { ok: false, error: 'not_visible' };
    if (el.disabled || el.getAttribute('aria-disabled') === 'true') return { ok: false, error: 'disabled' };
    el.scrollIntoView({ block: 'center', inline: 'center' });
    el.click();
    return { ok: true };
  }
  if (action.kind === 'fill') {
    return setVal(S.ids.get(action.uid), action.value, action.append === true);
  }
  if (action.kind === 'fill_form') {
    const filled = [];
    for (const [i, f] of (action.fields || []).entries()) {
      const r = setVal(S.ids.get(f.uid), f.value, false);
      if (!r.ok) return { ok: false, error: r.error, failedIndex: i, failedUid: f.uid, filled };
      filled.push({ uid: f.uid, value: r.value });
    }
    let submitted = false;
    if (action.submit != null) {
      const btn = S.ids.get(action.submit);
      if (!btn || !btn.isConnected || btn.disabled || isSensitive(btn)) {
        return { ok: false, error: 'stale_submit', filled };
      }
      btn.scrollIntoView({ block: 'center', inline: 'center' });
      btn.click();
      submitted = true;
    }
    return { ok: true, filled, submitted };
  }
  if (action.kind === 'hover') {
    const el = S.ids.get(action.uid);
    if (!el || !el.isConnected || !visible(el)) return { ok: false, error: 'stale_uid' };
    el.scrollIntoView({ block: 'center', inline: 'center' });
    const r = el.getBoundingClientRect();
    const x = r.left + r.width / 2, y = r.top + r.height / 2;
    for (const type of ['pointerover', 'pointerenter', 'mouseover', 'mouseenter', 'mousemove']) {
      el.dispatchEvent(new MouseEvent(type, { bubbles: type !== 'pointerenter' && type !== 'mouseenter', cancelable: true, clientX: x, clientY: y }));
    }
    return { ok: true };
  }
  if (action.kind === 'scroll') {
    const amount = Math.max(1, Math.min(4000, Number(action.amount) || 600));
    const dx = action.direction === 'left' ? -amount : action.direction === 'right' ? amount : 0;
    const dy = action.direction === 'up' ? -amount : action.direction === 'down' ? amount : 0;
    if (action.uid) {
      const el = S.ids.get(action.uid);
      if (!el || !el.isConnected) return { ok: false, error: 'stale_uid' };
      el.scrollIntoView({ block: 'center', inline: 'center' });
    } else {
      window.scrollBy(dx, dy);
    }
    return { ok: true };
  }
  if (action.kind === 'wait') {
    const deadline = performance.now() + Math.min(20000, Number(action.timeout) || 5000);
    return new Promise((resolve) => {
      const check = () => {
        if (action.text && (document.body?.innerText || '').includes(action.text)) return resolve({ ok: true });
        if (action.control) {
          const all = []; walk(document, all);
          const role = action.role ? String(action.role).toLowerCase() : null;
          const hit = all.find(c => !c.disabled && c.name === action.control && (!role || c.role.toLowerCase() === role));
          if (hit) return resolve({ ok: true });
        }
        if (performance.now() >= deadline) return resolve({ ok: false, error: 'wait_timeout' });
        setTimeout(check, 60);
      };
      check();
    });
  }
  return { ok: false, error: 'unknown_action' };
})"#;

pub fn validate_loopback_ws(url: &str) -> Result<(String, u16, String), String> {
    let rest = url
        .strip_prefix("ws://")
        .ok_or_else(|| "CDP URL must start with ws:// on localhost.".to_owned())?;
    let (authority, path) = match rest.find('/') {
        Some(idx) => (&rest[..idx], &rest[idx..]),
        None => (rest, "/"),
    };
    let (host, port_str) = if let Some(inner) = authority.strip_prefix('[') {
        let end = inner
            .find("]:")
            .ok_or_else(|| "Invalid IPv6 CDP host:port.".to_owned())?;
        (&inner[..end], &inner[end + 2..])
    } else {
        authority
            .rsplit_once(':')
            .ok_or_else(|| "CDP URL requires host:port.".to_owned())?
    };
    if !matches!(host, "127.0.0.1" | "localhost" | "::1") {
        return Err("CDP URL must point to loopback (127.0.0.1, localhost, or [::1]).".into());
    }
    let port: u16 = port_str
        .parse()
        .map_err(|_| "Invalid CDP port number.".to_owned())?;
    if port == 0 {
        return Err("CDP port must be non-zero.".into());
    }
    Ok((
        if host == "::1" {
            "[::1]".into()
        } else {
            host.into()
        },
        port,
        path.into(),
    ))
}

fn default_active_port_paths() -> Vec<PathBuf> {
    #[cfg(windows)]
    {
        std::env::var_os("LOCALAPPDATA")
            .map(|base| {
                vec![PathBuf::from(base)
                    .join("Google")
                    .join("Chrome")
                    .join("User Data")
                    .join("DevToolsActivePort")]
            })
            .unwrap_or_default()
    }
    #[cfg(target_os = "macos")]
    {
        std::env::var_os("HOME")
            .map(|home| {
                vec![PathBuf::from(home)
                    .join("Library/Application Support/Google/Chrome/DevToolsActivePort")]
            })
            .unwrap_or_default()
    }
    #[cfg(all(unix, not(target_os = "macos")))]
    {
        std::env::var_os("HOME")
            .map(|home| {
                let h = PathBuf::from(home);
                vec![
                    h.join(".config/google-chrome/DevToolsActivePort"),
                    h.join(".config/chromium/DevToolsActivePort"),
                ]
            })
            .unwrap_or_default()
    }
}

pub fn discover_url(root: &Root) -> Result<String, String> {
    if let Ok(env_url) = std::env::var("KEEBZY_CDP_URL") {
        let trimmed = env_url.trim();
        if !trimmed.is_empty() {
            validate_loopback_ws(trimmed)?;
            return Ok(trimmed.to_owned());
        }
    }
    if let Ok(cfg) = root.config() {
        if let Some(url) = cfg["cdp_url"]
            .as_str()
            .map(str::trim)
            .filter(|s| !s.is_empty())
        {
            validate_loopback_ws(url)?;
            return Ok(url.to_owned());
        }
    }
    for path in default_active_port_paths() {
        if let Ok(raw) = fs::read_to_string(&path) {
            let mut lines = raw.lines().map(str::trim).filter(|l| !l.is_empty());
            if let (Some(port_s), Some(ws_path)) = (lines.next(), lines.next()) {
                if let Ok(port) = port_s.parse::<u16>() {
                    if ws_path.starts_with('/') {
                        let url = format!("ws://127.0.0.1:{port}{ws_path}");
                        validate_loopback_ws(&url)?;
                        return Ok(url);
                    }
                }
            }
        }
    }
    Err("No active Chrome DevToolsActivePort found. Enable chrome://inspect/#remote-debugging in Chrome or configure cdp-url.".into())
}

fn base64_encode(input: &[u8]) -> String {
    const TABLE: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut out = String::with_capacity(input.len().div_ceil(3) * 4);
    for chunk in input.chunks(3) {
        let b0 = chunk[0] as u32;
        let b1 = chunk.get(1).copied().unwrap_or(0) as u32;
        let b2 = chunk.get(2).copied().unwrap_or(0) as u32;
        let n = (b0 << 16) | (b1 << 8) | b2;
        out.push(TABLE[((n >> 18) & 63) as usize] as char);
        out.push(TABLE[((n >> 12) & 63) as usize] as char);
        out.push(if chunk.len() > 1 {
            TABLE[((n >> 6) & 63) as usize] as char
        } else {
            '='
        });
        out.push(if chunk.len() > 2 {
            TABLE[(n & 63) as usize] as char
        } else {
            '='
        });
    }
    out
}

fn write_ws_frame(stream: &mut TcpStream, opcode: u8, payload: &[u8]) -> io::Result<()> {
    let mut mask = [0u8; 4];
    getrandom::fill(&mut mask).map_err(|e| io::Error::other(e.to_string()))?;
    let mut header = Vec::with_capacity(14);
    header.push(0x80 | (opcode & 0x0F));
    let len = payload.len();
    if len < 126 {
        header.push(0x80 | (len as u8));
    } else if len <= u16::MAX as usize {
        header.push(0x80 | 126);
        header.extend_from_slice(&(len as u16).to_be_bytes());
    } else {
        header.push(0x80 | 127);
        header.extend_from_slice(&(len as u64).to_be_bytes());
    }
    header.extend_from_slice(&mask);
    let mut masked = Vec::with_capacity(len);
    for (i, &b) in payload.iter().enumerate() {
        masked.push(b ^ mask[i & 3]);
    }
    stream.write_all(&header)?;
    stream.write_all(&masked)?;
    stream.flush()
}

fn read_ws_frame(stream: &mut TcpStream) -> io::Result<(bool, u8, Vec<u8>)> {
    let mut head = [0u8; 2];
    stream.read_exact(&mut head)?;
    let fin = (head[0] & 0x80) != 0;
    let opcode = head[0] & 0x0F;
    let masked = (head[1] & 0x80) != 0;
    let mut len = (head[1] & 0x7F) as u64;
    if len == 126 {
        let mut ext = [0u8; 2];
        stream.read_exact(&mut ext)?;
        len = u16::from_be_bytes(ext) as u64;
    } else if len == 127 {
        let mut ext = [0u8; 8];
        stream.read_exact(&mut ext)?;
        len = u64::from_be_bytes(ext);
    }
    if len as usize > MAX_FRAME_BYTES {
        return Err(io::Error::new(
            io::ErrorKind::InvalidData,
            "CDP WebSocket frame exceeds limit",
        ));
    }
    let mut mask = [0u8; 4];
    if masked {
        stream.read_exact(&mut mask)?;
    }
    let mut data = vec![0u8; len as usize];
    stream.read_exact(&mut data)?;
    if masked {
        for (i, b) in data.iter_mut().enumerate() {
            *b ^= mask[i & 3];
        }
    }
    Ok((fin, opcode, data))
}

type PendingMap = Arc<Mutex<HashMap<u64, mpsc::Sender<Result<Value, String>>>>>;
type LoadWaiters = Arc<Mutex<HashMap<String, Vec<mpsc::Sender<()>>>>>;

struct WsConn {
    writer: Arc<Mutex<TcpStream>>,
    seq: AtomicU64,
    pending: PendingMap,
    loads: LoadWaiters,
    alive: Arc<AtomicBool>,
}

impl WsConn {
    fn connect(
        url: &str,
        root: Root,
        destroyed: Arc<Mutex<HashSet<String>>>,
    ) -> Result<Self, String> {
        let (host, port, path) = validate_loopback_ws(url)?;
        let addr = format!("{host}:{port}");
        let mut stream =
            TcpStream::connect(&addr).map_err(|e| format!("CDP connect failed ({addr}): {e}"))?;
        let _ = stream.set_nodelay(true);
        let _ = stream.set_read_timeout(Some(Duration::from_secs(10)));
        let _ = stream.set_write_timeout(Some(Duration::from_secs(10)));

        let mut nonce = [0u8; 16];
        getrandom::fill(&mut nonce).map_err(|e| e.to_string())?;
        let key = base64_encode(&nonce);
        let req = format!(
            "GET {path} HTTP/1.1\r\nHost: {addr}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: {key}\r\nSec-WebSocket-Version: 13\r\n\r\n"
        );
        stream
            .write_all(req.as_bytes())
            .and_then(|()| stream.flush())
            .map_err(|e| format!("CDP handshake write failed: {e}"))?;

        let mut header_buf = Vec::with_capacity(512);
        let mut byte = [0u8; 1];
        loop {
            stream
                .read_exact(&mut byte)
                .map_err(|e| format!("CDP handshake read failed: {e}"))?;
            header_buf.push(byte[0]);
            if header_buf.ends_with(b"\r\n\r\n") {
                break;
            }
            if header_buf.len() > 8192 {
                return Err("CDP handshake header too large.".into());
            }
        }
        let header_str = String::from_utf8_lossy(&header_buf);
        let first_line = header_str.lines().next().unwrap_or("");
        if !first_line.contains(" 101 ") {
            return Err(format!("CDP WebSocket upgrade rejected: {first_line}"));
        }

        let _ = stream.set_read_timeout(None);
        let mut reader = stream
            .try_clone()
            .map_err(|e| format!("CDP socket clone failed: {e}"))?;
        let writer = Arc::new(Mutex::new(stream));
        let pending: PendingMap = Arc::new(Mutex::new(HashMap::new()));
        let loads: LoadWaiters = Arc::new(Mutex::new(HashMap::new()));
        let alive = Arc::new(AtomicBool::new(true));

        let r_writer = writer.clone();
        let r_pending = pending.clone();
        let r_loads = loads.clone();
        let r_alive = alive.clone();

        thread::spawn(move || {
            let mut frag = Vec::new();
            let mut frag_opcode = 0u8;
            while let Ok((fin, opcode, payload)) = read_ws_frame(&mut reader) {
                match opcode {
                    0x9 => {
                        // Ping -> Pong
                        if let Ok(mut w) = r_writer.lock() {
                            let _ = write_ws_frame(&mut w, 0xA, &payload);
                        }
                        continue;
                    }
                    0xA => continue,
                    0x8 => break,
                    0x1 | 0x2 => {
                        frag_opcode = opcode;
                        frag = payload;
                        if !fin {
                            continue;
                        }
                    }
                    0x0 => {
                        if frag.len() + payload.len() > MAX_FRAME_BYTES {
                            break;
                        }
                        frag.extend_from_slice(&payload);
                        if !fin {
                            continue;
                        }
                    }
                    _ => continue,
                }
                if frag_opcode != 0x1 {
                    frag.clear();
                    continue;
                }
                let text = std::mem::take(&mut frag);
                let Ok(msg) = serde_json::from_slice::<Value>(&text) else {
                    continue;
                };
                if let Some(id) = msg["id"].as_u64() {
                    if let Some(tx) = r_pending.lock().ok().and_then(|mut m| m.remove(&id)) {
                        let reply = if let Some(err) = msg.get("error") {
                            Err(err["message"].as_str().unwrap_or("cdp_error").to_owned())
                        } else {
                            Ok(msg["result"].clone())
                        };
                        let _ = tx.send(reply);
                    }
                    continue;
                }
                match msg["method"].as_str().unwrap_or("") {
                    "Runtime.bindingCalled" => {
                        if msg["params"]["name"] == "__keebzyStop" {
                            let by = msg["params"]["payload"].as_str().unwrap_or("esc");
                            let _ = root.set_control(true, by);
                        }
                    }
                    "Page.loadEventFired" => {
                        if let Some(sid) = msg["sessionId"].as_str() {
                            if let Some(waiters) =
                                r_loads.lock().ok().and_then(|mut m| m.remove(sid))
                            {
                                for tx in waiters {
                                    let _ = tx.send(());
                                }
                            }
                        }
                    }
                    "Target.targetDestroyed" => {
                        if let Some(tid) = msg["params"]["targetId"].as_str() {
                            if let Ok(mut d) = destroyed.lock() {
                                d.insert(tid.to_owned());
                            }
                        }
                    }
                    _ => {}
                }
            }
            r_alive.store(false, Ordering::Release);
            if let Ok(mut map) = r_pending.lock() {
                for (_, tx) in map.drain() {
                    let _ = tx.send(Err("cdp_disconnected".into()));
                }
            }
        });

        Ok(Self {
            writer,
            seq: AtomicU64::new(0),
            pending,
            loads,
            alive,
        })
    }

    fn is_alive(&self) -> bool {
        self.alive.load(Ordering::Acquire)
    }

    fn register_load(&self, session_id: &str) -> mpsc::Receiver<()> {
        let (tx, rx) = mpsc::channel();
        if let Ok(mut map) = self.loads.lock() {
            map.entry(session_id.to_owned()).or_default().push(tx);
        }
        rx
    }

    fn send(
        &self,
        method: &str,
        params: Value,
        session_id: Option<&str>,
        timeout: Duration,
        cancel: &AtomicBool,
    ) -> Result<Value, String> {
        if !self.is_alive() {
            return Err("cdp_disconnected".into());
        }
        let id = self.seq.fetch_add(1, Ordering::Relaxed) + 1;
        let mut msg = json!({"id": id, "method": method, "params": params});
        if let Some(sid) = session_id {
            msg["sessionId"] = json!(sid);
        }
        let (tx, rx) = mpsc::channel();
        self.pending
            .lock()
            .map_err(|_| "cdp_lock_poisoned".to_owned())?
            .insert(id, tx);
        let bytes = serde_json::to_vec(&msg).map_err(|e| e.to_string())?;
        {
            let mut w = self
                .writer
                .lock()
                .map_err(|_| "cdp_lock_poisoned".to_owned())?;
            if let Err(e) = write_ws_frame(&mut w, 0x1, &bytes) {
                let _ = self.pending.lock().map(|mut m| m.remove(&id));
                self.alive.store(false, Ordering::Release);
                return Err(format!("cdp_send_failed: {e}"));
            }
        }
        let deadline = Instant::now() + timeout;
        loop {
            if cancel.load(Ordering::Acquire) {
                let _ = self.pending.lock().map(|mut m| m.remove(&id));
                return Err("request_cancelled".into());
            }
            let rem = deadline.saturating_duration_since(Instant::now());
            if rem.is_zero() {
                let _ = self.pending.lock().map(|mut m| m.remove(&id));
                return Err(format!("cdp_timeout: {method}"));
            }
            match rx.recv_timeout(rem.min(Duration::from_millis(50))) {
                Ok(res) => return res,
                Err(mpsc::RecvTimeoutError::Timeout) => continue,
                Err(mpsc::RecvTimeoutError::Disconnected) => {
                    return Err("cdp_disconnected".into());
                }
            }
        }
    }
}

impl Drop for WsConn {
    fn drop(&mut self) {
        self.alive.store(false, Ordering::Release);
        if let Ok(w) = self.writer.lock() {
            let _ = w.shutdown(std::net::Shutdown::Both);
        }
    }
}

#[derive(Clone)]
struct TargetSession {
    session_id: String,
    frame_id: String,
    world_id: Option<i64>,
    owner: Option<String>,
}

#[derive(Default)]
struct BrokerState {
    conn: Option<Arc<WsConn>>,
    next_page_id: i64,
    id_to_target: HashMap<i64, String>,
    target_to_id: HashMap<String, i64>,
    sessions: HashMap<String, TargetSession>,
    isolated_contexts: HashMap<String, String>,
    observed_pages: HashMap<String, HashSet<i64>>,
}

pub struct CdpBroker {
    root: Root,
    state: Mutex<BrokerState>,
    destroyed: Arc<Mutex<HashSet<String>>>,
}

impl CdpBroker {
    pub fn new(root: Root) -> Self {
        Self {
            root,
            state: Mutex::new(BrokerState::default()),
            destroyed: Arc::new(Mutex::new(HashSet::new())),
        }
    }

    fn blocked_hosts(&self) -> Vec<String> {
        self.root
            .config()
            .ok()
            .and_then(|c| c["blocked_sites"].as_array().cloned())
            .unwrap_or_default()
            .into_iter()
            .filter_map(|v| v.as_str().map(|s| s.to_lowercase()))
            .collect()
    }

    fn site_blocked(&self, url: &str) -> bool {
        let Some(host) = extract_host(url) else {
            return false;
        };
        let host = host.to_lowercase();
        self.blocked_hosts()
            .iter()
            .any(|b| host == *b || host.ends_with(&format!(".{b}")))
    }

    fn purge_destroyed(&self, st: &mut BrokerState) {
        if let Ok(mut d) = self.destroyed.lock() {
            for tid in d.drain() {
                st.sessions.remove(&tid);
                if let Some(pid) = st.target_to_id.remove(&tid) {
                    st.id_to_target.remove(&pid);
                }
            }
        }
    }

    fn ensure_conn(&self) -> Result<Arc<WsConn>, String> {
        let mut st = self
            .state
            .lock()
            .map_err(|_| "cdp_lock_poisoned".to_owned())?;
        self.purge_destroyed(&mut st);
        if let Some(conn) = &st.conn {
            if conn.is_alive() {
                return Ok(conn.clone());
            }
        }
        st.sessions.clear();
        st.isolated_contexts.clear();
        let url = discover_url(&self.root)?;
        let conn = Arc::new(WsConn::connect(
            &url,
            self.root.clone(),
            self.destroyed.clone(),
        )?);
        st.conn = Some(conn.clone());
        Ok(conn)
    }

    fn page_id_for(&self, target_id: &str) -> i64 {
        let mut st = self.state.lock().unwrap();
        if let Some(&id) = st.target_to_id.get(target_id) {
            return id;
        }
        st.next_page_id += 1;
        let id = st.next_page_id;
        st.target_to_id.insert(target_id.to_owned(), id);
        st.id_to_target.insert(id, target_id.to_owned());
        id
    }

    fn target_for(&self, page_id: i64) -> Result<String, String> {
        let mut st = self.state.lock().unwrap();
        self.purge_destroyed(&mut st);
        st.id_to_target
            .get(&page_id)
            .cloned()
            .ok_or_else(|| "no_page: No tab has that pageId. Call list_pages.".to_owned())
    }

    fn check_owner(&self, agent: &str, target_id: &str) -> Result<(), String> {
        let st = self.state.lock().unwrap();
        if let Some(s) = st.sessions.get(target_id) {
            if let Some(owner) = &s.owner {
                if owner != agent {
                    return Err(
                        "tab_busy: Another agent is using this tab. No action sent. Choose another tab."
                            .into(),
                    );
                }
            }
        }
        Ok(())
    }

    fn attach(
        &self,
        conn: &WsConn,
        target_id: &str,
        owner: Option<&str>,
        bind_esc: bool,
        cancel: &AtomicBool,
    ) -> Result<TargetSession, String> {
        {
            let st = self.state.lock().unwrap();
            if let Some(existing) = st.sessions.get(target_id) {
                return Ok(existing.clone());
            }
        }
        let attached = conn.send(
            "Target.attachToTarget",
            json!({"targetId": target_id, "flatten": true}),
            None,
            Duration::from_secs(10),
            cancel,
        )?;
        let session_id = attached["sessionId"]
            .as_str()
            .ok_or("missing sessionId")?
            .to_owned();
        conn.send(
            "Page.enable",
            json!({}),
            Some(&session_id),
            Duration::from_secs(10),
            cancel,
        )?;
        if bind_esc {
            let _ = conn.send(
                "Runtime.enable",
                json!({}),
                Some(&session_id),
                Duration::from_secs(5),
                cancel,
            );
            let _ = conn.send(
                "Runtime.addBinding",
                json!({"name": "__keebzyStop"}),
                Some(&session_id),
                Duration::from_secs(5),
                cancel,
            );
            let _ = conn.send(
                "Page.addScriptToEvaluateOnNewDocument",
                json!({"source": ESC_STOP_SCRIPT}),
                Some(&session_id),
                Duration::from_secs(5),
                cancel,
            );
            let _ = conn.send(
                "Runtime.evaluate",
                json!({"expression": ESC_STOP_SCRIPT}),
                Some(&session_id),
                Duration::from_secs(5),
                cancel,
            );
        }
        let tree = conn.send(
            "Page.getFrameTree",
            json!({}),
            Some(&session_id),
            Duration::from_secs(10),
            cancel,
        )?;
        let frame_id = tree["frameTree"]["frame"]["id"]
            .as_str()
            .unwrap_or("")
            .to_owned();
        let entry = TargetSession {
            session_id,
            frame_id,
            world_id: None,
            owner: owner.map(str::to_owned),
        };
        self.state
            .lock()
            .unwrap()
            .sessions
            .insert(target_id.to_owned(), entry.clone());
        Ok(entry)
    }

    fn ensure_world(
        &self,
        conn: &WsConn,
        target_id: &str,
        fresh: bool,
        cancel: &AtomicBool,
    ) -> Result<(String, i64), String> {
        let current = self
            .state
            .lock()
            .unwrap()
            .sessions
            .get(target_id)
            .cloned()
            .ok_or("session_missing")?;
        if !fresh {
            if let Some(wid) = current.world_id {
                return Ok((current.session_id, wid));
            }
        }
        let tree = conn.send(
            "Page.getFrameTree",
            json!({}),
            Some(&current.session_id),
            Duration::from_secs(10),
            cancel,
        )?;
        let frame_id = tree["frameTree"]["frame"]["id"]
            .as_str()
            .unwrap_or(&current.frame_id)
            .to_owned();
        let world = conn.send(
            "Page.createIsolatedWorld",
            json!({"frameId": frame_id, "worldName": "keebzy", "grantUniveralAccess": false}),
            Some(&current.session_id),
            Duration::from_secs(10),
            cancel,
        )?;
        let wid = world["executionContextId"]
            .as_i64()
            .ok_or("missing executionContextId")?;
        if let Some(s) = self.state.lock().unwrap().sessions.get_mut(target_id) {
            s.frame_id = frame_id;
            s.world_id = Some(wid);
        }
        Ok((current.session_id, wid))
    }

    fn run_dom(
        &self,
        conn: &WsConn,
        target_id: &str,
        action: &Value,
        fresh_world: bool,
        timeout: Duration,
        cancel: &AtomicBool,
    ) -> Result<Value, String> {
        let eval = |sid: &str, wid: i64| -> Result<Value, String> {
            let expr = format!("{DOM_HELPER}({action})");
            let res = conn.send(
                "Runtime.evaluate",
                json!({
                    "contextId": wid,
                    "expression": expr,
                    "returnByValue": true,
                    "awaitPromise": true
                }),
                Some(sid),
                timeout,
                cancel,
            )?;
            if let Some(exc) = res.get("exceptionDetails") {
                return Err(exc["text"].as_str().unwrap_or("dom_eval_failed").to_owned());
            }
            Ok(res["result"]["value"].clone())
        };
        let (sid, wid) = self.ensure_world(conn, target_id, fresh_world, cancel)?;
        match eval(&sid, wid) {
            Ok(v) => Ok(v),
            Err(_)
                if matches!(
                    action["kind"].as_str(),
                    Some("snapshot" | "settle" | "wait")
                ) =>
            {
                let (sid2, wid2) = self.ensure_world(conn, target_id, true, cancel)?;
                eval(&sid2, wid2)
            }
            Err(_) => Err("target_changed".into()),
        }
    }

    pub fn call(
        &self,
        agent: &str,
        method: &str,
        args: &Value,
        cancel: &AtomicBool,
    ) -> Result<Value, String> {
        if self.root.control().stopped {
            return Err("stopped".into());
        }
        let conn = self.ensure_conn()?;
        match method {
            "pages" => {
                let targets = conn.send(
                    "Target.getTargets",
                    json!({}),
                    None,
                    Duration::from_secs(10),
                    cancel,
                )?;
                let query = args["query"]
                    .as_str()
                    .unwrap_or("")
                    .to_lowercase();
                let words: Vec<&str> = query.split_whitespace().collect();
                let mut pages = Vec::new();
                for t in targets["targetInfos"].as_array().into_iter().flatten() {
                    if t["type"] != "page" {
                        continue;
                    }
                    let url = t["url"].as_str().unwrap_or("");
                    if !(url.starts_with("http://") || url.starts_with("https://"))
                        || self.site_blocked(url)
                    {
                        continue;
                    }
                    let title = t["title"].as_str().unwrap_or("");
                    let hay = format!("{title} {url}").to_lowercase();
                    if !words.iter().all(|w| hay.contains(w)) {
                        continue;
                    }
                    let tid = t["targetId"].as_str().unwrap_or("");
                    let pid = self.page_id_for(tid);
                    let (opened_here, other) = {
                        let st = self.state.lock().unwrap();
                        match st.sessions.get(tid).and_then(|s| s.owner.as_deref()) {
                            Some(o) if o == agent => (true, false),
                            Some(_) => (false, true),
                            None => (false, false),
                        }
                    };
                    pages.push(json!({
                        "pageId": pid,
                        "url": url,
                        "title": title,
                        "openedHere": opened_here,
                        "inUseByAnotherAgent": other,
                        "transport": "cdp",
                    }));
                }
                Ok(json!({"pages": pages}))
            }
            "open" => {
                let url = args["url"].as_str().ok_or("bad_url")?;
                if self.site_blocked(url) {
                    return Err(
                        "site_blocked: That site is blocked in Keebzy config. Nothing sent.".into(),
                    );
                }
                let isolated = args["isolated"] == true;
                let browser_context_id = if isolated {
                    let existing = self
                        .state
                        .lock()
                        .unwrap()
                        .isolated_contexts
                        .get(agent)
                        .cloned();
                    match existing {
                        Some(id) => Some(id),
                        None => {
                            let created = conn.send(
                                "Target.createBrowserContext",
                                json!({"disposeOnDetach": true}),
                                None,
                                Duration::from_secs(10),
                                cancel,
                            )?;
                            let id = created["browserContextId"]
                                .as_str()
                                .ok_or("createBrowserContext failed")?
                                .to_owned();
                            self.state
                                .lock()
                                .unwrap()
                                .isolated_contexts
                                .insert(agent.to_owned(), id.clone());
                            Some(id)
                        }
                    }
                } else {
                    None
                };
                let mut create_params = json!({
                    "url": "about:blank",
                    "background": true
                });
                if args["visualWindow"] == true {
                    create_params["newWindow"] = json!(true);
                }
                if let Some(ctx) = browser_context_id {
                    create_params["browserContextId"] = json!(ctx);
                }
                let created = conn.send(
                    "Target.createTarget",
                    create_params,
                    None,
                    Duration::from_secs(10),
                    cancel,
                )?;
                let tid = created["targetId"]
                    .as_str()
                    .ok_or("open_uncertain")?
                    .to_owned();
                let pid = self.page_id_for(&tid);
                let session = self.attach(&conn, &tid, Some(agent), true, cancel)?;
                let load_rx = conn.register_load(&session.session_id);
                conn.send(
                    "Page.navigate",
                    json!({"url": url}),
                    Some(&session.session_id),
                    Duration::from_secs(15),
                    cancel,
                )?;
                let _ = load_rx.recv_timeout(Duration::from_secs(15));
                if let Some(s) = self.state.lock().unwrap().sessions.get_mut(&tid) {
                    s.world_id = None;
                }
                if args["atLoad"] != true {
                    let _ = self.run_dom(
                        &conn,
                        &tid,
                        &json!({"kind": "settle", "quiet": 200, "max": 2500}),
                        true,
                        Duration::from_secs(5),
                        cancel,
                    );
                }
                let snap = self.run_dom(
                    &conn,
                    &tid,
                    &json!({
                        "kind": "snapshot",
                        "controlQuery": args.get("controlQuery"),
                        "controlExact": args.get("controlExact"),
                        "controlRole": args.get("controlRole"),
                    }),
                    false,
                    Duration::from_secs(10),
                    cancel,
                )?;
                if snap["url"].as_str().is_some_and(|u| self.site_blocked(u)) {
                    let _ = conn.send(
                        "Target.closeTarget",
                        json!({"targetId": tid}),
                        None,
                        Duration::from_secs(5),
                        cancel,
                    );
                    return Err("site_blocked: Redirected to a blocked site.".into());
                }
                self.state
                    .lock()
                    .unwrap()
                    .observed_pages
                    .entry(agent.to_owned())
                    .or_default()
                    .insert(pid);
                Ok(json!({
                    "pageId": pid,
                    "url": snap["url"],
                    "title": snap["title"],
                    "isolated": isolated,
                    "openedHere": true,
                    "after": snap
                }))
            }
            "navigate" => {
                let pid = args["pageId"].as_i64().ok_or("no_page")?;
                let url = args["url"].as_str().ok_or("bad_url")?;
                if self.site_blocked(url) {
                    return Err("site_blocked".into());
                }
                let tid = self.target_for(pid)?;
                self.check_owner(agent, &tid)?;
                let session = self.attach(&conn, &tid, None, false, cancel)?;
                let load_rx = conn.register_load(&session.session_id);
                conn.send(
                    "Page.navigate",
                    json!({"url": url}),
                    Some(&session.session_id),
                    Duration::from_secs(15),
                    cancel,
                )?;
                let _ = load_rx.recv_timeout(Duration::from_secs(15));
                if let Some(s) = self.state.lock().unwrap().sessions.get_mut(&tid) {
                    s.world_id = None;
                }
                if args["atLoad"] != true {
                    let _ = self.run_dom(
                        &conn,
                        &tid,
                        &json!({"kind": "settle", "quiet": 200, "max": 2500}),
                        true,
                        Duration::from_secs(5),
                        cancel,
                    );
                }
                let snap = self.run_dom(
                    &conn,
                    &tid,
                    &json!({
                        "kind": "snapshot",
                        "controlQuery": args.get("controlQuery"),
                        "controlExact": args.get("controlExact"),
                        "controlRole": args.get("controlRole"),
                    }),
                    false,
                    Duration::from_secs(10),
                    cancel,
                )?;
                if snap["url"].as_str().is_some_and(|u| self.site_blocked(u)) {
                    return Err("site_blocked".into());
                }
                self.state
                    .lock()
                    .unwrap()
                    .observed_pages
                    .entry(agent.to_owned())
                    .or_default()
                    .insert(pid);
                Ok(json!({"pageId": pid, "url": snap["url"], "title": snap["title"], "after": snap}))
            }
            "snapshot" => {
                let pid = args["pageId"].as_i64().ok_or("no_page")?;
                let tid = self.target_for(pid)?;
                let _ = self.attach(&conn, &tid, None, false, cancel)?;
                let mut snap = self.run_dom(
                    &conn,
                    &tid,
                    &json!({
                        "kind": "snapshot",
                        "offset": args.get("offset"),
                        "limit": args.get("limit"),
                        "textOffset": args.get("textOffset"),
                        "textLimit": args.get("textLimit"),
                        "controlQuery": args.get("controlQuery"),
                        "controlExact": args.get("controlExact"),
                        "controlRole": args.get("controlRole"),
                    }),
                    false,
                    Duration::from_secs(10),
                    cancel,
                )?;
                if snap["url"].as_str().is_some_and(|u| self.site_blocked(u)) {
                    return Err("site_blocked".into());
                }
                if let Some(obj) = snap.as_object_mut() {
                    obj.insert("pageId".into(), json!(pid));
                }
                self.state
                    .lock()
                    .unwrap()
                    .observed_pages
                    .entry(agent.to_owned())
                    .or_default()
                    .insert(pid);
                Ok(snap)
            }
            "click" => {
                let pid = args["pageId"].as_i64().ok_or("no_page")?;
                let tid = self.target_for(pid)?;
                self.check_owner(agent, &tid)?;
                let res = self.run_dom(
                    &conn,
                    &tid,
                    &json!({"kind": "click", "uid": args["uid"]}),
                    false,
                    Duration::from_secs(10),
                    cancel,
                )?;
                if res["ok"] != true {
                    return Err(res["error"].as_str().unwrap_or("click_failed").to_owned());
                }
                let _ = self.run_dom(
                    &conn,
                    &tid,
                    &json!({"kind": "settle", "quiet": 200, "max": 2500, "afterText": args.get("afterText")}),
                    false,
                    Duration::from_secs(5),
                    cancel,
                );
                let after = self.run_dom(
                    &conn,
                    &tid,
                    &json!({"kind": "snapshot"}),
                    false,
                    Duration::from_secs(10),
                    cancel,
                )?;
                Ok(json!({"ok": true, "after": after}))
            }
            "fill" | "append" => {
                let pid = args["pageId"].as_i64().ok_or("no_page")?;
                let tid = self.target_for(pid)?;
                self.check_owner(agent, &tid)?;
                let val = if method == "append" {
                    &args["text"]
                } else {
                    &args["value"]
                };
                let res = self.run_dom(
                    &conn,
                    &tid,
                    &json!({"kind": "fill", "uid": args["uid"], "value": val, "append": method == "append"}),
                    false,
                    Duration::from_secs(10),
                    cancel,
                )?;
                if res["ok"] != true {
                    return Err(res["error"].as_str().unwrap_or("fill_failed").to_owned());
                }
                let _ = self.run_dom(
                    &conn,
                    &tid,
                    &json!({"kind": "settle", "quiet": 200, "max": 2500}),
                    false,
                    Duration::from_secs(5),
                    cancel,
                );
                let after = self.run_dom(
                    &conn,
                    &tid,
                    &json!({"kind": "snapshot"}),
                    false,
                    Duration::from_secs(10),
                    cancel,
                )?;
                Ok(json!({"ok": true, "value": res["value"], "after": after}))
            }
            "fill_form" => {
                let pid = args["pageId"].as_i64().ok_or("no_page")?;
                let tid = self.target_for(pid)?;
                self.check_owner(agent, &tid)?;
                let res = self.run_dom(
                    &conn,
                    &tid,
                    &json!({"kind": "fill_form", "fields": args["fields"], "submit": args.get("submit")}),
                    false,
                    Duration::from_secs(15),
                    cancel,
                )?;
                if res["ok"] != true {
                    let code = res["error"].as_str().unwrap_or("fill_failed");
                    let done = res["filled"].as_array().map_or(0, Vec::len);
                    return Err(format!(
                        "{code}: fill_form stopped after {done} fields. Observe before continuing; never replay."
                    ));
                }
                let _ = self.run_dom(
                    &conn,
                    &tid,
                    &json!({"kind": "settle", "quiet": 200, "max": 2500, "afterText": args.get("afterText")}),
                    false,
                    Duration::from_secs(5),
                    cancel,
                );
                let after = self.run_dom(
                    &conn,
                    &tid,
                    &json!({"kind": "snapshot"}),
                    false,
                    Duration::from_secs(10),
                    cancel,
                )?;
                Ok(json!({"ok": true, "filled": res["filled"], "submitted": res["submitted"], "after": after}))
            }
            "hover" | "scroll" => {
                let pid = args["pageId"].as_i64().ok_or("no_page")?;
                let tid = self.target_for(pid)?;
                self.check_owner(agent, &tid)?;
                let mut payload = args.clone();
                if let Some(obj) = payload.as_object_mut() {
                    obj.insert("kind".into(), json!(method));
                }
                let res = self.run_dom(
                    &conn,
                    &tid,
                    &payload,
                    false,
                    Duration::from_secs(10),
                    cancel,
                )?;
                if res["ok"] != true {
                    return Err(res["error"].as_str().unwrap_or("failed").to_owned());
                }
                let after = self.run_dom(
                    &conn,
                    &tid,
                    &json!({"kind": "snapshot"}),
                    false,
                    Duration::from_secs(10),
                    cancel,
                )?;
                Ok(json!({"ok": true, "after": after}))
            }
            "wait" => {
                let pid = args["pageId"].as_i64().ok_or("no_page")?;
                let tid = self.target_for(pid)?;
                let _ = self.attach(&conn, &tid, None, false, cancel)?;
                let mut payload = args.clone();
                if let Some(obj) = payload.as_object_mut() {
                    obj.insert("kind".into(), json!("wait"));
                }
                let res = self.run_dom(
                    &conn,
                    &tid,
                    &payload,
                    false,
                    Duration::from_secs(25),
                    cancel,
                )?;
                if res["ok"] != true {
                    return Err(res["error"].as_str().unwrap_or("wait_timeout").to_owned());
                }
                let after = self.run_dom(
                    &conn,
                    &tid,
                    &json!({"kind": "snapshot"}),
                    false,
                    Duration::from_secs(10),
                    cancel,
                )?;
                Ok(json!({"ok": true, "after": after}))
            }
            "back" | "reload" => {
                let pid = args["pageId"].as_i64().ok_or("no_page")?;
                let tid = self.target_for(pid)?;
                self.check_owner(agent, &tid)?;
                let session = self.attach(&conn, &tid, None, false, cancel)?;
                let load_rx = conn.register_load(&session.session_id);
                if method == "reload" {
                    conn.send(
                        "Page.reload",
                        json!({}),
                        Some(&session.session_id),
                        Duration::from_secs(10),
                        cancel,
                    )?;
                } else {
                    let hist = conn.send(
                        "Page.getNavigationHistory",
                        json!({}),
                        Some(&session.session_id),
                        Duration::from_secs(10),
                        cancel,
                    )?;
                    let idx = hist["currentIndex"].as_i64().unwrap_or(0);
                    if idx <= 0 {
                        return Err("no_history".into());
                    }
                    let entry_id = hist["entries"][(idx - 1) as usize]["id"]
                        .as_i64()
                        .ok_or("no_history")?;
                    conn.send(
                        "Page.navigateToHistoryEntry",
                        json!({"entryId": entry_id}),
                        Some(&session.session_id),
                        Duration::from_secs(10),
                        cancel,
                    )?;
                }
                let _ = load_rx.recv_timeout(Duration::from_secs(15));
                if let Some(s) = self.state.lock().unwrap().sessions.get_mut(&tid) {
                    s.world_id = None;
                }
                let after = self.run_dom(
                    &conn,
                    &tid,
                    &json!({"kind": "snapshot"}),
                    true,
                    Duration::from_secs(10),
                    cancel,
                )?;
                Ok(json!({"ok": true, "after": after}))
            }
            "key" => {
                let pid = args["pageId"].as_i64().ok_or("no_page")?;
                let tid = self.target_for(pid)?;
                self.check_owner(agent, &tid)?;
                let session = self.attach(&conn, &tid, None, false, cancel)?;
                let key = args["key"].as_str().ok_or("invalid_key")?;
                let (modifiers, base_key) = parse_key_spec(key);
                conn.send(
                    "Input.dispatchKeyEvent",
                    json!({"type": "keyDown", "key": base_key, "modifiers": modifiers}),
                    Some(&session.session_id),
                    Duration::from_secs(5),
                    cancel,
                )?;
                conn.send(
                    "Input.dispatchKeyEvent",
                    json!({"type": "keyUp", "key": base_key, "modifiers": modifiers}),
                    Some(&session.session_id),
                    Duration::from_secs(5),
                    cancel,
                )?;
                let _ = self.run_dom(
                    &conn,
                    &tid,
                    &json!({"kind": "settle", "quiet": 150, "max": 1200}),
                    false,
                    Duration::from_secs(5),
                    cancel,
                );
                let after = self.run_dom(
                    &conn,
                    &tid,
                    &json!({"kind": "snapshot"}),
                    false,
                    Duration::from_secs(10),
                    cancel,
                )?;
                Ok(json!({"ok": true, "after": after}))
            }
            "screenshot" => {
                let pid = args["pageId"].as_i64().ok_or("no_page")?;
                let tid = self.target_for(pid)?;
                let session = self.attach(&conn, &tid, None, false, cancel)?;
                let shot = conn.send(
                    "Page.captureScreenshot",
                    json!({"format": "png", "fromSurface": true, "captureBeyondViewport": false}),
                    Some(&session.session_id),
                    Duration::from_secs(6),
                    cancel,
                )?;
                let data = shot["data"].as_str().ok_or("capture_failed")?;
                Ok(json!({"ok": true, "pageId": pid, "image": data}))
            }
            "close" => {
                let pid = args["pageId"].as_i64().ok_or("no_page")?;
                let tid = self.target_for(pid)?;
                self.check_owner(agent, &tid)?;
                conn.send(
                    "Target.closeTarget",
                    json!({"targetId": tid}),
                    None,
                    Duration::from_secs(5),
                    cancel,
                )?;
                let mut st = self.state.lock().unwrap();
                st.sessions.remove(&tid);
                st.target_to_id.remove(&tid);
                st.id_to_target.remove(&pid);
                Ok(json!({"closed": true, "pageId": pid}))
            }
            "finish" => {
                let mut closed = Vec::new();
                for pid in args["temporaryPages"]
                    .as_array()
                    .into_iter()
                    .flatten()
                    .filter_map(Value::as_i64)
                {
                    if let Ok(tid) = self.target_for(pid) {
                        let owned = self
                            .state
                            .lock()
                            .unwrap()
                            .sessions
                            .get(&tid)
                            .and_then(|s| s.owner.as_deref())
                            == Some(agent);
                        if owned
                            && conn
                                .send(
                                    "Target.closeTarget",
                                    json!({"targetId": tid}),
                                    None,
                                    Duration::from_secs(5),
                                    cancel,
                                )
                                .is_ok()
                        {
                            let mut st = self.state.lock().unwrap();
                            st.sessions.remove(&tid);
                            st.target_to_id.remove(&tid);
                            st.id_to_target.remove(&pid);
                            closed.push(pid);
                        }
                    }
                }
                Ok(json!({"ok": true, "closed": closed, "collapsed": []}))
            }
            _ => Err(format!(
                "unsupported_in_cdp: '{method}' is currently only available on the extension transport."
            )),
        }
    }
}

impl Drop for CdpBroker {
    fn drop(&mut self) {
        if let Ok(mut st) = self.state.lock() {
            if let Some(conn) = st.conn.take() {
                let never = AtomicBool::new(false);
                for (_, ctx) in st.isolated_contexts.drain() {
                    let _ = conn.send(
                        "Target.disposeBrowserContext",
                        json!({"browserContextId": ctx}),
                        None,
                        Duration::from_secs(2),
                        &never,
                    );
                }
            }
        }
    }
}

fn extract_host(url: &str) -> Option<&str> {
    let rest = url
        .strip_prefix("https://")
        .or_else(|| url.strip_prefix("http://"))?;
    let authority = rest.split('/').next()?;
    let host_port = authority.rsplit('@').next()?;
    if let Some(inner) = host_port.strip_prefix('[') {
        inner.split(']').next()
    } else {
        host_port.split(':').next()
    }
}

fn parse_key_spec(spec: &str) -> (u8, String) {
    let mut modifiers = 0u8;
    let mut key = spec.trim().to_owned();
    for part in spec.split('+') {
        let p = part.trim();
        match p.to_lowercase().as_str() {
            "alt" => modifiers |= 1,
            "ctrl" | "control" => modifiers |= 2,
            "meta" | "cmd" | "command" => modifiers |= 4,
            "shift" => modifiers |= 8,
            _ => key = p.to_owned(),
        }
    }
    (modifiers, key)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn loopback_ws_validation_rejects_remote_hosts() {
        assert!(validate_loopback_ws("ws://127.0.0.1:9222/devtools/browser/abc").is_ok());
        assert!(validate_loopback_ws("ws://localhost:9222/devtools/browser/abc").is_ok());
        assert!(validate_loopback_ws("ws://[::1]:9222/devtools/browser/abc").is_ok());
        assert!(validate_loopback_ws("ws://192.168.1.10:9222/devtools/browser/abc").is_err());
        assert!(validate_loopback_ws("wss://127.0.0.1:9222/devtools/browser/abc").is_err());
        assert!(validate_loopback_ws("http://127.0.0.1:9222/json").is_err());
        assert!(validate_loopback_ws("ws://127.0.0.1:0/devtools").is_err());
    }

    #[test]
    fn base64_encodes_rfc4648_vectors() {
        assert_eq!(base64_encode(b""), "");
        assert_eq!(base64_encode(b"f"), "Zg==");
        assert_eq!(base64_encode(b"fo"), "Zm8=");
        assert_eq!(base64_encode(b"foo"), "Zm9v");
        assert_eq!(base64_encode(b"foobar"), "Zm9vYmFy");
    }

    #[test]
    fn host_extraction_and_key_modifiers_work() {
        assert_eq!(
            extract_host("https://example.com:8443/a"),
            Some("example.com")
        );
        assert_eq!(extract_host("http://127.0.0.1:9222/x"), Some("127.0.0.1"));
        assert_eq!(parse_key_spec("Ctrl+Shift+L"), (10, "L".into()));
        assert_eq!(parse_key_spec("Enter"), (0, "Enter".into()));
    }
}
