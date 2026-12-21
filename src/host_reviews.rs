//! Owner-facing projections only. The paired worker reserves, rechecks and consumes grants.
use crate::state;
use serde_json::{json, Value};
use std::{
    collections::HashMap,
    fs,
    path::{Path, PathBuf},
    time::{Duration, Instant},
};

struct Card {
    peer: String,
    call: Value,
    model: Value,
    heartbeat: Instant,
    projection: Option<fs::File>,
}
pub struct Queue {
    dir: PathBuf,
    cards: HashMap<String, Card>,
}
impl Queue {
    pub fn new(path: &Path) -> Self {
        Self {
            dir: path.join("reviews"),
            cards: HashMap::new(),
        }
    }
    fn save(&mut self, id: &str) -> bool {
        let Some(card) = self.cards.get_mut(id) else {
            return false;
        };
        let body = card.model.to_string();
        if body.len() > 512 * 1024 || fs::create_dir_all(&self.dir).is_err() {
            return false;
        }
        let path = self.dir.join(format!("{id}.json"));
        // The projection must disappear even on TerminateProcess. Write under
        // a random name, open for delete-on-close, then publish the complete file.
        let tmp = self.dir.join(format!("{}.tmp", state::random_hex(16)));
        if fs::write(&tmp, body).is_err() {
            return false;
        }
        let mut opts = fs::OpenOptions::new();
        opts.read(true);
        #[cfg(windows)]
        {
            use std::os::windows::fs::OpenOptionsExt;
            use windows_sys::Win32::Storage::FileSystem::FILE_FLAG_DELETE_ON_CLOSE;
            opts.custom_flags(FILE_FLAG_DELETE_ON_CLOSE);
        }
        let Ok(f) = opts.open(&tmp) else {
            let _ = fs::remove_file(&tmp);
            return false;
        };
        card.projection.take();
        if fs::rename(&tmp, path).is_err() {
            let _ = fs::remove_file(&tmp);
            return false;
        }
        card.projection = Some(f);
        true
    }
    fn remove(&mut self, id: &str) {
        if self.cards.remove(id).is_some() {
            for suffix in ["json", "decision"] {
                let _ = fs::remove_file(self.dir.join(format!("{id}.{suffix}")));
            }
        }
    }
    pub fn clear(&mut self, peer: &str) {
        let ids: Vec<_> = self
            .cards
            .iter()
            .filter(|(_, c)| c.peer == peer)
            .map(|(id, _)| id.clone())
            .collect();
        for id in ids {
            self.remove(&id)
        }
    }
    pub fn update(&mut self, msg: &Value, peer: &str, subject: &Value, call: &Value) {
        let Some(id) = msg["id"].as_str().filter(|s| state::is_hex(s, 32)) else {
            return;
        };
        if msg["op"] == "review" {
            if subject["mode"] != "copilot"
                || !call.is_string()
                || msg["call"] != *call
                || self.cards.contains_key(id)
            {
                return;
            }
            let details = &msg["details"];
            let mut model = json!({"id":id,"modeKey":subject["modeKey"],"modeIntegration":subject["modeIntegration"],
                "client":subject["client"],"managedClient":subject["managedClient"],"authorizationEpoch":subject["authorizationEpoch"],"granted":false,"task":details["items"].as_array().is_some_and(|v|!v.is_empty())});
            for field in [
                "origin",
                "destination",
                "kind",
                "action",
                "operation",
                "item",
                "collection",
                "profile",
                "items",
                "completed",
                "remaining",
            ] {
                model[field] = details[field].clone();
            }
            self.cards.insert(
                id.into(),
                Card {
                    peer: peer.into(),
                    call: call.clone(),
                    model,
                    heartbeat: Instant::now(),
                    projection: None,
                },
            );
            self.save(id);
        } else if let Some(card) = self.cards.get_mut(id).filter(|c| c.peer == peer) {
            if msg["op"] == "withdrawReview" {
                self.remove(id);
                return;
            }
            card.model["granted"] = json!(true);
            for field in ["completed", "remaining", "items"] {
                if let Some(value) = msg.get(field) {
                    card.model[field] = value.clone()
                }
            }
            self.save(id);
        }
    }
    pub fn poll(&mut self) -> (Vec<Value>, Vec<(String, Value)>) {
        let mut replies = vec![];
        let mut beats = vec![];
        for (id, card) in &mut self.cards {
            let path = self.dir.join(format!("{id}.decision"));
            if let Ok(text) = fs::read_to_string(&path) {
                let decision = text.trim_start_matches('\u{feff}').trim();
                if fs::remove_file(path).is_ok()
                    && match decision {
                        "revoke" => card.model["granted"] == true,
                        "once" | "deny" => card.model["granted"] == false,
                        "all" => card.model["granted"] == false && card.model["task"] == true,
                        _ => false,
                    }
                {
                    replies.push(json!({"reviewReply":{"id":id,"decision":decision}}));
                }
            }
            if card.model["granted"] != true && card.heartbeat.elapsed() >= Duration::from_secs(3) {
                beats.push((
                    card.peer.clone(),
                    json!({"id":card.call,"reviewPending":true}),
                ));
                card.heartbeat = Instant::now();
            }
        }
        (replies, beats)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[cfg(windows)]
    #[test]
    fn projection_lifetime_bound_to_producer() {
        let root = std::env::temp_dir().join(state::random_hex(16));
        let mut q = Queue::new(&root);
        let id = state::random_hex(16);
        let path = q.dir.join(format!("{id}.json"));
        let msg = json!({"op":"review","call":"test","id":id,"details":{"operation":"archive"}});
        q.update(&msg, "p", &json!({"mode":"copilot"}), &json!("test"));
        assert!(fs::read_to_string(&path).unwrap().contains("archive"));
        q.update(
            &json!({"op":"reviewProgress","id":id}),
            "p",
            &Value::Null,
            &Value::Null,
        );
        assert!(fs::read_to_string(&path)
            .unwrap()
            .contains("\"granted\":true"));
        drop(q);
        assert!(!path.exists());
        fs::remove_dir_all(root).unwrap();
    }
    #[test]
    fn decisions_are_consumed_once_and_bound_to_peer() {
        let root = std::env::temp_dir().join(state::random_hex(16));
        let mut q = Queue::new(&root);
        let id = state::random_hex(16);
        let mut request =
            json!({"op":"review","call":"one","id":id,"details":{"items":["sample"]}});
        let call = json!("one");
        q.update(&request, "a", &json!({"mode":"autopilot"}), &call);
        assert!(q.cards.is_empty());
        q.update(&request, "a", &json!({"mode":"copilot"}), &call);
        fs::write(q.dir.join(format!("{id}.decision")), "all").unwrap();
        assert_eq!(q.poll().0[0]["reviewReply"]["decision"], "all");
        assert!(q.poll().0.is_empty());
        request["op"] = json!("withdrawReview");
        q.update(&request, "b", &Value::Null, &call);
        assert_eq!(q.cards.len(), 1);
        q.clear("a");
        assert!(q.dir.read_dir().unwrap().next().is_none());
        fs::remove_dir_all(root).unwrap();
    }
}
