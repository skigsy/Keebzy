// Build once. Installation writes the exact reviewed helper embedded in the CLI.
use std::{env, path::PathBuf, process::Command};
fn main() {
    let resources = [
        ("assets/fonts/Inter-Regular.ttf", "Inter-Regular.ttf"),
        ("assets/fonts/Inter-SemiBold.ttf", "Inter-SemiBold.ttf"),
        ("extension/keebzy-wordmark.png", "KeebzyWordmark.png"),
        ("extension/solid.png", "KeebzyOrb.png"),
    ];
    for file in [
        "src/Desktop.cs",
        "src/Overlay.cs",
        "src/SetupWizard.cs",
        "src/Fonts.cs",
        "src/Protection.cs",
        "src/Drift.cs",
        "src/ModePolicy.cs",
        "src/Reviews.cs",
    ]
    .into_iter()
    .chain(resources.iter().map(|r| r.0))
    {
        println!("cargo:rerun-if-changed={file}");
    }
    let exe = PathBuf::from(env::var_os("OUT_DIR").unwrap()).join("KeebzyDesktop.exe");
    if env::var("TARGET").unwrap() != "x86_64-pc-windows-msvc" {
        std::fs::write(exe, []).unwrap();
        return;
    }
    let root = PathBuf::from(env::var_os("CARGO_MANIFEST_DIR").unwrap());
    let dir = PathBuf::from(env::var_os("SystemRoot").unwrap())
        .join(r"Microsoft.NET\Framework64\v4.0.30319");
    let icon = windows_icon(&root, exe.parent().unwrap());
    println!("cargo:rerun-if-env-changed=KEEBZY_RELEASE_CSC");
    let mut compiler = if let Some(csc) = env::var_os("KEEBZY_RELEASE_CSC") {
        println!("cargo:rerun-if-changed={}", PathBuf::from(&csc).display());
        let mut command = Command::new(csc);
        command.args(["/deterministic+", "/codepage:65001"]);
        command
    } else {
        Command::new(dir.join("csc.exe"))
    };
    compiler.arg(format!("/win32icon:{}", icon.display()));
    compiler.args([
        "/nologo",
        "/target:winexe",
        "/optimize+",
        "/platform:x64",
        "/r:System.Drawing.dll",
        "/r:System.Windows.Forms.dll",
        "/r:System.Web.Extensions.dll",
    ]);
    if env::var_os("CARGO_FEATURE_TEST_HARNESS").is_some() {
        assert_ne!(
            env::var("PROFILE").unwrap(),
            "release",
            "Fixture approvals are forbidden in release builds"
        );
        compiler.arg("/define:KEEBZY_FIXTURE");
    }
    for dll in [
        "UIAutomationClient.dll",
        "UIAutomationTypes.dll",
        "WindowsBase.dll",
    ] {
        compiler.arg(format!("/r:{}", dir.join("WPF").join(dll).display()));
    }
    for (file, name) in resources {
        compiler.arg(format!("/resource:{},{name}", root.join(file).display()));
    }
    let status = compiler
        .arg(format!("/out:{}", exe.display()))
        .arg(root.join("src").join("Drift.cs"))
        .arg(root.join("src").join("ModePolicy.cs"))
        .arg(root.join("src").join("Reviews.cs"))
        .arg(root.join("src").join("Protection.cs"))
        .arg(root.join("src").join("Desktop.cs"))
        .arg(root.join("src").join("Overlay.cs"))
        .arg(root.join("src").join("SetupWizard.cs"))
        .arg(root.join("src").join("Fonts.cs"))
        .status()
        .expect("Windows .NET Framework 4 compiler");
    assert!(status.success(), "Could not compile desktop helper");
}

// Wrap the exact extension PNG as an ICO image. Windows Explorer, the CLI,
// setup and the helper then use the same pixels as the website and tray.
fn windows_icon(root: &std::path::Path, out: &std::path::Path) -> PathBuf {
    let png = std::fs::read(root.join("extension/solid.png")).unwrap();
    assert_eq!(&png[..8], b"\x89PNG\r\n\x1a\n");
    let dimension = u32::from_be_bytes(png[16..20].try_into().unwrap());
    assert!((16..=256).contains(&dimension) && png[16..20] == png[20..24]);
    let size = dimension as u8;
    let mut bytes = vec![0, 0, 1, 0, 1, 0, size, size, 0, 0, 1, 0, 32, 0];
    bytes.extend((png.len() as u32).to_le_bytes());
    bytes.extend(22u32.to_le_bytes());
    bytes.extend(png);
    let icon = out.join("orb.ico");
    std::fs::write(&icon, bytes).unwrap();
    std::fs::write(out.join("orb.rc"), "1 ICON \"orb.ico\"\n").unwrap();
    let kits =
        PathBuf::from(env::var_os("ProgramFiles(x86)").unwrap()).join(r"Windows Kits\10\bin");
    let rc = std::fs::read_dir(kits)
        .into_iter()
        .flatten()
        .flatten()
        .map(|e| e.path().join(r"x64\rc.exe"))
        .filter(|p| p.is_file())
        .max()
        .unwrap_or_else(|| "rc.exe".into());
    assert!(Command::new(rc)
        .current_dir(out)
        .args(["/nologo", "/fo", "orb.res", "orb.rc"])
        .status()
        .expect("Windows SDK resource compiler")
        .success());
    println!(
        "cargo:rustc-link-arg-bin=keebzy={}",
        out.join("orb.res").display()
    );
    icon
}
