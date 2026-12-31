//! The MCP server's tool inventory and owner controls, without a browser.
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use std::{
    fs,
    io::{BufRead, BufReader, Write},
    path::PathBuf,
    process::{Child, ChildStdin, ChildStdout, Command, Stdio},
};

const BROWSER_TOOLS: &[&str] = &[
    "wait_for",
    "type_text",
    "presence_finish",
    "list_pages",
    "new_page",
    "navigate_page",
    "take_snapshot",
    "click",
    "fill",
    "fill_form",
    "close_page",
    "hover",
    "scroll",
    "go_back",
    "reload_page",
    "take_screenshot",
    "screenshot",
    "press_key",
    "resume_control",
    "run_verified",
];

fn root(name: &str, routes: Value) -> PathBuf {
    let dir =
        PathBuf::from(env!("CARGO_TARGET_TMPDIR")).join(format!("{name}-{}", std::process::id()));
    let _ = fs::remove_dir_all(&dir);
    fs::create_dir_all(dir.join("state")).unwrap();
    fs::write(
        dir.join("keebzy.json"),
        json!({"schema": 1, "routes": routes}).to_string(),
    )
    .unwrap();
    dir
}

struct Client {
    child: Child,
    input: ChildStdin,
    output: BufReader<ChildStdout>,
    next: u64,
}

impl Client {
    fn start(root: &PathBuf) -> Self {
        let mut child = Command::new(env!("CARGO_BIN_EXE_keebzy"))
            .args(["mcp", "--client", "Test agent", "--root"])
            .arg(root)
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .spawn()
            .unwrap();
        let input = child.stdin.take().unwrap();
        let output = BufReader::new(child.stdout.take().unwrap());
        let mut client = Client {
            child,
            input,
            output,
            next: 0,
        };
        let init = client.request(
            "initialize",
            json!({"protocolVersion": "2025-06-18", "capabilities": {},
            "clientInfo": {"name": "test", "version": "1"}}),
        );
        assert_eq!(init["serverInfo"]["name"], "keebzy");
        assert!(init["instructions"]
            .as_str()
            .unwrap()
            .contains("resume_control"));
        client
    }

    fn request(&mut self, method: &str, params: Value) -> Value {
        self.next += 1;
        let msg = json!({"jsonrpc": "2.0", "id": self.next, "method": method, "params": params});
        writeln!(self.input, "{msg}").unwrap();
        let mut line = String::new();
        self.output.read_line(&mut line).unwrap();
        let reply: Value = serde_json::from_str(&line).unwrap();
        assert_eq!(reply["id"], self.next);
        reply["result"].clone()
    }

    fn call(&mut self, name: &str, args: Value) -> (bool, String) {
        let r = self.request("tools/call", json!({"name": name, "arguments": args}));
        (
            r["isError"] == true,
            r["content"][0]["text"].as_str().unwrap().to_owned(),
        )
    }
}

impl Drop for Client {
    fn drop(&mut self) {
        // Windows termination is asynchronous. Release SQLite handles before readback.
        if self.child.kill().is_ok() {
            let _ = self.child.wait();
        }
    }
}

fn names(tools: &Value) -> Vec<String> {
    tools["tools"]
        .as_array()
        .unwrap()
        .iter()
        .map(|t| t["name"].as_str().unwrap().to_owned())
        .collect()
}

#[test]
fn clients_can_distinguish_observations_from_changes() {
    let mut client = Client::start(&root("metadata", json!(["browser", "desktop"])));
    let list = client.request("tools/list", json!({}));
    for tool in list["tools"].as_array().unwrap() {
        let name = tool["name"].as_str().unwrap();
        let read = matches!(
            name,
            "wait_for"
                | "list_pages"
                | "take_snapshot"
                | "list_windows"
                | "get_window_state"
                | "screenshot"
                | "take_screenshot"
        );
        assert_eq!(tool["annotations"]["readOnlyHint"], read, "{name}");
    }
}

#[test]
fn only_selected_routes_are_exposed() {
    let mut browser = Client::start(&root("mcp-browser", json!(["browser"])));
    assert_eq!(
        names(&browser.request("tools/list", json!({}))),
        BROWSER_TOOLS
    );
    let mut none = Client::start(&root("mcp-none", json!([])));
    assert!(names(&none.request("tools/list", json!({}))).is_empty());
    let (error, text) = none.call("click", json!({"pageId": 1, "uid": "ab-1"}));
    assert!(error && text.contains("Unknown tool"));
}

#[test]
fn stop_holds_until_resume_and_then_requires_observation() {
    let dir = root("mcp-control", json!(["browser"]));
    let mut agent = Client::start(&dir);
    let click = json!({"pageId": 1, "uid": "ab-1"});

    let (error, text) = agent.call("list_pages", json!({}));
    assert!(error && text.contains("not connected"), "{text}");

    fs::write(
        dir.join("state/control.json"),
        json!({"state": "stopped", "changed_ms": 1, "by": "popup"}).to_string(),
    )
    .unwrap();
    let (error, text) = agent.call("click", click.clone());
    assert!(error && text.contains("owner stopped"), "{text}");

    // A new process sees the same hold.
    drop(agent);
    let mut agent = Client::start(&dir);
    let (error, text) = agent.call("list_pages", json!({}));
    assert!(error && text.contains("owner stopped"), "{text}");

    let (error, text) = agent.call("resume_control", json!({}));
    assert!(!error && text.contains("running"), "{text}");
    let control: Value =
        serde_json::from_slice(&fs::read(dir.join("state/control.json")).unwrap()).unwrap();
    assert_eq!(
        (control["state"].as_str(), control["by"].as_str()),
        (Some("running"), Some("agent"))
    );

    let (error, text) = agent.call("click", click.clone());
    assert!(error && text.contains("Observe"), "{text}");
    // A failed observation does not count.
    let (error, _) = agent.call("list_pages", json!({}));
    assert!(error);
    let (error, text) = agent.call("click", click);
    assert!(error && text.contains("Observe"), "{text}");

    let db = rusqlite::Connection::open(dir.join("state/audit.sqlite")).unwrap();
    let resumed: i64 = db
        .query_row(
            "SELECT count(*) FROM events WHERE event='resume_control' AND client='Test agent'",
            [],
            |r| r.get(0),
        )
        .unwrap();
    assert_eq!(resumed, 1);
}

#[test]
fn audit_prunes_old_and_excess_events_on_write() {
    let dir = root("audit-limit", json!(["browser"]));
    let mut agent = Client::start(&dir);
    let resume = || {
        fs::write(
            dir.join("state/control.json"),
            r#"{"state":"stopped","changed_ms":1,"by":"owner"}"#,
        )
        .unwrap()
    };
    resume();
    assert!(!agent.call("resume_control", json!({})).0);
    let db = rusqlite::Connection::open(dir.join("state/audit.sqlite")).unwrap();
    db.execute_batch(
        "WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<10005)
        INSERT INTO events SELECT unixepoch()*1000,'host','agent','recent','ok' FROM n;
        INSERT INTO events VALUES (1,'host','agent','expired','ok');",
    )
    .unwrap();
    resume();
    assert!(!agent.call("resume_control", json!({})).0);
    let counts: (i64, i64, i64) = db
        .query_row(
            "SELECT count(*),sum(event='expired'),sum(event='resume_control') FROM events",
            [],
            |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?)),
        )
        .unwrap();
    assert_eq!(counts, (10000, 0, 1));
}

#[test]
fn tool_arguments_are_validated_before_any_dispatch() {
    let dir = root("mcp-args", json!(["browser", "desktop"]));
    let mut agent = Client::start(&dir);
    for (name, args, expected) in [
        (
            "fill",
            json!({"pageId": 1, "uid": "ab-1", "value": "x".repeat(10_001)}),
            "longer than 10000",
        ),
        (
            "fill",
            json!({"pageId": 1, "uid": "bad uid", "value": "ok"}),
            "invalid format",
        ),
        (
            "click",
            json!({"pageId": "1", "uid": "ab-1"}),
            "must be an integer",
        ),
        (
            "list_pages",
            json!({"query": "ok", "extra": true}),
            "unknown argument",
        ),
        (
            "new_page",
            json!({"url": "file:///c:/secret"}),
            "invalid format",
        ),
        (
            "scroll",
            json!({"pageId": 1, "direction": "sideways"}),
            "allowed values",
        ),
        ("press_key", json!({"key": "Enter"}), "pageId is required"),
        (
            "fill_form",
            json!({"pageId": 1, "fields": []}),
            "too few items",
        ),
        (
            "fill_form",
            json!({"pageId": 1, "fields": [{"uid": "ab-1", "value": "ok"}, {"uid": "nope", "value": "x"}]}),
            "fields[1]: uid has an invalid format",
        ),
        (
            "fill_form",
            json!({"pageId": 1, "fields": [{"uid": "ab-1"}]}),
            "missing required argument value",
        ),
        (
            "fill_form",
            json!({"pageId": 1, "fields": (0..31).map(|i| json!({"uid": format!("ab-{i}"), "value": "x"})).collect::<Vec<_>>()}),
            "too many items",
        ),
        (
            "fill_form",
            json!({"pageId": 1, "fields": (0..11).map(|i| json!({"uid": format!("ab-{i}"), "value": "x".repeat(10_000)})).collect::<Vec<_>>()}),
            "100,000 bytes",
        ),
        (
            "clipboard_write",
            json!({"text":"only", "files":[]}),
            "unknown argument",
        ),
        (
            "clipboard_write",
            json!({"text":"only", "image":"payload"}),
            "unknown argument",
        ),
        ("clipboard_write", json!({"text":42}), "string"),
        ("list_windows", json!({"unexpected": 1}), "unknown argument"),
        (
            "desktop_action",
            json!({"window": "A".repeat(32), "element": "b".repeat(32), "action": "delete"}),
            "allowed values",
        ),
        (
            "desktop_fill",
            json!({"window": "A".repeat(32), "fields": []}),
            "too few items",
        ),
    ] {
        if cfg!(unix) && matches!(name, "clipboard_write" | "desktop_fill") {
            continue;
        }
        let (error, text) = agent.call(name, args);
        assert!(
            error && text.contains("invalid_arguments"),
            "{name}: {text}"
        );
        assert!(text.contains(expected), "{name}: {text}");
    }
    // A valid call reaches dispatch and reports the missing browser connection.
    let (error, text) = agent.call("list_pages", json!({}));
    assert!(error && text.contains("not connected"), "{text}");
}

#[test]
fn incomplete_resume_blocks_control_without_claiming_a_stop() {
    let dir = root("missing-epoch", json!(["browser"]));
    fs::write(dir.join("state/control.json"), r#"{"state":"running"}"#).unwrap();
    let mut agent = Client::start(&dir);
    let (error, text) = agent.call("list_pages", json!({}));
    assert!(
        error && text.contains("control_offline") && !text.contains("owner stopped"),
        "{text}"
    );
    let (error, text) = agent.call("new_page", json!({"url":"https://example.org/"}));
    assert!(
        error && text.contains("control_offline") && text.contains("No input sent"),
        "{text}"
    );
}

#[test]
fn unreadable_control_state_blocks_input_without_claiming_a_stop() {
    let dir = root("mcp-corrupt", json!(["browser"]));
    fs::write(dir.join("state/control.json"), "{not json").unwrap();
    let mut agent = Client::start(&dir);
    let (error, text) = agent.call("list_pages", json!({}));
    assert!(
        error && text.contains("control_offline") && !text.contains("owner stopped"),
        "{text}"
    );
    let (error, text) = agent.call("new_page", json!({"url":"https://example.org/"}));
    assert!(
        error && text.contains("control_offline") && text.contains("No input sent"),
        "{text}"
    );
}

fn base64(text: &str) -> Vec<u8> {
    let value = |c: u8| match c {
        b'A'..=b'Z' => c - b'A',
        b'a'..=b'z' => c - b'a' + 26,
        b'0'..=b'9' => c - b'0' + 52,
        b'+' => 62,
        _ => 63,
    };
    let bits: Vec<u8> = text.bytes().filter(|&c| c != b'=').map(value).collect();
    bits.chunks(4)
        .flat_map(|q| {
            let n = q
                .iter()
                .enumerate()
                .fold(0u32, |n, (i, &v)| n | (v as u32) << (18 - 6 * i));
            n.to_be_bytes()[1..q.len()].to_vec()
        })
        .collect()
}

#[test]
fn extension_id_comes_from_the_shipped_key() {
    let manifest: Value = serde_json::from_str(include_str!("../extension/manifest.json")).unwrap();
    let digest = Sha256::digest(base64(manifest["key"].as_str().unwrap()));
    let id: String = digest[..16]
        .iter()
        .flat_map(|b| [(b'a' + (b >> 4)) as char, (b'a' + (b & 15)) as char])
        .collect();
    assert_eq!(id, "igjgglpigbclamfdcgbncbjiifojkbho");
    assert!(include_str!("../src/setup.rs").contains(&id));
}

/// The audited client label for one MCP process started without --client.
fn audited_client(tag: &str, reported: &str, env: &[(&str, &str)]) -> String {
    let dir = root(&format!("label-{tag}"), json!(["browser"]));
    fs::write(
        dir.join("state/control.json"),
        json!({"state": "stopped", "changed_ms": 1, "by": "popup"}).to_string(),
    )
    .unwrap();
    let mut command = Command::new(env!("CARGO_BIN_EXE_keebzy"));
    command
        .args(["mcp", "--root"])
        .arg(&dir)
        .env_remove("T3CODE_THREAD_ID")
        .env_remove("KEEBZY_CLIENT")
        .envs(env.iter().copied())
        .stdin(Stdio::piped())
        .stdout(Stdio::piped());
    let mut child = command.spawn().unwrap();
    let mut client = Client {
        input: child.stdin.take().unwrap(),
        output: BufReader::new(child.stdout.take().unwrap()),
        child,
        next: 0,
    };
    client.request(
        "initialize",
        json!({"protocolVersion": "2025-06-18", "capabilities": {},
            "clientInfo": {"name": reported, "version": "1"}}),
    );
    let (error, text) = client.call("resume_control", json!({}));
    assert!(!error, "{text}");
    drop(client);
    let db = rusqlite::Connection::open(dir.join("state/audit.sqlite")).unwrap();
    db.query_row(
        "SELECT client FROM events WHERE event='resume_control'",
        [],
        |r| r.get(0),
    )
    .unwrap()
}

#[test]
fn known_clients_are_shown_by_their_product_names() {
    assert_eq!(audited_client("codex", "codex-mcp-client", &[]), "Codex");
    assert_eq!(audited_client("claude", "claude-code", &[]), "Claude Code");
    assert_eq!(audited_client("cursor", "cursor-vscode", &[]), "Cursor");
    assert_eq!(
        audited_client("vscode", "Visual Studio Code", &[]),
        "VS Code"
    );
    assert_eq!(audited_client("other", "my-agent", &[]), "my-agent");
    assert_eq!(
        audited_client("t3", "claude-code", &[("T3CODE_THREAD_ID", "thread")]),
        "T3 Code"
    );
    assert_eq!(
        audited_client("named", "claude-code", &[("KEEBZY_CLIENT", "Night shift")]),
        "Night shift"
    );
}
