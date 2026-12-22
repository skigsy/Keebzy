use serde_json::Value;
use std::{
    fs,
    path::Path,
    process::Command,
    time::{SystemTime, UNIX_EPOCH},
};

fn run_keebzy(root: &Path, args: &[&str]) -> std::process::Output {
    Command::new(env!("CARGO_BIN_EXE_keebzy"))
        .args(args)
        .arg("--root")
        .arg(root)
        .output()
        .expect("spawn keebzy")
}

#[test]
fn cli_mode_and_settings_commands_work_end_to_end() {
    let stamp = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap()
        .as_nanos();
    let root = std::env::temp_dir().join(format!("keebzy-cli-mode-{stamp}"));
    fs::create_dir_all(root.join("state/colors")).unwrap();
    fs::write(
        root.join("keebzy.json"),
        r#"{"schema":1,"mode":"desktop","profile":"custom","routes":["desktop"],"yield_to":"off"}"#,
    )
    .unwrap();

    let show = run_keebzy(&root, &["mode", "--json"]);
    assert!(
        show.status.success(),
        "stderr: {}",
        String::from_utf8_lossy(&show.stderr)
    );
    let initial: Value = serde_json::from_slice(&show.stdout).unwrap();
    assert_eq!(initial["mode"], "copilot");
    assert_eq!(initial["source"], "default");

    let set_auto = run_keebzy(&root, &["mode", "set", "autopilot", "default", "--json"]);
    assert!(
        set_auto.status.success(),
        "stderr: {}",
        String::from_utf8_lossy(&set_auto.stderr)
    );
    let updated: Value = serde_json::from_slice(&set_auto.stdout).unwrap();
    assert_eq!(updated["mode"], "autopilot");
    assert_eq!(updated["source"], "default");

    let human = run_keebzy(&root, &["mode", "show"]);
    assert!(human.status.success());
    assert!(String::from_utf8_lossy(&human.stdout).contains("Mode: autopilot (source: default"));

    let set_min = run_keebzy(&root, &["settings", "set", "minimal", "true", "--json"]);
    assert!(set_min.status.success());
    let min_val: Value = serde_json::from_slice(&set_min.stdout).unwrap();
    assert_eq!(min_val["settings"]["minimal"], true);

    let key = "b".repeat(64);
    fs::write(
        root.join(format!("state/colors/{key}.json")),
        r#"{"auto":"blue","chosen":null,"updated_ms":1}"#,
    )
    .unwrap();
    let badge = run_keebzy(&root, &["settings", "badge", &key, "green", "--json"]);
    assert!(badge.status.success());
    let badge_val: Value = serde_json::from_slice(&badge.stdout).unwrap();
    assert_eq!(badge_val["badge"], "green");

    let shuffle = run_keebzy(&root, &["settings", "shuffle", "--json"]);
    assert!(shuffle.status.success());

    let bad = run_keebzy(&root, &["mode", "set", "bogus"]);
    assert!(!bad.status.success());

    let audit = fs::read_to_string(root.join("state/owner-audit.jsonl")).unwrap();
    assert_eq!(audit.lines().count(), 4);

    let _ = fs::remove_dir_all(&root);
}
