//! Agent colors shared by the extension, MCP processes and desktop overlay.
//! Each agent gets a random usable color on first encounter, stored under
//! state/colors with the owner's optional choice. Records are small one-file
//! documents so concurrent processes never clobber another agent's color.
use crate::state::{self, Root};
use serde_json::{json, Value};
use std::{collections::BTreeMap, fs, io, io::Write, path::PathBuf, time::Duration};

/// Chrome's usable tab-group colors (its grey group is intentionally absent).
pub const PALETTE: [&str; 8] = [
    "blue", "purple", "cyan", "green", "orange", "pink", "yellow", "red",
];

pub fn usable(color: &str) -> bool {
    PALETTE.contains(&color)
}

fn normalize(label: &str) -> String {
    label.trim().to_lowercase()
}

/// Stable record stem and the `agentKey` published in activity files.
pub fn key(label: &str) -> String {
    state::sha256_hex(normalize(label).as_bytes())
}

/// A display-safe agent label from the extension or an activity document.
pub fn clean_label(raw: &str) -> Option<String> {
    let text: String = raw.chars().filter(|c| !c.is_control()).collect();
    let text: String = text.trim().chars().take(80).collect();
    (!text.is_empty()).then_some(text)
}

fn dir(root: &Root) -> PathBuf {
    root.state("colors")
}

fn path(root: &Root, label: &str) -> PathBuf {
    dir(root).join(format!("{}.json", key(label)))
}

#[derive(Clone, Debug)]
struct Record {
    agent: String,
    label: String,
    auto: String,
    chosen: Option<String>,
    updated_ms: u64,
}

fn parse(value: &Value) -> Option<Record> {
    let label = value["label"]
        .as_str()
        .map(str::trim)
        .filter(|s| !s.is_empty())?;
    let auto = value["auto"].as_str().filter(|c| usable(c))?;
    let chosen = value["chosen"]
        .as_str()
        .filter(|c| usable(c))
        .map(str::to_owned);
    let agent = value["agent"]
        .as_str()
        .map(normalize)
        .filter(|s| !s.is_empty())
        .unwrap_or_else(|| normalize(label));
    let updated_ms = value["updated_ms"].as_u64().unwrap_or(0);
    Some(Record {
        agent,
        label: label.to_owned(),
        auto: auto.to_owned(),
        chosen,
        updated_ms,
    })
}

fn read(root: &Root, label: &str) -> Option<Record> {
    let bytes = fs::read(path(root, label)).ok()?;
    let value: Value = serde_json::from_slice(&bytes).ok()?;
    parse(&value)
}

fn body(record: &Record) -> String {
    json!({
        "agent": record.agent,
        "label": record.label,
        "auto": record.auto,
        "chosen": record.chosen,
        "updated_ms": record.updated_ms,
    })
    .to_string()
}

fn records(root: &Root) -> Vec<Record> {
    let Ok(entries) = fs::read_dir(dir(root)) else {
        return Vec::new();
    };
    let mut list = Vec::new();
    for entry in entries.flatten() {
        let path = entry.path();
        if path.extension().and_then(|e| e.to_str()) != Some("json") {
            continue;
        }
        let Ok(bytes) = fs::read(&path) else {
            continue;
        };
        let Ok(value) = serde_json::from_slice::<Value>(&bytes) else {
            continue;
        };
        if let Some(record) = parse(&value) {
            list.push(record);
        }
    }
    list
}

fn effective(record: &Record) -> &str {
    record.chosen.as_deref().unwrap_or(&record.auto)
}

fn write(root: &Root, record: &Record) -> io::Result<()> {
    fs::create_dir_all(dir(root))?;
    let target = path(root, &record.label);
    let bytes = body(record);
    // Windows readers without FILE_SHARE_DELETE can briefly block replacement.
    // Keep the previous record intact and bound the wait for owner changes.
    #[cfg(windows)]
    for delay in [10, 20, 40, 80] {
        match state::write_atomic(&target, bytes.as_bytes()) {
            Err(e) if matches!(e.raw_os_error(), Some(5 | 32 | 33)) => {
                std::thread::sleep(Duration::from_millis(delay));
            }
            result => return result,
        }
    }
    state::write_atomic(&target, bytes.as_bytes())
}

// Publish the first assignment without replacing a competing writer. Using
// a hard link on Windows can leave the new record temporarily delete-pending
// when another process has the temporary name open during cleanup.
#[cfg(windows)]
fn publish_new(tmp: &std::path::Path, target: &std::path::Path) -> io::Result<()> {
    use std::os::windows::ffi::OsStrExt;
    use windows_sys::Win32::Storage::FileSystem::MoveFileW;

    let wide = |p: &std::path::Path| p.as_os_str().encode_wide().chain([0]).collect::<Vec<_>>();
    let from = wide(tmp);
    let to = wide(target);
    // SAFETY: both nul-terminated buffers live through the synchronous call.
    if unsafe { MoveFileW(from.as_ptr(), to.as_ptr()) } == 0 {
        return Err(io::Error::last_os_error());
    }
    Ok(())
}

#[cfg(not(windows))]
fn publish_new(tmp: &std::path::Path, target: &std::path::Path) -> io::Result<()> {
    fs::hard_link(tmp, target)
}

/// Publish a complete temporary file without replacing a concurrent record.
fn create(root: &Root, record: &Record) -> io::Result<bool> {
    let dir = dir(root);
    fs::create_dir_all(&dir)?;
    let target = path(root, &record.label);
    let tmp = dir.join(format!(
        ".{}-{}.tmp",
        key(&record.label),
        state::random_hex(4)
    ));
    fs::write(&tmp, body(record))?;
    let result = match publish_new(&tmp, &target) {
        Ok(()) => Ok(true),
        Err(e) if e.kind() == io::ErrorKind::AlreadyExists => Ok(false),
        Err(e) if e.kind() == io::ErrorKind::Unsupported => {
            match fs::OpenOptions::new()
                .write(true)
                .create_new(true)
                .open(&target)
            {
                Ok(mut file) => file.write_all(body(record).as_bytes()).map(|_| true),
                Err(e) if e.kind() == io::ErrorKind::AlreadyExists => Ok(false),
                Err(e) => Err(e),
            }
        }
        Err(e) => Err(e),
    };
    let _ = fs::remove_file(&tmp);
    result
}

fn index(color: &str) -> Option<usize> {
    PALETTE.iter().position(|c| *c == color)
}

fn random_index(len: usize) -> usize {
    let mut bytes = [0u8; 4];
    if getrandom::fill(&mut bytes).is_ok() {
        (u32::from_le_bytes(bytes) as usize) % len
    } else {
        (state::now_ms() as usize) % len
    }
}

/// Pick an automatic color: avoid colors other agents are using now, then
/// prefer colors assigned least often overall, breaking ties randomly.
fn choose(root: &Root, label: &str, avoid: &[String]) -> &'static str {
    let own = key(label);
    let mut active = [0u32; 8];
    for color in avoid {
        if let Some(i) = index(color) {
            active[i] += 1;
        }
    }
    let mut used = [0u32; 8];
    for entry in fs::read_dir(dir(root)).into_iter().flatten().flatten() {
        let p = entry.path();
        if p.extension().and_then(|e| e.to_str()) != Some("json") {
            continue;
        }
        let Some(stem) = p.file_stem().and_then(|s| s.to_str()) else {
            continue;
        };
        if stem == own {
            continue;
        }
        let Ok(bytes) = fs::read(&p) else {
            continue;
        };
        let Ok(value) = serde_json::from_slice::<Value>(&bytes) else {
            continue;
        };
        let Some(record) = parse(&value) else {
            continue;
        };
        if let Some(i) = index(effective(&record)) {
            used[i] += 1;
        }
    }
    let least_active = *active.iter().min().unwrap_or(&0);
    let least_used = PALETTE
        .iter()
        .enumerate()
        .filter(|(i, _)| active[*i] == least_active)
        .map(|(i, _)| used[i])
        .min()
        .unwrap_or(0);
    let finalists: Vec<&'static str> = PALETTE
        .iter()
        .enumerate()
        .filter(|(i, _)| active[*i] == least_active && used[*i] == least_used)
        .map(|(_, c)| *c)
        .collect();
    finalists[random_index(finalists.len())]
}

// The MCP clients and host are separate processes. Serialize only the first
// assignment so the next chooser sees the record just published. The OS
// releases the lock on close, including after a client crashes.
fn allocation_lock(root: &Root) -> io::Result<fs::File> {
    fs::create_dir_all(dir(root))?;
    let lock = fs::OpenOptions::new()
        .read(true)
        .write(true)
        .create(true)
        .truncate(false)
        .open(dir(root).join("allocation.lock"))?;
    lock.lock()?;
    Ok(lock)
}

fn ensure(root: &Root, label: &str, avoid: &[String]) -> Record {
    let label = label.trim();
    if let Some(record) = read(root, label) {
        return record;
    }
    let _guard = allocation_lock(root).ok();
    if let Some(record) = read(root, label) {
        return record;
    }
    let auto = choose(root, label, avoid).to_owned();
    let record = Record {
        agent: normalize(label),
        label: label.to_owned(),
        auto,
        chosen: None,
        updated_ms: state::now_ms(),
    };
    for _ in 0..4 {
        match create(root, &record) {
            Ok(true) => return record,
            Ok(false) => {
                if let Some(existing) = read(root, label) {
                    return existing;
                }
                std::thread::sleep(Duration::from_millis(2));
            }
            Err(_) => return record,
        }
    }
    // A corrupt leftover may block creation; replace it with a valid record.
    let _ = write(root, &record);
    read(root, label).unwrap_or(record)
}

/// Resolve an agent's current color, creating and persisting a random
/// automatic color on first encounter. `avoid` lists colors in use by other
/// simultaneous agents; existing records always keep their stored color.
pub fn resolve(root: &Root, label: &str, avoid: &[String]) -> String {
    effective(&ensure(root, label, avoid)).to_owned()
}

/// Current persisted color without creating a record.
pub fn effective_color(root: &Root, label: &str) -> Option<String> {
    read(root, label).map(|record| effective(&record).to_owned())
}

/// Whether the owner chose the current color rather than using Auto.
pub fn custom(root: &Root, label: &str) -> bool {
    read(root, label).is_some_and(|record| record.chosen.is_some())
}

/// Store the owner's chosen color. Unknown palette names are refused.
pub fn set_color(root: &Root, label: &str, color: &str) -> Result<String, &'static str> {
    if !usable(color) {
        return Err("bad_color");
    }
    let label = label.trim();
    if label.is_empty() {
        return Err("bad_agent");
    }
    let mut record = ensure(root, label, &[]);
    record.agent = normalize(label);
    record.label = label.to_owned();
    record.chosen = Some(color.to_owned());
    record.updated_ms = state::now_ms();
    write(root, &record).map_err(|_| "color_unavailable")?;
    Ok(color.to_owned())
}

/// Clear the owner's choice and keep the original automatic color.
pub fn reset_color(root: &Root, label: &str) -> Result<String, &'static str> {
    let label = label.trim();
    if label.is_empty() {
        return Err("bad_agent");
    }
    let mut record = ensure(root, label, &[]);
    record.agent = normalize(label);
    record.label = label.to_owned();
    record.chosen = None;
    record.updated_ms = state::now_ms();
    write(root, &record).map_err(|_| "color_unavailable")?;
    Ok(record.auto)
}

/// All records keyed by normalized agent label for the extension to cache.
pub fn snapshot(root: &Root) -> Value {
    let mut map = BTreeMap::new();
    for record in records(root) {
        map.insert(
            normalize(&record.label),
            json!({
                "label": record.label,
                "auto": record.auto,
                "color": effective(&record),
                "custom": record.chosen.is_some(),
            }),
        );
    }
    json!(map)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_root() -> Root {
        let root =
            Root(std::env::temp_dir().join(format!("keebzy-colors-{}", state::random_hex(8))));
        fs::create_dir_all(root.state("colors")).unwrap();
        root
    }

    fn cleanup(root: &Root) {
        let _ = fs::remove_dir_all(&root.0);
    }

    #[test]
    fn first_color_is_random_usable_stable_and_case_insensitive() {
        let root = temp_root();
        let first = resolve(&root, "Mystery MCP App", &[]);
        assert!(usable(&first), "{first}");
        assert_eq!(resolve(&root, "mystery mcp app", &[]), first);
        assert_eq!(
            effective_color(&root, "MYSTERY MCP APP").as_deref(),
            Some(first.as_str())
        );
        assert!(!custom(&root, "Mystery MCP App"));
        assert_eq!(key("Mystery MCP App").len(), 64);
        let saved: Value =
            serde_json::from_slice(&fs::read(path(&root, "Mystery MCP App")).unwrap()).unwrap();
        assert_eq!(saved["auto"], first);
        assert_eq!(saved["chosen"], Value::Null);
        cleanup(&root);
    }

    #[test]
    fn automatic_colors_spread_across_agents_and_avoid_active_ones() {
        let root = temp_root();
        let mut seen = std::collections::BTreeSet::new();
        for i in 0..PALETTE.len() {
            let color = resolve(&root, &format!("Agent {i}"), &[]);
            assert!(usable(&color));
            assert!(
                seen.insert(color.clone()),
                "duplicate historical assignment: {color}"
            );
        }
        let ninth = resolve(&root, "Agent 9", &[]);
        assert!(usable(&ninth));

        let active_root = temp_root();
        let a = resolve(&active_root, "Active A", &[]);
        let b = resolve(&active_root, "Active B", std::slice::from_ref(&a));
        assert_ne!(a, b);
        let ab = [a.clone(), b.clone()];
        let c = resolve(&active_root, "Active C", &ab);
        assert_ne!(c, a);
        assert_ne!(c, b);
        // When every palette color is active, a usable least-used color is still chosen.
        let all: Vec<String> = PALETTE.iter().map(|c| (*c).to_owned()).collect();
        let crowded = resolve(&active_root, "Active Crowd", &all);
        assert!(usable(&crowded));
        cleanup(&root);
        cleanup(&active_root);
    }

    #[test]
    fn chosen_color_overrides_auto_and_reset_restores_original_auto() {
        let root = temp_root();
        let auto = resolve(&root, "Claude Code", &[]);
        let chosen = if auto == "pink" { "red" } else { "pink" };
        assert_eq!(set_color(&root, "Claude Code", chosen).unwrap(), chosen);
        assert_eq!(resolve(&root, "Claude Code", &[]), chosen);
        assert!(custom(&root, "Claude Code"));
        // An explicit choice may match another agent and is never reassigned.
        assert_eq!(set_color(&root, "Other", chosen).unwrap(), chosen);
        assert_eq!(resolve(&root, "Other", &[]), chosen);
        let record: Value =
            serde_json::from_slice(&fs::read(path(&root, "Claude Code")).unwrap()).unwrap();
        assert_eq!(record["auto"], auto);
        assert_eq!(record["chosen"], chosen);
        assert_eq!(reset_color(&root, "Claude Code").unwrap(), auto);
        assert_eq!(resolve(&root, "Claude Code", &[]), auto);
        assert!(!custom(&root, "Claude Code"));
        assert_eq!(set_color(&root, "Claude Code", "grey"), Err("bad_color"));
        cleanup(&root);
    }

    #[test]
    fn simultaneous_new_agents_share_the_palette_without_duplicates() {
        let root = temp_root();
        let start = std::sync::Barrier::new(PALETTE.len());
        let colors = std::thread::scope(|s| {
            let readers: Vec<_> = (0..PALETTE.len())
                .map(|i| {
                    let label = format!("Agent {i}");
                    let (root, start) = (&root, &start);
                    s.spawn(move || {
                        start.wait();
                        resolve(root, &label, &[])
                    })
                })
                .collect();
            readers
                .into_iter()
                .map(|r| r.join().unwrap())
                .collect::<std::collections::BTreeSet<_>>()
        });
        cleanup(&root);
        assert_eq!(colors.len(), PALETTE.len());
    }

    #[test]
    fn concurrent_first_encounters_agree_on_one_saved_color() {
        let root = temp_root();
        let start = std::sync::Barrier::new(8);
        let colors = std::thread::scope(|s| {
            let readers: Vec<_> = (0..8)
                .map(|_| {
                    s.spawn(|| {
                        start.wait();
                        resolve(&root, "New app", &[])
                    })
                })
                .collect();
            readers
                .into_iter()
                .map(|r| r.join().unwrap())
                .collect::<Vec<_>>()
        });
        let saved = effective_color(&root, "New app").unwrap();
        cleanup(&root);
        assert!(colors.iter().all(|c| c == &saved));
    }

    #[cfg(windows)]
    #[test]
    fn owner_choice_survives_brief_windows_replace_lock() {
        use std::os::windows::fs::OpenOptionsExt;

        let root = temp_root();
        let name = "Locked agent";
        let auto = resolve(&root, name, &[]);
        let choice = if auto == "green" { "purple" } else { "green" };
        // A temporary reader allows reads and writes but not rename/delete.
        let reader = fs::OpenOptions::new()
            .read(true)
            .share_mode(1 | 2)
            .open(path(&root, name))
            .unwrap();
        let unlock = std::thread::spawn(move || {
            std::thread::sleep(Duration::from_millis(35));
            drop(reader);
        });
        let result = set_color(&root, name, choice);
        unlock.join().unwrap();
        let saved = effective_color(&root, name);
        cleanup(&root);
        assert_eq!(result.as_deref(), Ok(choice));
        assert_eq!(saved.as_deref(), Some(choice));
    }

    #[test]
    fn snapshot_reports_labels_colors_and_choice() {
        let root = temp_root();
        let auto = resolve(&root, "Claude Code", &[]);
        let chosen = if auto == "cyan" { "yellow" } else { "cyan" };
        set_color(&root, "Claude Code", chosen).unwrap();
        let snap = snapshot(&root);
        assert_eq!(snap["claude code"]["label"], "Claude Code");
        assert_eq!(snap["claude code"]["color"], chosen);
        assert_eq!(snap["claude code"]["custom"], true);
        assert_eq!(snap["claude code"]["auto"], auto);
        cleanup(&root);
    }

    #[test]
    fn corrupt_record_is_replaced_with_a_usable_color() {
        let root = temp_root();
        let file = path(&root, "Broken");
        fs::write(&file, b"{not json").unwrap();
        let color = resolve(&root, "Broken", &[]);
        assert!(usable(&color));
        let saved: Value = serde_json::from_slice(&fs::read(&file).unwrap()).unwrap();
        assert_eq!(saved["auto"], color);
        cleanup(&root);
    }
}
