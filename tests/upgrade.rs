use serde_json::Value;
use std::{
    fs,
    path::{Path, PathBuf},
    process::Command,
    time::{Duration, Instant},
};

fn cli() -> Command {
    Command::new(env!("CARGO_BIN_EXE_keebzy"))
}

fn json(mut cmd: Command) -> Value {
    let output = cmd.output().unwrap();
    assert!(
        output.status.success(),
        "stderr: {}",
        String::from_utf8_lossy(&output.stderr)
    );
    serde_json::from_slice(&output.stdout).unwrap()
}

fn work(name: &str) -> PathBuf {
    let dir =
        PathBuf::from(env!("CARGO_TARGET_TMPDIR")).join(format!("{name}-{}", std::process::id()));
    let _ = fs::remove_dir_all(&dir);
    fs::create_dir_all(&dir).unwrap();
    dir
}

struct Installed {
    root: PathBuf,
    #[cfg_attr(unix, allow(dead_code))]
    host: String,
}
impl Drop for Installed {
    fn drop(&mut self) {
        let _ = cli()
            .args(["remove", "--root"])
            .arg(&self.root)
            .arg("--json")
            .output();
        #[cfg(windows)]
        let _ = Command::new("reg")
            .args([
                "delete",
                &format!(
                    "HKCU\\Software\\Google\\Chrome\\NativeMessagingHosts\\{}",
                    self.host
                ),
                "/f",
            ])
            .output();
    }
}

#[test]
fn upgrade_preserves_state_and_repairs_configuration() {
    let dir = work("upgrade");
    let root = dir.join("install");
    let host = format!("keebzy_test_upgrade_{}", std::process::id());
    let _installed = Installed {
        root: root.clone(),
        host: host.clone(),
    };
    let done = json({
        let mut cmd = cli();
        cmd.args(["install", "browser", "--profile", "managed", "--root"])
            .arg(&root)
            .args(["--host-name", &host, "--json"]);
        cmd
    });
    assert_eq!(done["installed"], true);
    let pairing = r#"{"profile":"0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef","paired_ms":123}"#;
    let control = r#"{"state":"stopped","changed_ms":4242,"by":"popup"}"#;
    fs::write(root.join("state/pairing.json"), pairing).unwrap();
    fs::write(root.join("state/control.json"), control).unwrap();
    fs::write(root.join("state/keep.txt"), "preserved").unwrap();
    json({
        let mut cmd = cli();
        cmd.args(["config", "set", "blocked-sites", "blocked.test", "--root"])
            .arg(&root)
            .arg("--json");
        cmd
    });
    let receipt_before: Value =
        serde_json::from_slice(&fs::read(root.join("receipt.json")).unwrap()).unwrap();

    let upgraded = json({
        let mut cmd = Command::new(root.join(format!("keebzy{}", std::env::consts::EXE_SUFFIX)));
        cmd.args(["upgrade", "--root"])
            .arg(&root)
            .args(["--yield-to", "muse", "--json"]);
        cmd
    });
    assert_eq!(upgraded["upgraded"], true);
    assert_eq!(upgraded["version"], env!("CARGO_PKG_VERSION"));
    assert_eq!(upgraded["yield_to"], "muse");
    assert_eq!(
        fs::read_to_string(root.join("state/pairing.json")).unwrap(),
        pairing
    );
    assert_eq!(
        fs::read_to_string(root.join("state/control.json")).unwrap(),
        control
    );
    assert_eq!(
        fs::read_to_string(root.join("state/keep.txt")).unwrap(),
        "preserved"
    );
    let config: Value =
        serde_json::from_slice(&fs::read(root.join("keebzy.json")).unwrap()).unwrap();
    assert_eq!(config["yield_to"], "muse");
    assert_eq!(config["profile"], "managed");
    let extension: Value =
        serde_json::from_slice(&fs::read(root.join("extension/config.json")).unwrap()).unwrap();
    assert_eq!(
        extension["blocked_sites"],
        serde_json::json!(["blocked.test"])
    );
    assert_eq!(config["routes"], serde_json::json!(["browser"]));
    let receipt_after: Value =
        serde_json::from_slice(&fs::read(root.join("receipt.json")).unwrap()).unwrap();
    assert_eq!(receipt_before["host"], receipt_after["host"]);
    assert!(receipt_after["files"].as_array().unwrap().len() > 6);
    // The staged executable is moved into place after this process exits.
    let staged = |root: &Path| -> Vec<_> {
        fs::read_dir(root)
            .unwrap()
            .filter_map(|e| e.ok())
            .map(|e| e.file_name().to_string_lossy().into_owned())
            .filter(|name| name.starts_with("keebzy.new-"))
            .collect()
    };
    let deadline = Instant::now() + Duration::from_secs(8);
    while !staged(&root).is_empty() && Instant::now() < deadline {
        std::thread::sleep(Duration::from_millis(150));
    }
    assert!(
        staged(&root).is_empty(),
        "staged executable was not moved into place"
    );
    // Explicit Muse mode requires a readable log, even when no session is active.
    // Exercise both states without consulting the developer's installed apps.
    let local = dir.join("local-app-data");
    let verify = || {
        let mut cmd = Command::new(root.join(format!("keebzy{}", std::env::consts::EXE_SUFFIX)));
        cmd.env("LOCALAPPDATA", &local)
            .args(["verify", "--root"])
            .arg(&root)
            .arg("--json");
        cmd
    };
    let missing = verify().output().unwrap();
    assert!(!missing.status.success());
    let report: Value = serde_json::from_slice(&missing.stdout).unwrap();
    assert_eq!(report["status"]["peer"], "peer_unavailable");

    let logs = local.join("Packages/Facebook.Muse_8xx8rvfyw5nnt/LocalState/logs");
    fs::create_dir_all(&logs).unwrap();
    fs::write(logs.join("debug.jsonl"), b"").unwrap();
    let verified = json(verify());
    assert_eq!(verified["status"]["browser_connected"], false);
    assert_eq!(
        verified["checks"]
            .as_array()
            .unwrap()
            .iter()
            .find(|c| c["name"] == "extension_version")
            .unwrap()["ok"],
        true
    );

    let off = json({
        let mut cmd = cli();
        cmd.args(["config", "set", "yield-to", "off", "--root"])
            .arg(&root)
            .arg("--json");
        cmd
    });
    assert_eq!(off["updated"], true);
    assert_eq!(off["value"], "off");
    let protected = json({
        let mut cmd = cli();
        cmd.args([
            "config",
            "set",
            "protected-apps",
            "1password, bitwarden",
            "--root",
        ])
        .arg(&root)
        .arg("--json");
        cmd
    });
    assert_eq!(
        protected["value"],
        serde_json::json!(["1password", "bitwarden"])
    );
    let sites = json({
        let mut cmd = cli();
        cmd.args([
            "config",
            "set",
            "blocked-sites",
            "Example.com,ads.example",
            "--root",
        ])
        .arg(&root)
        .arg("--json");
        cmd
    });
    assert_eq!(
        sites["value"],
        serde_json::json!(["example.com", "ads.example"])
    );
    let extension: Value =
        serde_json::from_slice(&fs::read(root.join("extension/config.json")).unwrap()).unwrap();
    assert_eq!(
        extension["blocked_sites"],
        serde_json::json!(["example.com", "ads.example"])
    );
    assert!(extension.get("approvalTimeoutMs").is_none());
    let shown = json({
        let mut cmd = cli();
        cmd.args(["config", "--root"]).arg(&root).arg("--json");
        cmd
    });
    assert_eq!(shown["yield_to"], "off");
    assert_eq!(
        shown["protected_apps"],
        serde_json::json!(["1password", "bitwarden"])
    );
    assert_eq!(
        shown["blocked_sites"],
        serde_json::json!(["example.com", "ads.example"])
    );
    // Include older, malformed and untrusted rows. The diagnostic must not
    // echo arbitrary database keys or mix in successful or expired calls.
    let audit = root.join("state/audit.sqlite");
    {
        let db = rusqlite::Connection::open(&audit).unwrap();
        db.execute_batch(
            "CREATE TABLE IF NOT EXISTS events(ms INTEGER NOT NULL,process TEXT NOT NULL,
            client TEXT NOT NULL,event TEXT NOT NULL,outcome TEXT NOT NULL);",
        )
        .unwrap();
        for (days, value) in [
            (0, r#"{"success":false,"failure_category":"timeout"}"#),
            (1, r#"{"success":false,"failure_category":"timeout"}"#),
            (8, r#"{"success":false,"failure_category":"busy"}"#),
            (0, r#"{"success":true,"failure_category":"busy"}"#),
            (0, r#"{"success":false}"#),
            (0, r#"{"success":false,"failure_category":"PRIVATE_KEY"}"#),
            (0, "PRIVATE_INVALID_JSON"),
        ] {
            db.execute("INSERT INTO events VALUES((unixepoch()-?1*86400)*1000,'metrics','PRIVATE_CLIENT','selection',?2)",
                rusqlite::params![days,value]).unwrap();
        }
    }
    let doctor = json({
        let mut cmd = cli();
        cmd.args(["doctor", "--root"]).arg(&root).arg("--json");
        cmd
    });
    assert_eq!(doctor["ok"], true, "{doctor}");
    assert_eq!(doctor["state_writable"], true);
    assert_eq!(
        doctor["host_failures_7d"],
        serde_json::json!({"timeout":2,"uncategorized":1})
    );
    assert!(!doctor.to_string().contains("PRIVATE_"));
    // Removing the installed copy still works after an in-place upgrade.
    let receipt_after_upgrade: Value =
        serde_json::from_slice(&fs::read(root.join("receipt.json")).unwrap()).unwrap();
    assert!(receipt_after_upgrade["files"].as_array().unwrap().len() > 6);
}

#[test]
fn client_adapters_back_up_and_reverse_their_edits() {
    let dir = work("clients");
    let root = dir.join("install");
    let host = format!("keebzy_test_clients_{}", std::process::id());
    let _installed = Installed {
        root: root.clone(),
        host: host.clone(),
    };
    json({
        let mut cmd = cli();
        cmd.args(["install", "browser", "--root"]).arg(&root).args([
            "--host-name",
            &host,
            "--json",
        ]);
        cmd
    });
    let config = dir.join("mcp.json");
    fs::write(
        &config,
        "{\n  \"theme\": \"dark\",\n  \"mcpServers\": {\"other\": {\"command\": \"x\"}}\n}\n",
    )
    .unwrap();
    let connected = json({
        let mut cmd = cli();
        cmd.args(["connect", "cursor", "--config"])
            .arg(&config)
            .arg("--root")
            .arg(&root)
            .arg("--json");
        cmd
    });
    assert_eq!(connected["connected"], true);
    assert_eq!(connected["verified"], true);
    let saved: Value = serde_json::from_slice(&fs::read(&config).unwrap()).unwrap();
    assert_eq!(saved["theme"], "dark");
    assert_eq!(saved["mcpServers"]["other"]["command"], "x");
    assert_eq!(
        saved["mcpServers"]["keebzy"]["args"],
        serde_json::json!(["mcp"])
    );
    assert_eq!(
        saved["mcpServers"]["keebzy"]["command"],
        root.join(format!("keebzy{}", std::env::consts::EXE_SUFFIX))
            .display()
            .to_string()
    );
    assert!(dir.join("mcp.json.keebzy.bak").exists());
    let disconnected = json({
        let mut cmd = cli();
        cmd.args(["disconnect", "cursor", "--config"])
            .arg(&config)
            .arg("--json");
        cmd
    });
    assert_eq!(disconnected["disconnected"], true);
    let restored: Value = serde_json::from_slice(&fs::read(&config).unwrap()).unwrap();
    assert!(restored["mcpServers"].get("keebzy").is_none());
    assert_eq!(restored["mcpServers"]["other"]["command"], "x");

    let vscode = dir.join("vscode-mcp.json");
    fs::write(&vscode, "{}\n").unwrap();
    json({
        let mut cmd = cli();
        cmd.args(["connect", "vscode", "--config"])
            .arg(&vscode)
            .arg("--root")
            .arg(&root)
            .arg("--json");
        cmd
    });
    let saved: Value = serde_json::from_slice(&fs::read(&vscode).unwrap()).unwrap();
    assert_eq!(saved["servers"]["keebzy"]["type"], "stdio");

    let codex = dir.join("config.toml");
    fs::write(&codex, "model = \"test\"\n").unwrap();
    json({
        let mut cmd = cli();
        cmd.args(["connect", "codex", "--config"])
            .arg(&codex)
            .arg("--root")
            .arg(&root)
            .arg("--json");
        cmd
    });
    let text = fs::read_to_string(&codex).unwrap();
    assert!(text.starts_with("model = \"test\""));
    assert!(text.contains("[mcp_servers.keebzy]"));
    json({
        let mut cmd = cli();
        cmd.args(["disconnect", "codex", "--config"])
            .arg(&codex)
            .arg("--json");
        cmd
    });
    assert_eq!(fs::read_to_string(&codex).unwrap(), "model = \"test\"\n");

    let home = dir.join("home");
    fs::create_dir_all(home.join(".claude")).unwrap();
    let settings = home.join(".claude/settings.json");
    fs::write(&settings, "{\"permissions\":{\"allow\":[\"Read\"]}}\n").unwrap();
    let claude_config = dir.join("claude.json");
    fs::write(&claude_config, "{}\n").unwrap();
    let result = json({
        let mut cmd = cli();
        cmd.args(["connect", "claude-code", "--config"])
            .arg(&claude_config)
            .arg("--root")
            .arg(&root)
            .arg("--allow")
            .arg("--json");
        cmd.env("HOME", &home)
            .env("USERPROFILE", &home)
            .env("APPDATA", &home);
        cmd
    });
    assert_eq!(result["permissions"]["allowed"], true);
    let settings: Value = serde_json::from_slice(&fs::read(&settings).unwrap()).unwrap();
    assert_eq!(
        settings["permissions"]["allow"],
        serde_json::json!(["Read", "mcp__keebzy"])
    );
}

#[cfg(windows)]
#[test]
fn desktop_preserves_receipt_during_repeated_upgrades() {
    let dir = work("desktop-lifecycle");
    let root = dir.join("install");
    let invoke = |args: &[&str]| {
        let mut cmd = cli();
        cmd.args(args).arg("--root").arg(&root).arg("--json");
        json(cmd)
    };
    invoke(&["install", "desktop"]);
    let original = fs::read(root.join("KeebzyDesktop.exe")).unwrap();
    invoke(&["config", "set", "protected-apps", "Example.EXE"]);
    assert_eq!(
        invoke(&["config"])["protected_apps"],
        serde_json::json!(["example"])
    );
    for _ in 0..2 {
        assert_eq!(invoke(&["upgrade"])["upgraded"], true);
        assert_eq!(fs::read(root.join("KeebzyDesktop.exe")).unwrap(), original);
    }
    assert_eq!(invoke(&["remove"])["removed"], true);
    assert!(!root.exists());
}
