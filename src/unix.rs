//! Per-user locations. Chrome follows a link to the receipt-owned manifest,
//! so upgrades can replace the manifest without overwriting another product.
use std::{
    env, fs, io,
    path::{Path, PathBuf},
};
pub fn home() -> io::Result<PathBuf> {
    env::var_os("HOME")
        .map(PathBuf::from)
        .filter(|p| p.is_absolute())
        .ok_or_else(|| io::Error::other("absolute HOME required"))
}
fn xdg(key: &str, default: &str) -> io::Result<PathBuf> {
    Ok(env::var_os(key)
        .map(PathBuf::from)
        .filter(|p| p.is_absolute())
        .unwrap_or(home()?.join(default)))
}
pub fn config_dir() -> io::Result<PathBuf> {
    if cfg!(target_os = "macos") {
        Ok(home()?.join("Library/Application Support"))
    } else {
        xdg("XDG_CONFIG_HOME", ".config")
    }
}
pub fn data_dir() -> io::Result<PathBuf> {
    if cfg!(target_os = "macos") {
        config_dir()
    } else {
        xdg("XDG_DATA_HOME", ".local/share")
    }
}
pub mod registry {
    use super::*;
    fn location(host: &str) -> io::Result<PathBuf> {
        if !crate::setup::valid_host(host) {
            return Err(io::Error::other("invalid host"));
        }
        let base = if cfg!(target_os = "macos") {
            config_dir()?.join("Google/Chrome")
        } else {
            env::var_os("CHROME_CONFIG_HOME")
                .map(PathBuf::from)
                .filter(|p| p.is_absolute())
                .unwrap_or(config_dir()?)
                .join("google-chrome")
        };
        Ok(base
            .join("NativeMessagingHosts")
            .join(format!("{host}.json")))
    }
    pub fn get(host: &str) -> io::Result<Option<String>> {
        let path = location(host)?;
        match fs::symlink_metadata(&path) {
            Err(e) if e.kind() == io::ErrorKind::NotFound => Ok(None),
            Err(e) => Err(e),
            Ok(m) if m.is_symlink() => {
                Ok(Some(fs::read_link(path)?.to_string_lossy().into_owned()))
            }
            Ok(_) => Ok(Some("foreign registration".into())),
        }
    }
    pub fn set(host: &str, manifest: &Path) -> io::Result<()> {
        let path = location(host)?;
        fs::create_dir_all(path.parent().unwrap())?;
        std::os::unix::fs::symlink(manifest, path)
    }
    pub fn delete(host: &str) -> io::Result<()> {
        fs::remove_file(location(host)?)
    }
}
pub mod acl {
    use super::*;
    use std::os::unix::fs::{MetadataExt, PermissionsExt};
    fn owned(path: &Path) -> io::Result<fs::Metadata> {
        let m = fs::symlink_metadata(path)?;
        // SAFETY: geteuid has no arguments or side effects.
        if m.is_symlink() || m.uid() != unsafe { libc::geteuid() } {
            return Err(io::Error::other("Expected owner-controlled path"));
        }
        Ok(m)
    }
    pub fn lock_down(path: &Path) -> io::Result<()> {
        owned(path)?;
        fs::set_permissions(path, fs::Permissions::from_mode(0o700))
    }
    pub fn owner_only(path: &Path) -> Result<(), String> {
        let m = owned(path).map_err(|e| e.to_string())?;
        if m.mode() & 0o7777 != 0o700 {
            return Err("Expected mode 0700".into());
        }
        Ok(())
    }
}

use crate::state::Root;
pub fn interpreter() -> io::Result<PathBuf> {
    Ok(home()?.join(".local/share/keebzy-runtime/bin/python3"))
}
pub fn runtime_installed() -> bool {
    interpreter().is_ok_and(|py| {
        py.is_file()
            && py
                .parent()
                .and_then(Path::parent)
                .is_some_and(|p| p.join(".keebzy-runtime").is_file())
    })
}
pub fn companion(root: &Root) -> io::Result<std::process::Command> {
    let mut cmd = std::process::Command::new(interpreter()?);
    cmd.current_dir(&root.0)
        .args(["-I", "-B", crate::desktop::HELPER]);
    Ok(cmd)
}
pub fn live(root: &Root, v: &serde_json::Value) -> bool {
    let Some(pid) = v["pid"]
        .as_i64()
        .and_then(|p| i32::try_from(p).ok())
        .filter(|p| *p > 1)
    else {
        return false;
    };
    // SAFETY: signal zero only checks for a live, accessible process.
    if unsafe { libc::kill(pid, 0) } != 0
        || v["heartbeat_ms"]
            .as_u64()
            .is_none_or(|t| t.abs_diff(crate::state::now_ms()) > 750)
    {
        return false;
    }
    let Ok(file) = fs::File::open(root.state("overlay.lock")) else {
        return false;
    };
    matches!(file.try_lock_shared(), Err(fs::TryLockError::WouldBlock))
}
