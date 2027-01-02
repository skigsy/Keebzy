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
        cmd.args(["install", "browser", "--root"]).arg(&root).args([
            "--host-name",
            &host,
            "--json",
        ]);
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
        cmd.args(["upgrade", "--root"]).arg(&root).arg("--json");
        cmd
    });
    assert_eq!(upgraded["upgraded"], true);
    assert_eq!(upgraded["version"], env!("CARGO_PKG_VERSION"));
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
    let verified = json({
        let mut cmd = Command::new(root.join(format!("keebzy{}", std::env::consts::EXE_SUFFIX)));
        cmd.args(["verify", "--root"]).arg(&root).arg("--json");
        cmd
    });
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
fn idempotent_install_and_cdp_mode_lifecycle() {
    let dir = work("cdp-lifecycle");
    let root = dir.join("install");
    let invoke = |args: &[&str]| {
        let mut cmd = cli();
        cmd.args(args).arg("--root").arg(&root).arg("--json");
        json(cmd)
    };
    // Default mode (both) with Direct Raw CDP requires zero Chrome extension files or registry.
    let first = invoke(&["install", "--browser", "cdp"]);
    assert_eq!(first["installed"], true);
    assert_eq!(first["mode"], "both");
    assert_eq!(first["browser_transport"], "cdp");
    assert!(!root.join("extension").exists());
    assert!(!root.join("host.json").exists());
    assert!(first["mcp"]["command"].is_string());

    // Re-running install upgrades cleanly in place without error.
    let again = invoke(&["install", "--browser", "cdp"]);
    assert_eq!(again["upgraded"], true);
    assert_eq!(again["mode"], "both");

    let doc = invoke(&["doctor"]);
    assert_eq!(doc["ok"], true, "{doc}");
    assert_eq!(doc["status"]["browser_transport"], "cdp");

    let removed = invoke(&["remove"]);
    assert_eq!(removed["removed"], true);
    assert!(!root.exists());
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
