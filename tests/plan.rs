use serde_json::Value;
use std::io::Write;
use std::process::{Command, Stdio};

fn cli() -> Command {
    Command::new(env!("CARGO_BIN_EXE_keebzy"))
}

fn plan(mode: &str) -> Value {
    let result = cli().args(["plan", mode, "--json"]).output().unwrap();
    assert!(result.status.success());
    serde_json::from_slice(&result.stdout).unwrap()
}

#[test]
fn peer_observation_defaults_to_auto_and_accepts_overrides() {
    assert_eq!(plan("both")["yield_to"], "auto");
    for mode in ["muse", "off", "auto"] {
        let output = cli()
            .args(["plan", "both", "--yield-to", mode, "--json"])
            .output()
            .unwrap();
        assert!(output.status.success());
        assert_eq!(
            serde_json::from_slice::<Value>(&output.stdout).unwrap()["yield_to"],
            mode
        );
    }
    for action in ["plan", "install"] {
        assert!(!cli()
            .args([action, "browser", "--yield-to", "unknown"])
            .output()
            .unwrap()
            .status
            .success());
    }
}

#[test]
fn requested_capabilities_only() {
    for (mode, browser, desktop) in [
        ("browser", true, false),
        ("desktop", false, true),
        ("both", true, true),
    ] {
        let p = plan(mode);
        assert_eq!(p["schema"], 2);
        assert_eq!(p["mode"], mode);
        assert_eq!(
            (p["browser"] == true, p["desktop"] == true),
            (browser, desktop)
        );
        assert_eq!(p["handoff"] == true, browser && desktop);
        assert_eq!(p["adapters"]["client"], "generic");
        assert_eq!(p["adapters"]["browser"] == "chrome", browser);
    }
}

#[test]
fn missing_adapters_are_named() {
    let names = |p: &Value| -> Vec<String> {
        p["missing"]
            .as_array()
            .unwrap()
            .iter()
            .map(|m| m.as_str().unwrap().to_owned())
            .collect()
    };
    let desktop = plan("desktop");
    let both = plan("both");
    for target in [desktop, both] {
        assert_eq!(target["installable"], names(&target).is_empty());
        if cfg!(all(windows, target_arch = "x86_64")) {
            assert_eq!(target["installable"], true, "{target}");
        } else if !target["installable"].as_bool().unwrap() {
            assert!(names(&target).contains(&"desktop-driver".to_owned()));
        }
    }
    let browser = plan("browser");
    if cfg!(any(windows, target_os = "linux", target_os = "macos")) {
        assert_eq!(browser["installable"], true);
        assert!(names(&browser).is_empty());
    } else {
        assert_eq!(browser["installable"], false);
        assert_eq!(
            names(&browser),
            [format!("browser-registration:{}", std::env::consts::OS)]
        );
    }
}

#[test]
fn no_implicit_expansion_or_install() {
    for args in [
        vec!["plan", "--json"],
        vec!["plan", "all"],
        vec!["plan", "browser", "desktop"],
        vec!["install", "all"],
        vec!["install", "browser", "desktop"],
        vec!["install"],
        vec!["plan"],
    ] {
        let mut cmd = cli();
        cmd.args(&args);
        if args[0] == "install" {
            // Guard the default installation even if argument validation regresses.
            cmd.args(["--root", "invalid-relative-root"]);
        }
        let output = cmd.stdin(Stdio::null()).output().unwrap();
        if args == ["install", "all"] {
            assert!(String::from_utf8_lossy(&output.stderr).contains("Choose browser"));
        }
        assert!(!output.status.success());
        assert!(output.stdout.is_empty());
    }
}

#[test]
fn guided_and_explicit_choices_match() {
    for (choice, mode) in [("1", "browser"), ("2", "desktop"), ("3", "both")] {
        let mut wizard = cli()
            .arg("plan")
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::null())
            .spawn()
            .unwrap();
        writeln!(wizard.stdin.take().unwrap(), "{choice}").unwrap();
        let result = wizard.wait_with_output().unwrap();
        assert!(result.status.success());
        assert_eq!(
            result.stdout,
            cli().args(["plan", mode]).output().unwrap().stdout
        );
    }
}

#[test]
fn setup_profiles_do_not_expand_scope() {
    for (profile, mode) in [("standard", "browser"), ("advanced", "both")] {
        let output = cli()
            .args(["plan", "--profile", profile, "--json"])
            .output()
            .unwrap();
        assert!(output.status.success());
        let result: Value = serde_json::from_slice(&output.stdout).unwrap();
        assert_eq!(result["profile"], profile);
        assert_eq!(result["mode"], mode);
    }
    for args in [
        vec!["--profile", "managed"],
        vec!["--profile", "unknown"],
        vec!["desktop", "--profile", "advanced"],
        vec!["both", "--profile", "standard"],
    ] {
        assert!(!cli()
            .arg("plan")
            .args(args)
            .arg("--json")
            .output()
            .unwrap()
            .status
            .success());
    }
}
