#![cfg(unix)]
use std::{fs, os::unix::fs::PermissionsExt, process::Command};
#[test]
fn private_chrome_host_lifecycle() {
    let dir = std::path::PathBuf::from(env!("CARGO_TARGET_TMPDIR"))
        .join(format!("home {}", std::process::id()));
    let root = dir.join("install");
    let host = dir
        .join(if cfg!(target_os = "macos") {
            "Library/Application Support/Google/Chrome"
        } else {
            ".config/google-chrome"
        })
        .join("NativeMessagingHosts/keebzy.json");
    let exe = root.join("keebzy");
    let run = |installed: bool, args: &[&str]| {
        let result = Command::new(if installed {
            exe.as_path()
        } else {
            std::path::Path::new(env!("CARGO_BIN_EXE_keebzy"))
        })
        .env("HOME", &dir)
        .env_remove("XDG_CONFIG_HOME")
        .env_remove("CHROME_CONFIG_HOME")
        .args(args)
        .arg("--root")
        .arg(&root)
        .arg("--json")
        .output()
        .unwrap();
        assert!(
            result.status.success(),
            "{:?}: {}",
            args,
            String::from_utf8_lossy(&result.stderr)
        );
    };
    run(false, &["install", "browser"]);
    assert_eq!(fs::read_link(&host).unwrap(), root.join("host.json"));
    for path in [&root, &root.join("state"), &exe] {
        assert_eq!(path.metadata().unwrap().permissions().mode() & 0o777, 0o700);
    }
    run(true, &["verify"]);
    fs::remove_file(&host).unwrap();
    run(false, &["upgrade"]);
    assert_eq!(fs::read_link(&host).unwrap(), root.join("host.json"));
    run(true, &["verify"]);
    fs::remove_file(&host).unwrap();
    fs::write(&host, b"foreign").unwrap();
    run(true, &["remove"]);
    assert!(!root.exists());
    assert_eq!(fs::read(&host).unwrap(), b"foreign");
    fs::remove_dir_all(dir).unwrap();
}
