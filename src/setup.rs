//! Native desktop, Chrome and the generic MCP client
//! adapter. Every change is recorded in receipt.json and undone by remove.
use crate::{
    desktop, mcp, plan,
    state::{self, Root},
};
use serde_json::{json, Value};
use std::{
    fs,
    io::{self, Write},
    path::{Path, PathBuf},
    process::{Command, Stdio},
};

pub const EXE: &str = if cfg!(windows) {
    "keebzy.exe"
} else {
    "keebzy"
};
pub const EXTENSION_ID: &str = "igjgglpigbclamfdcgbncbjiifojkbho";
pub const DEFAULT_HOST: &str = "keebzy";
const DESKTOP_TOOLS: &[&str] = &[
    "list_windows",
    "get_window_state",
    "desktop_action",
    "desktop_fill",
    "clipboard_write",
    "focus_window",
    "desktop_handoff",
];

pub const EXTENSION: &[(&str, &[u8])] = &[
    ("owner.css", include_bytes!("../extension/owner.css")),
    ("idle.png", include_bytes!("../extension/idle.png")),
    ("solid.png", include_bytes!("../extension/solid.png")),
    ("review.png", include_bytes!("../extension/review.png")),
    ("paused.png", include_bytes!("../extension/paused.png")),
    (
        "manifest.json",
        include_bytes!("../extension/manifest.json"),
    ),
    ("worker.js", include_bytes!("../extension/worker.js")),
    ("popup.html", include_bytes!("../extension/popup.html")),
    ("popup.js", include_bytes!("../extension/popup.js")),
    ("approve.html", include_bytes!("../extension/approve.html")),
    ("approve.js", include_bytes!("../extension/approve.js")),
    ("inter.woff2", include_bytes!("../extension/inter.woff2")),
    (
        "inter-OFL.txt",
        include_bytes!("../extension/inter-OFL.txt"),
    ),
    (
        "keebzy-wordmark.svg",
        include_bytes!("../extension/keebzy-wordmark.svg"),
    ),
    (
        "keebzy-wordmark.png",
        include_bytes!("../extension/keebzy-wordmark.png"),
    ),
];

pub struct Options {
    pub profile: String,
    pub yield_to: String,
    pub root: Option<PathBuf>,
    pub host: String,
    pub label: Option<String>,
}

#[derive(Default)]
struct Receipt {
    host: String,
    root_created: bool,
    dirs: Vec<String>,
    files: Vec<String>,
    registry: Option<String>,
}

impl Receipt {
    fn bytes(&self) -> io::Result<Vec<u8>> {
        let body = json!({"schema": 1, "host": self.host, "root_created": self.root_created,
            "dirs": self.dirs, "files": self.files, "registry": self.registry});
        Ok(serde_json::to_vec_pretty(&body)?)
    }
    fn save(&self, root: &Path) -> io::Result<()> {
        state::write_atomic(&root.join("receipt.json"), &self.bytes()?)
    }

    fn load(root: &Path) -> io::Result<Self> {
        let mut v: Value = serde_json::from_slice(&fs::read(root.join("receipt.json"))?)?;
        let invalid =
            || io::Error::new(io::ErrorKind::InvalidData, "Invalid Keebzy removal receipt");
        if v["schema"] != 1 {
            return Err(invalid());
        }
        let done = Receipt {
            host: v["host"].as_str().ok_or_else(invalid)?.to_owned(),
            root_created: v["root_created"].as_bool().ok_or_else(invalid)?,
            dirs: serde_json::from_value(v["dirs"].take())?,
            files: serde_json::from_value(v["files"].take())?,
            registry: serde_json::from_value(v["registry"].take())?,
        };
        let allowed = |name: &str| {
            matches!(
                name,
                EXE | desktop::HELPER | state::CONFIG | "host.json" | "extension/config.json"
            ) || name
                .strip_prefix("extension/")
                .is_some_and(|file| EXTENSION.iter().any(|(known, _)| file == *known))
        };
        if !valid_host(&done.host)
            || done.files.iter().any(|f| !allowed(f))
            || done
                .dirs
                .iter()
                .any(|d| !matches!(d.as_str(), "state" | "extension"))
            || done
                .registry
                .as_ref()
                .is_some_and(|p| Path::new(p) != root.join("host.json"))
        {
            return Err(invalid());
        }
        // Validate parent directories before touching the registry or any files.
        for dir in [
            root.to_path_buf(),
            root.join("state"),
            root.join("extension"),
        ] {
            match fs::symlink_metadata(dir) {
                Ok(m) if m.is_dir() && !redirected(&m) => (),
                Err(e) if e.kind() == io::ErrorKind::NotFound => (),
                _ => return Err(invalid()),
            }
        }
        Ok(done)
    }
}

fn redirected(meta: &fs::Metadata) -> bool {
    #[cfg(windows)]
    {
        use std::os::windows::fs::MetadataExt;
        meta.file_attributes() & 0x400 != 0 // FILE_ATTRIBUTE_REPARSE_POINT includes junctions.
    }
    #[cfg(not(windows))]
    meta.is_symlink()
}

pub(crate) fn root_or_default(root: Option<PathBuf>) -> Result<PathBuf, String> {
    let root = match root {
        Some(r) => r,
        None => {
            // Running an installed copy from a custom folder should find that
            // install without requiring --root on every command.
            if let Ok(exe) = std::env::current_exe() {
                if let Some(parent) = exe.parent() {
                    if parent.join(state::CONFIG).exists() {
                        return Ok(parent.to_path_buf());
                    }
                }
            }
            #[cfg(unix)]
            let base = crate::unix::data_dir().map_err(|e| e.to_string())?;
            #[cfg(not(unix))]
            let base = PathBuf::from(
                std::env::var_os("LOCALAPPDATA").ok_or("LOCALAPPDATA is not set. Pass --root.")?,
            );
            base.join("Keebzy")
        }
    };
    if !root.is_absolute() {
        return Err("Use an absolute --root.".into());
    }
    Ok(root)
}

pub(crate) fn valid_host(name: &str) -> bool {
    name.len() <= 64
        && name.split('.').all(|part| {
            !part.is_empty()
                && part
                    .bytes()
                    .all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'_')
        })
}

fn origin() -> String {
    format!("chrome-extension://{EXTENSION_ID}/")
}

fn mcp_args(label: &Option<String>) -> Vec<String> {
    let mut args = vec!["mcp".to_owned()];
    if let Some(label) = label {
        args.extend(["--client".to_owned(), label.clone()]);
    }
    args
}

fn write(root: &Path, done: &mut Receipt, rel: &str, body: &[u8]) -> io::Result<()> {
    fs::write(root.join(rel), body)?;
    done.files.push(rel.to_owned());
    done.save(root)
}

pub fn install(mode: &str, opts: Options) -> Result<Value, String> {
    if !matches!(mode, "browser" | "desktop" | "both") {
        return Err("Choose browser, desktop or both. No changes made.".into());
    }
    let plan = plan::plan(mode);
    if plan["installable"] != true {
        let missing: Vec<_> = plan["missing"]
            .as_array()
            .into_iter()
            .flatten()
            .filter_map(Value::as_str)
            .collect();
        return Err(format!(
            "{mode} is not installable yet. Missing: {}. No changes made.",
            missing.join(", ")
        ));
    }
    if !valid_host(&opts.host) {
        return Err(
            "Host names use lowercase letters, digits, underscores and single dots.".into(),
        );
    }
    let root = root_or_default(opts.root)?;
    if root.exists()
        && fs::read_dir(&root)
            .map_err(|e| e.to_string())?
            .next()
            .is_some()
    {
        return Err(format!(
            "{} is not empty. Run keebzy verify or keebzy remove, or choose another --root.",
            root.display()
        ));
    }
    let browser = plan["browser"] == true;
    let native = plan["desktop"] == true;
    if browser
        && registry::get(&opts.host)
            .map_err(|e| e.to_string())?
            .is_some()
    {
        return Err(format!(
            "A browser host named {} is already registered. Nothing was changed.",
            opts.host
        ));
    }
    let mut done = Receipt {
        host: opts.host.clone(),
        root_created: !root.exists(),
        ..Default::default()
    };
    let exe = root.join(EXE);
    let manifest = root.join("host.json");
    if done.root_created {
        // Losing a race for this path never authorizes rollback in the winner's folder.
        fs::create_dir_all(root.parent().ok_or("Invalid root")?)
            .and_then(|_| fs::create_dir(&root))
            .map_err(|e| e.to_string())?;
    }
    let result = (|| -> io::Result<()> {
        #[cfg(unix)]
        acl::lock_down(&root)?;
        done.save(&root)?;
        fs::copy(std::env::current_exe()?, &exe)?;
        done.files.push(EXE.into());
        #[cfg(unix)]
        acl::lock_down(&exe)?;
        fs::create_dir(root.join("state"))?;
        done.dirs.push("state".into());
        done.save(&root)?;
        acl::lock_down(&root.join("state"))?;
        let mut routes = Vec::new();
        let mut install =
            json!({"schema":1,"mode":mode,"client":{"adapter":"generic","label":opts.label}});
        install["profile"] = json!(opts.profile);
        install["yield_to"] = json!(opts.yield_to);
        if native || opts.profile != "managed" {
            done.files.push(desktop::HELPER.into());
            done.save(&root)?;
            install["desktop_sha256"] = json!(desktop::build(&root)?);
        }
        if native {
            routes.push("desktop");
        }
        if browser {
            fs::create_dir(root.join("extension"))?;
            done.dirs.push("extension".into());
            for (name, body) in EXTENSION {
                write(&root, &mut done, &format!("extension/{name}"), body)?;
            }
            let config = json!({"host": opts.host});
            write(
                &root,
                &mut done,
                "extension/config.json",
                config.to_string().as_bytes(),
            )?;
            let host = json!({"name": opts.host, "description": "Keebzy browser bridge",
            "path": exe, "type": "stdio", "allowed_origins": [origin()]});
            write(
                &root,
                &mut done,
                "host.json",
                serde_json::to_string_pretty(&host)?.as_bytes(),
            )?;
            install["extension_id"] = json!(EXTENSION_ID);
            install["host"] = json!(opts.host);
            install["browser"] = json!("chrome");
            routes.push("browser");
        }
        install["routes"] = json!(routes);
        write(
            &root,
            &mut done,
            state::CONFIG,
            serde_json::to_string_pretty(&install)?.as_bytes(),
        )?;
        // Last, so a partial install never exposes a host to the browser.
        if browser {
            registry::set(&opts.host, &manifest)?;
            done.registry = Some(manifest.display().to_string());
        }
        done.save(&root)
    })();
    if let Err(error) = result {
        let rollback = undo(&root, &done).map(|()| {
            let _ = fs::remove_file(root.join("receipt.json"));
            if done.root_created {
                let _ = fs::remove_dir(&root);
            }
        });
        return Err(match rollback {
            Ok(()) => format!("Install failed and was rolled back: {error}"),
            Err(left) => format!("Install failed: {error}. Rollback incomplete: {left}"),
        });
    }
    Ok(json!({
        "installed": true,
        "profile":opts.profile,
        "yield_to":opts.yield_to,
        "root": root,
        "mode":mode,
        "host": browser.then_some(opts.host),
        "extension_id": browser.then_some(EXTENSION_ID),
        "extension_dir": browser.then(|| root.join("extension")),
        "mcp": {"command": exe, "args": mcp_args(&opts.label)},
    }))
}

// Keep the lifetime lock stable across atomic configuration replacements.
// Serialize writers independently of active readers.
fn settings_guard(root: &Path) -> io::Result<fs::File> {
    let mut opts = fs::OpenOptions::new();
    opts.read(true).write(true).create(true).truncate(false);
    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        opts.share_mode(0);
    }
    let file = opts.open(root.join("state/settings.lock"))?;
    #[cfg(unix)]
    file.try_lock()?;
    Ok(file)
}

// Windows scanners can hold a freshly closed executable briefly. Only retry
// failed filesystem renames, never a registration change or an agent action.
fn replace_file(from: &Path, to: &Path) -> io::Result<()> {
    for ms in [20, 40, 80, 160, 320] {
        match fs::rename(from, to) {
            Err(e) if matches!(e.raw_os_error(), Some(5 | 32 | 33)) => {
                std::thread::sleep(std::time::Duration::from_millis(ms))
            }
            result => return result,
        }
    }
    fs::rename(from, to)
}

// Stage all payloads before the first replacement. Preserve originals in
// private state until the complete transaction and registry write succeed.
fn replace_set(
    root: &Path,
    items: Vec<(String, Vec<u8>)>,
    register: Option<&str>,
) -> io::Result<()> {
    let stage = root
        .join("state")
        .join(format!("update-{}", state::random_hex(10)));
    fs::create_dir(&stage)?;
    let mut changed = Vec::new();
    let result = (|| -> io::Result<()> {
        for (i, (rel, body)) in items.iter().enumerate() {
            let dest = root.join(rel);
            if let Ok(m) = fs::symlink_metadata(&dest) {
                if !m.is_file() || redirected(&m) {
                    return Err(io::Error::other("unexpected install path"));
                }
                fs::copy(&dest, stage.join(format!("{i}.old")))?;
            }
            let staged = stage.join(format!("{i}.new"));
            fs::write(&staged, body)?;
            #[cfg(unix)]
            if rel == EXE {
                acl::lock_down(&staged)?;
            }
        }
        for (i, (rel, body)) in items.iter().enumerate() {
            let dest = root.join(rel);
            replace_file(&stage.join(format!("{i}.new")), &dest)?;
            changed.push(i);
            if fs::read(dest)? != *body {
                return Err(io::Error::other("payload verification failed"));
            }
        }
        if let Some(host) = register {
            if registry::get(host)?.is_some() {
                return Err(io::Error::other("browser registration changed"));
            }
            registry::set(host, &root.join("host.json"))?;
        }
        Ok(())
    })();
    if let Err(error) = &result {
        let mut incomplete = false;
        for i in changed.into_iter().rev() {
            let old = stage.join(format!("{i}.old"));
            let dest = root.join(&items[i].0);
            let restore = if old.exists() {
                replace_file(&old, &dest)
            } else {
                fs::remove_file(dest)
            };
            incomplete |= restore.is_err();
        }
        if incomplete {
            return Err(io::Error::other(format!(
                "{error}. Restore incomplete. Retained {}",
                stage.display()
            )));
        }
    }
    let _ = fs::remove_dir_all(stage);
    result
}

pub fn upgrade(root: Option<PathBuf>, yield_to: Option<String>) -> Result<Value, String> {
    let root = root_or_default(root)?;
    let _guard = state::installation_guard(&root, true)
        .map_err(|e| format!("Keebzy is still in use or inaccessible ({e})"))?;
    // An older client still holds the config file without write sharing.
    let _legacy = fs::OpenOptions::new()
        .read(true)
        .write(true)
        .open(root.join(state::CONFIG))
        .map_err(|e| format!("Keebzy is still in use or inaccessible ({e})"))?;
    let core = Root(root.clone());
    let mut config = core
        .config()
        .map_err(|_| format!("No Keebzy install found at {}.", root.display()))?;
    if let Some(mode) = &yield_to {
        if !matches!(mode.as_str(), "auto" | "muse" | "off") {
            return Err("Use --yield-to auto, muse or off.".into());
        }
        config["yield_to"] = json!(mode);
    }
    let mut receipt = Receipt::load(&root).map_err(|e| {
        format!(
            "Cannot verify the Keebzy receipt at {}. No changes made. ({e})",
            root.display()
        )
    })?;
    let routes: Vec<String> = config["routes"]
        .as_array()
        .into_iter()
        .flatten()
        .filter_map(|r| r.as_str().map(str::to_owned))
        .collect();
    let browser = routes.iter().any(|r| r == "browser");
    let native = routes.iter().any(|r| r == "desktop");
    let host = config["host"].as_str().unwrap_or_default().to_owned();
    if browser && (!valid_host(&host) || config["extension_id"] != EXTENSION_ID) {
        return Err("The install configuration is invalid. No changes made.".into());
    }
    if receipt.registry.is_some() != browser
        || (browser && receipt.host != host)
        || (!native && !browser)
    {
        return Err("Inconsistent installation receipt. No changes made.".into());
    }
    let manifest = root.join("host.json");
    let register = if browser {
        match registry::get(&host).map_err(|e| e.to_string())? {
            Some(found) if Path::new(&found) != manifest => {
                return Err(
                    "Browser host is registered to a different manifest. No changes made.".into(),
                )
            }
            Some(_) => None,
            None => Some(host.as_str()),
        }
    } else {
        None
    };
    desktop::wait_until_free(&root)?;
    let current = std::env::current_exe().map_err(|e| e.to_string())?;
    let exe = root.join(EXE);
    let running_here = exe.exists() && current.canonicalize().ok() == exe.canonicalize().ok();
    let mut items = Vec::new();
    if native || config["profile"] != "managed" {
        let bytes = desktop::payload().map_err(|e| e.to_string())?;
        config["desktop_sha256"] = json!(state::sha256_hex(bytes));
        items.push((desktop::HELPER.to_owned(), bytes.to_vec()));
    }
    if browser {
        if !root.join("extension").is_dir() {
            return Err("Extension folder missing. Restore installation first.".into());
        }
        for (name, bytes) in EXTENSION {
            items.push((format!("extension/{name}"), bytes.to_vec()));
        }
        items.push((
            "extension/config.json".into(),
            json!({"host":host,"blocked_sites":config["blocked_sites"]})
                .to_string()
                .into_bytes(),
        ));
        items.push(("host.json".into(),json!({"name":host,"description":"Keebzy browser bridge","path":exe,"type":"stdio","allowed_origins":[origin()]}).to_string().into_bytes()));
    }
    items.push((state::CONFIG.into(), config.to_string().into_bytes()));
    receipt.files = items.iter().map(|(k, _)| k.clone()).collect();
    receipt.files.insert(0, EXE.into());
    items.push((
        "receipt.json".into(),
        receipt.bytes().map_err(|e| e.to_string())?,
    ));
    // The installed CLI can repair its own payload. Only an incoming executable
    // can supply a different version. Never schedule a delayed replacement.
    if !running_here {
        items.push((EXE.into(), fs::read(current).map_err(|e| e.to_string())?));
    }
    replace_set(&root, items, register).map_err(|e| format!("Upgrade failed. {e}"))?;
    let finishing = false;
    Ok(json!({
        "upgraded": true,
        "root": root,
        "version": env!("CARGO_PKG_VERSION"),
        "mode": config["mode"],
        "yield_to": config["yield_to"],
        "finishing_after_exit": finishing,
    }))
}

pub fn describe_upgrade(report: &Value) -> String {
    let mut text = format!(
        "Upgraded Keebzy at {} to {}. Pairing, Stop state and audit history were preserved.",
        report["root"].as_str().unwrap_or_default(),
        report["version"].as_str().unwrap_or_default()
    );
    if report["finishing_after_exit"] == true {
        text +=
            " The new executable replaces the running copy a few seconds after this command exits.";
    }
    text += "\nRestart MCP clients to use the new build. If Chrome was closed, reopen it; existing extension tabs can keep working.";
    text
}

pub fn config(root: Option<PathBuf>, change: Option<(&str, &str)>) -> Result<Value, String> {
    let root = root_or_default(root)?;
    let core = Root(root.clone());
    let exclusive = change.as_ref().is_some_and(|(key, _)| *key == "controller");
    let _read = state::installation_guard(&root, exclusive).map_err(|e| e.to_string())?;
    let _writer = settings_guard(&root).map_err(|e| e.to_string())?;
    let mut items = Vec::new();
    let mut data = core
        .config()
        .map_err(|_| format!("No Keebzy install found at {}.", root.display()))?;
    let Some((key, raw)) = change else {
        return Ok(json!({
            "root": root,
            "mode": data["mode"],
            "controller":data.get("controller").is_some(),
            "profile": data["profile"].as_str().unwrap_or("custom"),
            "yield_to": data["yield_to"],
            "protected_apps": data.get("protected_apps").cloned().unwrap_or(Value::Null),
            "blocked_sites": data.get("blocked_sites").cloned().unwrap_or(Value::Null),
        }));
    };
    let normalized = key.replace('_', "-");
    match normalized.as_str() {
        "yield-to" => {
            if !matches!(raw, "auto" | "muse" | "off") {
                return Err("Use auto, muse or off.".into());
            }
            data["yield_to"] = json!(raw);
        }
        "controller" => {
            if data.get("controller").is_some() {
                return Err("Controller already enrolled.".into());
            }
            if core.control().stopped {
                return Err("Owner Stop is active. Enrollment refused.".into());
            }
            data["controller"] = json!(raw);
            let desk = crate::authority::Desk::configured(&data)
                .map_err(|e| e.to_string())?
                .ok_or("Invalid controller.")?;
            desk.signal(&crate::authority::identifier(), "status", None)?;
        }
        "protected-apps" => {
            let list: Vec<String> = raw
                .split(',')
                .map(|s| s.trim().to_lowercase().trim_end_matches(".exe").to_owned())
                .filter(|s| !s.is_empty())
                .collect();
            data["protected_apps"] = json!(list);
        }
        "blocked-sites" => {
            let list: Vec<String> = raw
                .split(',')
                .map(|s| s.trim().to_lowercase())
                .filter(|s| !s.is_empty())
                .collect();
            for site in &list {
                if site.contains('/')
                    || site.contains(' ')
                    || site.contains(':')
                    || site.starts_with('.')
                {
                    return Err(format!("Use host names like example.com, not {site}."));
                }
            }
            data["blocked_sites"] = json!(list);
            if data["routes"]
                .as_array()
                .is_some_and(|routes| routes.iter().any(|r| r == "browser"))
            {
                let extension = root.join("extension");
                let current: Value = fs::read(extension.join("config.json"))
                    .ok()
                    .and_then(|b| serde_json::from_slice(&b).ok())
                    .unwrap_or_else(|| json!({"host": data["host"]}));
                let updated = json!({
                    "host": current["host"],
                    "blocked_sites": list,
                });
                items.push((
                    "extension/config.json".into(),
                    updated.to_string().into_bytes(),
                ));
            }
        }
        _ => {
            return Err(
                "Use config set yield-to, protected-apps, blocked-sites or controller.".into(),
            )
        }
    }
    items.push((state::CONFIG.into(), data.to_string().into_bytes()));
    replace_set(&root, items, None).map_err(|e| e.to_string())?;
    Ok(json!({
        "updated": true,
        "key": normalized,
        "value": data[match normalized.as_str() { "controller"=>"controller","yield-to" => "yield_to", "protected-apps" => "protected_apps", _ => "blocked_sites" }],
        "note": if normalized=="controller" {"Restart the paired browser connection with the owner controller running."} else if normalized == "blocked-sites" { "Reload the extension in chrome://extensions to apply the new site rules." } else if normalized == "yield-to" { "Running browser hosts reload the yield-to setting automatically." } else { "New desktop conversations use the updated protected apps list." },
    }))
}

pub fn describe_config(report: &Value) -> String {
    if report["updated"] == true {
        return format!(
            "Updated {} to {}.\n{}",
            report["key"].as_str().unwrap_or(""),
            report["value"],
            report["note"].as_str().unwrap_or("")
        );
    }
    format!(
        "Keebzy at {}\nMode: {}\nProfile: {}\nYield to: {}\nProtected apps: {}\nBlocked sites: {}",
        report["root"].as_str().unwrap_or_default(),
        report["mode"],
        report["profile"],
        report["yield_to"],
        report["protected_apps"],
        report["blocked_sites"]
    )
}

pub fn doctor(root: Option<PathBuf>) -> Value {
    let mut report = match verify(root) {
        Ok(report) => report,
        Err(error) => {
            return json!({
                "ok": false,
                "error": error,
                "checks": [],
                "diagnostics": [error],
            })
        }
    };
    let root = PathBuf::from(report["root"].as_str().unwrap_or_default());
    let state = root.join("state");
    let probe = state.join(format!(".doctor-{}", state::random_hex(4)));
    let writable = fs::write(&probe, b"ok").is_ok() && fs::remove_file(&probe).is_ok();
    let mut diagnostics = Vec::new();
    if !writable {
        diagnostics
            .push("State folder is not writable. Check permissions or reinstall.".to_owned());
    }
    let bridge = state.join("bridge.json");
    if bridge.exists() {
        let rendezvous: Option<Value> = fs::read(&bridge)
            .ok()
            .and_then(|b| serde_json::from_slice(&b).ok());
        let port = rendezvous
            .as_ref()
            .and_then(|v| v["port"].as_u64())
            .filter(|p| (1..=65535).contains(p))
            .map(|p| p as u16);
        let alive = port.is_some_and(|port| {
            std::net::TcpStream::connect_timeout(
                &std::net::SocketAddr::from(([127, 0, 0, 1], port)),
                std::time::Duration::from_millis(200),
            )
            .is_ok()
        });
        if !alive {
            diagnostics.push("A browser bridge record exists but no host answered. Open the paired Chrome profile and reload the Keebzy extension in chrome://extensions.".to_owned());
        }
    } else if report["status"]["yield_to"].as_str().is_some()
        && report["checks"]
            .as_array()
            .is_some_and(|c| c.iter().any(|x| x["name"] == "extension_files"))
        && report["status"]["browser_connected"] != true
    {
        diagnostics.push(
            "Browser host is not connected. Open the paired Chrome profile and pin Keebzy."
                .to_owned(),
        );
    }
    for check in report["checks"].as_array().into_iter().flatten() {
        if check["ok"] == true {
            continue;
        }
        match check["name"].as_str().unwrap_or("") {
            "extension_version" => diagnostics.push("Chrome is running a different extension build. Open chrome://extensions, press Reload on Keebzy and reopen the profile.".to_owned()),
            "peer_detection" => diagnostics.push("Controller status could not be read. Check the local Muse log or use --yield-to off only if you do not need coexistence.".to_owned()),
            "desktop_adapter" => diagnostics.push("The desktop helper hash differs. Run keebzy upgrade or reinstall the desktop mode.".to_owned()),
            "browser_registration" => diagnostics.push("Chrome's native host registration is missing or stale. Run keebzy upgrade or reinstall the browser mode.".to_owned()),
            "state_private" => diagnostics.push("State folder permissions differ. Move the install to a fresh folder and reinstall.".to_owned()),
            "client_tools" => diagnostics.push("The installed command did not answer with the expected tools. Reinstall or check antivirus blocking.".to_owned()),
            _ => {}
        }
    }
    report["diagnostics"] = json!(diagnostics);
    report["state_writable"] = json!(writable);
    // History is advisory. A missing or unavailable audit must not affect health.
    if let Ok(counts) = mcp::host_failures_7d(&state.join("audit.sqlite")) {
        report["host_failures_7d"] = counts;
    }
    report
}

pub fn describe_doctor(report: &Value) -> String {
    let mut text = describe_checks(report);
    if let Some(error) = report["error"].as_str() {
        return format!("{error}\n");
    }
    let hints = report["diagnostics"]
        .as_array()
        .cloned()
        .unwrap_or_default();
    if hints.is_empty() {
        text.push_str("All checks passed. Nothing needs attention.");
    } else {
        text.push('\n');
        for hint in hints {
            if let Some(line) = hint.as_str() {
                text.push_str(&format!("Fix: {line}\n"));
            }
        }
    }
    if let Some(counts) = report["host_failures_7d"]
        .as_object()
        .filter(|c| !c.is_empty())
    {
        text.push_str("\nHost calls that failed or were refused in the last seven days\n");
        for (category, count) in counts {
            text.push_str(&format!("  {category}  {count}\n"));
        }
    }
    text.trim_end().to_owned()
}

pub fn describe_install(done: &Value) -> String {
    let entry = json!({"mcpServers": {"keebzy": done["mcp"]}});
    let exe = done["mcp"]["command"].as_str().unwrap_or_default();
    let mode_name = if cfg!(unix) {
        "unavailable on Unix"
    } else {
        done["yield_to"].as_str().unwrap_or("off")
    };
    #[cfg(not(unix))]
    let command = format!("& '{}'", exe.replace('\'', "''"));
    #[cfg(unix)]
    let command = format!("'{}'", exe.replace('\'', "'\"'\"'"));
    if done["mode"] == "desktop" {
        return format!("Keebzy desktop is installed. External controller detection is {mode_name}.\nAdd this MCP entry to your client:\n{entry}\nUse Stop or Esc during desktop work.\nVerify:\n{command} verify");
    }
    let mode = if done["mode"] == "both" {
        "Chrome and desktop"
    } else {
        "Chrome only"
    };
    format!(
        "Keebzy is set up for {mode}. External controller detection is {mode_name}.\n\
         1. In the Chrome profile the agent should use, open chrome://extensions.\n\
         2. Turn on Developer mode, choose Load unpacked and select:\n   {}\n\
         3. Pin Keebzy. Its popup should say \"Connected to this profile\".\n\
         4. In Site access, enter a website address and choose Allow this site.\n\
         5. Add Keebzy to your agent client. Most clients accept this MCP entry:\n   {entry}\n\
         Check the setup:\n   {command} verify\n\
         Remove it:\n   {command} remove",
        done["extension_dir"].as_str().unwrap_or_default()
    )
}

/// Undo in reverse. Missing pieces are already gone.
fn undo(root: &Path, done: &Receipt) -> Result<(), String> {
    let gone = |r: io::Result<()>| match r {
        Err(e) if e.kind() != io::ErrorKind::NotFound => Err(e.to_string()),
        _ => Ok(()),
    };
    if let Some(value) = &done.registry {
        if registry::get(&done.host)
            .map_err(|e| e.to_string())?
            .as_deref()
            == Some(value.as_str())
        {
            registry::delete(&done.host).map_err(|e| e.to_string())?;
        }
    }
    let own = std::env::current_exe()
        .ok()
        .and_then(|p| p.canonicalize().ok());
    let mut busy = Vec::new();
    for rel in done.files.iter().rev() {
        let path = root.join(rel);
        if cfg!(windows) && rel == EXE && own.is_some() && path.canonicalize().ok() == own {
            continue;
        }
        if let Err(e) = gone(fs::remove_file(&path)) {
            busy.push(format!("{rel}: {e}"));
        }
    }
    for rel in done.dirs.iter().rev() {
        let path = root.join(rel);
        let result = if rel == "state" {
            fs::remove_dir_all(&path)
        } else {
            fs::remove_dir(&path)
        };
        if let Err(e) = gone(result) {
            busy.push(format!("{rel}: {e}"));
        }
    }
    if !busy.is_empty() {
        return Err(format!(
            "Keebzy is still in use. Close the browser profile or remove the extension, then run remove again. ({})",
            busy.join("; ")
        ));
    }
    Ok(())
}

pub fn remove(root: Option<PathBuf>) -> Result<Value, String> {
    let root = root_or_default(root)?;
    let done = Receipt::load(&root).map_err(|e| {
        format!(
            "Cannot verify the Keebzy receipt at {}. No changes made. ({e})",
            root.display()
        )
    })?;
    let kept_registry = match &done.registry {
        Some(value) => registry::get(&done.host)
            .map_err(|e| e.to_string())?
            .filter(|current| current != value),
        None => None,
    };
    let guard = match crate::state::installation_guard(&root, true) {
        Ok(file) => Some(file),
        Err(e) if e.kind() == io::ErrorKind::NotFound => None,
        Err(e) => {
            return Err(format!(
            "Keebzy is still in use or inaccessible. Close its clients before removing it. ({e})"
        ))
        }
    };
    desktop::wait_until_free(&root)?;
    undo(&root, &done)?;
    drop(guard);
    let exe = root.join(EXE);
    let running_here = cfg!(windows)
        && exe.exists()
        && std::env::current_exe()
            .ok()
            .and_then(|p| p.canonicalize().ok())
            == exe.canonicalize().ok();
    if running_here {
        // Windows cannot delete a running executable. Finish after this process exits.
        cleanup_after_exit(&root, done.root_created).map_err(|e| e.to_string())?;
    } else {
        let _ = fs::remove_file(root.join("receipt.json"));
        if done.root_created {
            let _ = fs::remove_dir(&root);
        }
    }
    Ok(json!({
        "removed": true,
        "root": root,
        "host": done.host,
        "finishing_after_exit": running_here,
        "registry_left": kept_registry,
        "extension": if done.registry.is_some() {"Remove the Keebzy card in chrome://extensions, or use Remove in its popup."} else {""},
        "client": "Remove the keebzy entry from your agent client's MCP settings.",
    }))
}

pub fn describe_removal(report: &Value) -> String {
    let mut text = format!(
        "Removed Keebzy from {}.",
        report["root"].as_str().unwrap_or_default()
    );
    if report["finishing_after_exit"] == true {
        text += " The last files disappear in a few seconds.";
    }
    if let Some(left) = report["registry_left"].as_str() {
        text += &format!("\nLeft a browser host entry that now points elsewhere: {left}");
    }
    format!(
        "{text}\n{}\n{}",
        report["extension"].as_str().unwrap(),
        report["client"].as_str().unwrap()
    )
}

#[cfg(windows)]
fn cleanup_after_exit(root: &Path, remove_root: bool) -> io::Result<()> {
    use std::os::windows::process::CommandExt;
    let root_text = root.display().to_string();
    if root_text.contains(['"', '%', '&', '^', '|', '<', '>', '!']) {
        return Err(io::Error::other(
            "Delete keebzy.exe and receipt.json yourself; this folder name needs manual cleanup.",
        ));
    }
    let mut script = format!(
        "ping -n 3 127.0.0.1 >nul & del /f /q \"{root_text}\\keebzy.exe\" & del /f /q \"{root_text}\\receipt.json\""
    );
    if remove_root {
        script += &format!(" & rmdir \"{root_text}\"");
    }
    Command::new("cmd.exe")
        .args(["/d", "/s", "/c"])
        .raw_arg(format!("\"{script}\""))
        .creation_flags(0x0800_0000 | 0x0000_0008)
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()
        .map(|_| ())
}

#[cfg(not(windows))]
fn cleanup_after_exit(_: &Path, _: bool) -> io::Result<()> {
    Ok(())
}

/// Launch the registered command exactly as a client would and list its tools.
fn client_tools(exe: &Path, args: &[String]) -> io::Result<Vec<String>> {
    let mut child = Command::new(exe)
        .args(args)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()?;
    let mut stdin = child.stdin.take().ok_or(io::ErrorKind::BrokenPipe)?;
    for message in [
        json!({"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"protocolVersion": "2025-06-18",
            "capabilities": {}, "clientInfo": {"name": "keebzy-verify", "version": "1"}}}),
        json!({"jsonrpc": "2.0", "method": "notifications/initialized"}),
        json!({"jsonrpc": "2.0", "id": 2, "method": "tools/list"}),
    ] {
        writeln!(stdin, "{message}")?;
    }
    drop(stdin);
    let output = child.wait_with_output()?;
    for line in String::from_utf8_lossy(&output.stdout).lines() {
        let v: Value = serde_json::from_str(line).unwrap_or_default();
        if v["id"] == 2 {
            let tools = v["result"]["tools"]
                .as_array()
                .ok_or(io::ErrorKind::InvalidData)?;
            return Ok(tools
                .iter()
                .filter_map(|t| t["name"].as_str().map(str::to_owned))
                .collect());
        }
    }
    Err(io::ErrorKind::InvalidData.into())
}

pub fn verify(root: Option<PathBuf>) -> Result<Value, String> {
    let root = root_or_default(root)?;
    let core = Root(root.clone());
    let config = core
        .config()
        .map_err(|_| format!("No Keebzy install found at {}.", root.display()))?;
    let host = config["host"].as_str().unwrap_or_default().to_owned();
    let exe = root.join(EXE);
    let mut checks = Vec::new();
    let mut check = |name: &str, ok: bool, detail: String| {
        checks.push(json!({"name": name, "ok": ok, "detail": detail}))
    };

    let routes: Vec<String> = config["routes"]
        .as_array()
        .into_iter()
        .flatten()
        .filter_map(|v| v.as_str().map(str::to_string))
        .collect();
    let native = routes.iter().any(|r| r == "desktop");
    let browser = routes.iter().any(|r| r == "browser");
    #[cfg(unix)]
    check(
        "owner_runtime",
        crate::unix::runtime_installed(),
        "Python runtime for the visible owner controls (scripts/setup-unix.sh)".into(),
    );
    if native || config["profile"] != "managed" {
        check(
            "desktop_adapter",
            desktop::verified(&core),
            "Verified native helper payload".into(),
        );
    }
    if !browser {
        check(
            "browser_absent",
            native && !root.join("extension").exists() && !root.join("host.json").exists(),
            "desktop-only install".into(),
        );
    } else {
        let stale: Vec<_> = EXTENSION
            .iter()
            .filter(|(name, body)| {
                fs::read(root.join("extension").join(name)).ok().as_deref() != Some(*body)
            })
            .map(|(name, _)| *name)
            .collect();
        let ext_config: Value = fs::read(root.join("extension/config.json"))
            .ok()
            .and_then(|b| serde_json::from_slice(&b).ok())
            .unwrap_or_default();
        check(
            "extension_files",
            stale.is_empty()
                && ext_config["host"] == host
                && ext_config["blocked_sites"] == config["blocked_sites"],
            if stale.is_empty() {
                format!("{EXTENSION_ID}, host {host}")
            } else {
                format!("changed: {}", stale.join(", "))
            },
        );

        let manifest: Value = fs::read(root.join("host.json"))
            .ok()
            .and_then(|b| serde_json::from_slice(&b).ok())
            .unwrap_or_default();
        let manifest_ok = manifest["name"] == host
            && manifest["type"] == "stdio"
            && manifest["path"].as_str().map(PathBuf::from) == Some(exe.clone())
            && manifest["allowed_origins"] == json!([origin()]);
        check(
            "host_manifest",
            manifest_ok,
            "only the Keebzy extension may start the host".into(),
        );

        let registered = registry::get(&host).ok().flatten();
        let expected = root.join("host.json");
        check(
            "browser_registration",
            registered.as_deref().map(Path::new) == Some(expected.as_path()),
            registered.unwrap_or_else(|| "missing".into()),
        );
    }
    let acl = acl::owner_only(&root.join("state"));
    #[cfg(unix)]
    let acl = acl
        .and_then(|_| acl::owner_only(&root))
        .and_then(|_| acl::owner_only(&exe));
    check(
        "state_private",
        acl.is_ok(),
        acl.err()
            .unwrap_or_else(|| "private installation state".into()),
    );

    let mut loaded_extension = Value::Null;
    let mut browser_connected = false;
    if browser {
        match mcp::browser_info(&core) {
            Ok(info) => {
                browser_connected = true;
                loaded_extension = info["extensionVersion"].clone();
                let loaded = info["extensionVersion"].as_str();
                let served = info["hostVersion"].as_str();
                let current = Some(env!("CARGO_PKG_VERSION"));
                let ok = loaded == current && served == current;
                let detail = if ok {
                    format!(
                        "loaded extension {} matches the installed host",
                        env!("CARGO_PKG_VERSION")
                    )
                } else {
                    format!(
                        "Chrome loaded extension {} through host {}; installed version is {}. Reload the extension in chrome://extensions and reopen the profile.",
                        loaded.unwrap_or("unknown"),
                        served.unwrap_or("unknown"),
                        env!("CARGO_PKG_VERSION")
                    )
                };
                check("extension_version", ok, detail);
            }
            Err(error) if error.kind() == io::ErrorKind::QuotaExceeded => {
                browser_connected = true;
                check(
                    "extension_version",
                    true,
                    "not checked: all browser connections are in use".into(),
                );
            }
            Err(_) => {
                check(
                    "extension_version",
                    true,
                    "not connected (open the paired profile to check the loaded extension)".into(),
                );
            }
        }
    }

    let label = config["client"]["label"].as_str().map(str::to_owned);
    let expected_tools: Vec<String> =
        mcp::installed_tools(&routes, config.get("controller").is_some())
            .iter()
            .filter_map(|t| t["name"].as_str().map(str::to_owned))
            .collect();
    match client_tools(&exe, &mcp_args(&label)) {
        Ok(found) => {
            let desktop: Vec<_> = found
                .iter()
                .filter(|t| {
                    DESKTOP_TOOLS.contains(&t.as_str())
                        && !(config.get("controller").is_some() && *t == "desktop_handoff")
                })
                .cloned()
                .collect();
            check("client_tools", found == expected_tools, found.join(", "));
            let has_desktop = found.iter().any(|s| s == "list_windows")
                && found.iter().any(|s| s == "desktop_action")
                && (cfg!(unix) || found.iter().any(|s| s == "focus_window"))
                && (found.iter().any(|s| s == "desktop_handoff") == browser);
            check(
                if native {
                    "desktop_tools"
                } else {
                    "desktop_tools_absent"
                },
                if native {
                    has_desktop
                } else {
                    desktop.is_empty()
                },
                if desktop.is_empty() {
                    "none".into()
                } else {
                    desktop.join(", ")
                },
            );
        }
        Err(e) => check(
            "client_tools",
            false,
            format!("the registered command did not answer: {e}"),
        ),
    }

    let mut peer = crate::peer::Monitor::new(&config);
    let peer_status = peer.check();
    if peer.enabled() {
        check(
            "peer_detection",
            peer_status != Some("peer_unavailable"),
            if cfg!(unix) && config["yield_to"] == "auto" {
                "Windows peer observation unavailable on Unix".into()
            } else {
                format!(
                    "{} · {}",
                    config["yield_to"].as_str().unwrap_or("unknown"),
                    peer_status.unwrap_or("idle")
                )
            },
        );
    }
    let controller = crate::authority::Desk::configured(&config).map_err(|err| err.to_string())?;
    let status = if core.control().stopped {
        "stopped"
    } else if let Some(desk) = controller {
        desk.control_status()
    } else {
        "running"
    };
    if config.get("controller").is_some() {
        checks.push(json!({"name":"managed_controller","ok":status!="offline","detail":status}));
    }
    let ok = checks.iter().all(|c| c["ok"] == true);
    Ok(json!({
        "ok": ok,
        "root": root,
        "checks": checks,
        "status": {
            "yield_to": config["yield_to"],
            "peer":peer_status,
            "paired": matches!(core.paired(), Ok(Some(_))),
            "browser_connected": browser && browser_connected,
            "extension_version": loaded_extension,
            "defaultMode":crate::policy::load(&crate::policy::directory(&core,&config))["default"],
            "control":status,
        },
        "mcp": {"command": exe, "args": mcp_args(&label)},
    }))
}

pub fn describe_checks(report: &Value) -> String {
    let mut text = String::new();
    for c in report["checks"].as_array().into_iter().flatten() {
        let mark = if c["ok"] == true { "ok  " } else { "FAIL" };
        text += &format!(
            "{mark} {} · {}\n",
            c["name"].as_str().unwrap_or(""),
            c["detail"].as_str().unwrap_or("")
        );
    }
    let s = &report["status"];
    text += &format!(
        "Profile paired: {} · Browser connected: {} · Control: {} · Yield to: {}",
        if s["paired"] == true {
            "yes"
        } else {
            "not yet"
        },
        if s["browser_connected"] == true {
            "yes"
        } else {
            "no"
        },
        s["control"].as_str().unwrap_or(""),
        s["yield_to"].as_str().unwrap_or("off")
    );
    text
}

#[cfg(windows)]
mod registry {
    use std::{io, path::Path};
    use winreg::{enums::HKEY_CURRENT_USER, RegKey};
    const CHROME_HOSTS: &str = r"Software\Google\Chrome\NativeMessagingHosts";

    pub fn get(host: &str) -> io::Result<Option<String>> {
        match RegKey::predef(HKEY_CURRENT_USER).open_subkey(format!(r"{CHROME_HOSTS}\{host}")) {
            Ok(key) => Ok(key.get_value::<String, _>("").ok()),
            Err(e) if e.kind() == io::ErrorKind::NotFound => Ok(None),
            Err(e) => Err(e),
        }
    }

    pub fn set(host: &str, manifest: &Path) -> io::Result<()> {
        let (key, _) =
            RegKey::predef(HKEY_CURRENT_USER).create_subkey(format!(r"{CHROME_HOSTS}\{host}"))?;
        key.set_value("", &manifest.display().to_string())
    }

    pub fn delete(host: &str) -> io::Result<()> {
        RegKey::predef(HKEY_CURRENT_USER).delete_subkey(format!(r"{CHROME_HOSTS}\{host}"))
    }
}

#[cfg(unix)]
use crate::unix::{acl, registry};
#[cfg(not(any(windows, unix)))]
mod registry {
    use std::{io, path::Path};
    pub fn get(_: &str) -> io::Result<Option<String>> {
        Ok(None)
    }
    pub fn set(_: &str, _: &Path) -> io::Result<()> {
        Err(io::Error::other(
            "browser registration is not implemented for this OS",
        ))
    }
    pub fn delete(_: &str) -> io::Result<()> {
        Ok(())
    }
}

#[cfg(windows)]
mod acl {
    use std::{
        io,
        path::Path,
        process::{Command, Stdio},
    };

    fn user_sid() -> io::Result<String> {
        let out = Command::new("whoami")
            .args(["/user", "/fo", "csv", "/nh"])
            .output()?;
        let text = String::from_utf8_lossy(&out.stdout);
        let sid = text
            .trim()
            .rsplit(',')
            .next()
            .unwrap_or("")
            .trim_matches('"')
            .to_owned();
        if !sid.starts_with("S-1-") {
            return Err(io::Error::other("could not read the current user's SID"));
        }
        Ok(sid)
    }

    /// The key and pairing files live here, so only the owner, SYSTEM and Administrators may read it.
    pub fn lock_down(dir: &Path) -> io::Result<()> {
        let user = format!("*{}:(OI)(CI)F", user_sid()?);
        let status = Command::new("icacls")
            .arg(dir)
            .args([
                "/inheritance:r",
                "/grant:r",
                &user,
                "*S-1-5-18:(OI)(CI)F",
                "*S-1-5-32-544:(OI)(CI)F",
            ])
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .status()?;
        if !status.success() {
            return Err(io::Error::other("could not restrict the state folder"));
        }
        owner_only(dir).map_err(io::Error::other)
    }

    /// Compare the actual trustee SIDs. SDDL can abbreviate the current user as LA.
    pub fn owner_only(dir: &Path) -> Result<(), String> {
        let sid = user_sid().map_err(|e| e.to_string())?;
        let out = Command::new("powershell.exe")
            .args([
                "-NoProfile",
                "-NonInteractive",
                "-Command",
                r#"
$ErrorActionPreference = 'Stop'
$acl = Get-Acl -LiteralPath $env:KEEBZY_ACL_PATH
if (!$acl.AreAccessRulesProtected) { throw 'the state folder still inherits permissions' }
$raw = [System.Security.AccessControl.RawSecurityDescriptor]::new($acl.GetSecurityDescriptorBinaryForm(), 0)
foreach ($ace in $raw.DiscretionaryAcl) {
    if (!$ace.SecurityIdentifier) { throw 'unknown access entry' }
    $ace.SecurityIdentifier.Value
}
"#,
            ])
            .env("KEEBZY_ACL_PATH", dir)
            // An inherited PowerShell 7 module path breaks Get-Acl in Windows PowerShell.
            .env_remove("PSModulePath")
            .stdin(Stdio::null())
            .output()
            .map_err(|e| e.to_string())?;
        if !out.status.success() {
            let why = String::from_utf8_lossy(&out.stderr);
            return Err(format!("could not read permissions: {}", why.trim()));
        }
        check_trustees(&sid, &String::from_utf8_lossy(&out.stdout))
    }

    fn check_trustees(user: &str, entries: &str) -> Result<(), String> {
        if entries.trim().is_empty() {
            return Err("empty DACL".into());
        }
        for trustee in entries.lines() {
            // The installing user, SYSTEM and built-in Administrators only.
            if trustee != user && trustee != "S-1-5-18" && trustee != "S-1-5-32-544" {
                return Err(format!("unexpected access entry for {trustee}"));
            }
        }
        Ok(())
    }

    #[test]
    fn administrator_must_match_the_actual_user() {
        let admin = "S-1-5-21-1-2-3-500";
        let user = "S-1-5-21-1-2-3-1001";
        let entries = format!("{admin}\r\nS-1-5-18\r\nS-1-5-32-544\r\n");
        assert!(check_trustees(admin, &entries).is_ok());
        assert!(check_trustees(user, &entries).is_err());
        assert!(check_trustees("S-1-5-21-3-2-1-500", &entries).is_err());
        assert!(check_trustees(admin, "LA").is_err());
        assert!(check_trustees(admin, &format!("{entries}S-1-1-0")).is_err());
        assert!(check_trustees(admin, "").is_err());
    }
}

#[cfg(not(any(windows, unix)))]
mod acl {
    use std::{io, path::Path};
    pub fn lock_down(_: &Path) -> io::Result<()> {
        Err(io::Error::other(
            "owner-only state is not implemented for this OS",
        ))
    }
    pub fn owner_only(_: &Path) -> Result<(), String> {
        Err("owner-only state is not implemented for this OS".into())
    }
}
