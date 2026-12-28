//! Managed browser-only installations share the Windows controller with
//! the optional desktop adapter. An enrolled lane never falls back to local
//! control. Only operation metadata crosses this pipe.
use crate::state;
use serde_json::{json, Value};
use std::{
    fs,
    io::{self, Read, Write},
    path::PathBuf,
    sync::mpsc,
    thread,
    time::Duration,
};
const OFFLINE:&str="control_offline: controller unavailable or changed. Stop and check for prior effects. Never replay.";
#[derive(Clone)]
pub struct Desk(PathBuf);
pub fn identifier() -> String {
    let s = state::random_hex(16);
    format!(
        "{}-{}-{}-{}-{}",
        &s[..8],
        &s[8..12],
        &s[12..16],
        &s[16..20],
        &s[20..]
    )
}
impl Desk {
    pub fn configured(config: &Value) -> io::Result<Option<Self>> {
        let Some(path) = config.get("controller") else {
            return Ok(None);
        };
        let p = PathBuf::from(path.as_str().unwrap_or_default());
        if config["profile"] != "managed"
            || config["mode"] != "browser"
            || !p.is_absolute()
            || config["routes"] != json!(["browser"])
        {
            return Err(io::Error::other(
                "Invalid managed route. Desktop requires a separate enrolled adapter.",
            ));
        }
        Ok(Some(Self(p.join("desk"))))
    }
    fn transact(&self, msg: &Value) -> io::Result<Value> {
        self.transact_pending(msg, || {})
    }
    fn transact_bounded(
        &self,
        msg: &Value,
        max_bytes: u64,
        mut heartbeat: impl FnMut(),
    ) -> io::Result<Value> {
        if msg["op"] != "stop" && self.0.join("recovery.blocked").try_exists()? {
            return Err(io::Error::other(OFFLINE));
        }
        let pipe = fs::read_to_string(self.0.join("pipe"))?;
        let pipe = pipe.trim();
        if !pipe
            .strip_prefix("T3Presence-")
            .is_some_and(|id| state::is_hex(id, 32))
        {
            return Err(io::Error::other(OFFLINE));
        }
        // The server creates the next pipe instance after accepting a peer.
        // Only unopened connections may wait. Never repeat a request.
        let path = format!(r"\\.\pipe\{pipe}");
        let start = std::time::Instant::now();
        let mut file = loop {
            match fs::OpenOptions::new().read(true).write(true).open(&path) {
                Ok(file) => break file,
                Err(e)
                    if matches!(e.raw_os_error(), Some(2 | 231))
                        && start.elapsed() < Duration::from_millis(160) =>
                {
                    thread::sleep(Duration::from_millis(4))
                }
                Err(e) => return Err(e),
            }
        };
        file.write_all(format!("{msg}\n").as_bytes())?;
        use std::io::BufRead;
        let mut reader = std::io::BufReader::new(file);
        loop {
            let mut line = Vec::new();
            let n = reader
                .by_ref()
                .take(max_bytes + 1)
                .read_until(b'\n', &mut line)?;
            if n == 0 || n as u64 > max_bytes || line.last() != Some(&b'\n') {
                return Err(io::Error::other(OFFLINE));
            }
            let reply: Value = serde_json::from_slice(&line)?;
            if reply["reviewPending"] == true {
                heartbeat();
                continue;
            }
            return Ok(reply);
        }
    }
    fn transact_pending(&self, msg: &Value, heartbeat: impl FnMut()) -> io::Result<Value> {
        self.transact_bounded(msg, 4096, heartbeat)
    }
    pub fn owner_exchange(&self, op: &str, command: &str) -> Result<Value, String> {
        let msg = json!({"op": op, "command": command});
        if msg.to_string().len() >= 4095 {
            return Err("Owner command request is too large.".into());
        }
        // The managed controller may retain up to 512 paused rows.
        let limit = if command == "holds" { 524288 } else { 65536 };
        let desk = self.clone();
        let (tx, rx) = mpsc::sync_channel(1);
        thread::spawn(move || {
            let _ = tx.send(desk.transact_bounded(&msg, limit, || {}));
        });
        rx.recv_timeout(Duration::from_secs(5))
            .ok()
            .and_then(Result::ok)
            .ok_or_else(|| {
                "No complete response from Keebzy controller. Run `keebzy mode show` and check owner-audit.jsonl."
                    .to_owned()
            })
    }
    fn send(&self, msg: Value) -> Result<Value, String> {
        let msg_is_stop = msg["op"] == "stop";
        let desk = self.clone();
        let (tx, rx) = mpsc::sync_channel(1);
        thread::spawn(move || {
            let _ = tx.send(desk.transact(&msg));
        });
        let reply = rx
            .recv_timeout(Duration::from_secs(2))
            .ok()
            .and_then(Result::ok)
            .ok_or(OFFLINE)?;
        match reply["result"].as_str() {
            Some("ok" | "show")
                if reply["generation"]
                    .as_str()
                    .is_some_and(|s| state::is_hex(s, 32)) =>
            {
                Ok(reply)
            }
            Some("stopped") if msg_is_stop => Ok(reply),
            Some("stopped") => {
                Err("stopped: owner paused control. Stop this turn. Never replay.".into())
            }
            Some(
                "passenger"
                | "mode_changed"
                | "observe_first"
                | "unattributed_source"
                | "peer_control"
                | "approval_pending"
                | "blocked_target"
                | "input_busy",
            ) => Err(format!(
                "{}: controller refused the operation. Stop and verify prior effects.",
                reply["result"].as_str().unwrap()
            )),
            _ => Err(OFFLINE.into()),
        }
    }
    pub fn stop(&self, via: &str) -> io::Result<()> {
        // The marker is shared with Cua and survives an unavailable desk.
        state::write_atomic(
            &self.0.join("pending-stop"),
            format!("chrome:{via}").as_bytes(),
        )?;
        let _ = self.signal("keebzy-host", "stop", None);
        Ok(())
    }
    pub fn signal(&self, client: &str, op: &str, thread: Option<&str>) -> Result<(), String> {
        self.send(
            json!({"op":op,"route":"Chrome","client":client,"thread":thread,"id":identifier()}),
        )
        .map(|_| ())
    }
    pub fn mode(&self, client: &str, thread: Option<&str>) -> Option<Value> {
        self.send(
            json!({"op":"gate","route":"Chrome","client":client,"thread":thread,"id":identifier()}),
        )
        .ok()
    }
    pub fn control_status(&self) -> &'static str {
        match self
            .send(json!({"op":"gate","client":"keebzy-host","route":"Chrome","id":identifier()}))
        {
            Ok(reply) => match reply["scopedPause"].as_bool() {
                Some(false) => "running",
                Some(true) => "paused",
                None => "offline",
            },
            Err(e) if e.starts_with("stopped:") => "stopped",
            Err(_) => "offline",
        }
    }

    /// One fresh, non-interactive controller decision per bounded pipe frame.
    /// A partial reply or changed generation invalidates the entire inventory.
    pub fn inventory(&self, stamp: &Value, sites: &[Value]) -> Option<Vec<Value>> {
        if sites.is_empty() || sites.len() > 128 {
            return None;
        }
        let mut allowed = Vec::new();
        let mut start = 0;
        while start < sites.len() {
            let mut end = start;
            let mut bytes = 0;
            for site in &sites[start..] {
                let origin = site.as_str()?;
                if origin.is_empty() || origin.len() > 512 {
                    return None;
                }
                bytes += site.to_string().len() + 1;
                if bytes > 3700 {
                    break;
                }
                end += 1;
            }
            if end == start {
                return None;
            }
            let chunk = &sites[start..end];
            let req = json!({"op":"witness","route":"Chrome","client":stamp["client"],"id":stamp["id"],"sites":chunk,"observe":true});
            if req.to_string().len() >= 4095 {
                return None;
            }
            let reply = self.send(req).ok()?;
            if reply["generation"] != stamp["epoch"]
                || reply["authorizationEpoch"] != stamp["authorizationEpoch"]
            {
                return None;
            }
            let bits = reply["inventory"].as_str()?;
            if bits.len() != chunk.len() {
                return None;
            }
            for (site, bit) in chunk.iter().zip(bits.bytes()) {
                match bit {
                    b'1' => allowed.push(site.clone()),
                    b'0' => (),
                    _ => return None,
                }
            }
            start = end;
        }
        Some(allowed)
    }
    pub fn enter(
        &self,
        client: &str,
        thread: Option<&str>,
        name: &str,
        observe: bool,
        label: &str,
        title: &str,
    ) -> Result<Lease, String> {
        let req = json!({"op":"enter","client":client,"id":identifier(),"route":"Chrome","thread":thread,
            "action":name,"title":title,"colorKey":crate::colors::key(label),"observe":observe,"input":!observe});
        let res = self.send(req.clone())?;
        if !res["source"]
            .as_str()
            .is_some_and(|s| !s.is_empty() && s != "unknown")
        {
            return Err(OFFLINE.into());
        }
        Ok(Lease {
            desk: self.clone(),
            request: req,
            epoch: res["generation"].clone(),
            policy: res,
            closed: false,
        })
    }
    // Called outside the host event loop. The owner may need to decide while
    // the host processes Stop, withdrawal, and ordinary lease heartbeats.
    pub fn site(
        &self,
        stamp: &Value,
        site: &str,
        listing: bool,
        heartbeat: impl FnMut(),
    ) -> &'static str {
        let req = json!({"op":"witness","route":"Chrome","client":stamp["client"],"id":stamp["id"],"site":site,"observe":listing});
        let Ok(reply) = self.transact_pending(&req, heartbeat) else {
            return "control_offline";
        };
        if reply["result"] == "stopped" {
            return "stopped";
        }
        if reply["generation"] != stamp["epoch"]
            || reply["authorizationEpoch"] != stamp["authorizationEpoch"]
        {
            return "control_offline";
        }
        match reply["result"].as_str() {
            Some("ok" | "show") => "ok",
            Some("blocked_target") => "blocked_target",
            Some("approval_timeout") => "approval_timeout",
            Some("approval_dismissed") => "approval_dismissed",
            Some("owner_declined") => "owner_declined",
            Some("approval_pending") => "approval_pending",
            _ => "control_offline",
        }
    }
    pub fn witness(&self, stamp: &Value) -> bool {
        self.witness_info(stamp).is_some()
    }
    pub fn witness_info(&self, stamp: &Value) -> Option<Value> {
        let req =
            json!({"op":"witness","route":"Chrome","client":stamp["client"],"id":stamp["id"]});
        self.send(req).ok().filter(|r| {
            r["generation"] == stamp["epoch"]
                && r["authorizationEpoch"].is_string()
                && r["authorizationEpoch"] == stamp["authorizationEpoch"]
        })
    }
}
pub struct Lease {
    desk: Desk,
    request: Value,
    epoch: Value,
    policy: Value,
    closed: bool,
}
pub struct Transfer {
    desk: Desk,
    req: Value,
}
impl Transfer {
    pub fn session(&self) -> Value {
        self.req["transfer"].clone()
    }
}
impl Drop for Transfer {
    fn drop(&mut self) {
        self.req["op"] = json!("withdraw");
        let _ = self.desk.send(self.req.clone());
    }
}
impl Lease {
    pub fn policy(&self) -> &Value {
        &self.policy
    }
    pub fn offer(&self) -> Result<Transfer, String> {
        let mut req = self.request.clone();
        req["op"] = json!("offer");
        req["transfer"] = json!(format!("tc-{}", state::random_hex(16)));
        if self.desk.send(req.clone())?["generation"] != self.epoch {
            return Err(OFFLINE.into());
        }
        Ok(Transfer {
            desk: self.desk.clone(),
            req,
        })
    }
    pub fn stamp(&self) -> Value {
        json!({"client":self.request["client"],"id":self.request["id"],"epoch":self.epoch,"authorizationEpoch":self.policy["authorizationEpoch"]})
    }
    pub fn finish(mut self, ok: bool) -> Result<(), String> {
        self.closed = true;
        self.request["op"] = json!(if ok { "leave" } else { "failed" });
        if self.desk.send(self.request.clone())?["generation"] != self.epoch {
            return Err(OFFLINE.into());
        }
        Ok(())
    }
}
impl Drop for Lease {
    fn drop(&mut self) {
        if !self.closed {
            self.request["op"] = json!("failed");
            let _ = self.desk.send(self.request.clone());
        }
    }
}
