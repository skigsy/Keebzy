[Keebzy](../README.md) · [Setup](setup.md) · [How it works](architecture.md) · **Reference**

# Keebzy reference

**[macOS and Linux source setup, tools and removal](unix.md)** · This reference covers Windows x64 **0.6.0**.

[Modes](#choose-how-agents-work) · [Sessions](#running-several-agents) · [Chrome](#browser-tools) · [Windows](#windows-apps) · [Privacy](#access-and-local-data) · [Commands](#commands) · [Removal](#upgrade-or-remove)

## Start with an agent

Follow [INSTALL.md](../INSTALL.md). Give your AI app the one-chat request at the top of [README.md](../README.md) to install Keebzy, connect Chrome (paired extension or zero-extension Direct CDP) and desktop control, and wire up your apps.

## Setup modes

Choose just the access you need. Browser control uses Chrome 116+ (extension) or Chrome 144+ (Direct CDP). Desktop control needs an interactive, non-elevated Windows session. A combined installation runs Chrome and desktop tools seamlessly through one MCP server.

| Choice | Command | Access |
| --- | --- | --- |
| Both (default) | `keebzy install` | Chrome and Windows through one MCP server |
| Both (Direct CDP) | `keebzy install both --browser cdp` | Direct Chrome CDP (no extension) + Windows |
| Browser only | `keebzy install browser` | Chrome only (add `--browser cdp` for Direct CDP) |
| Desktop only | `keebzy install desktop` | Windows UI Automation only |

Re-running `keebzy install` upgrades an existing install in place while preserving mode, pairing, and Stop state. Inspect local choices with `keebzy config`. Use `config set protected-apps example.exe`, `config set blocked-sites example.org`, `config set browser-transport cdp|extension`, or `config set cdp-url ws://127.0.0.1:9222/...`. Keep settings, pairing data and the installation root private.

<a id="setup-commands-what-the-agent-runs"></a>

## Build from source

For source builds, use a standard Windows x64 account, stable Rust with the MSVC toolchain, and Visual Studio Build Tools with **Desktop development with C++** and a Windows SDK. The C compiler builds bundled SQLite. Building the embedded desktop helper also requires the .NET Framework 4.x compiler. Run `cargo fetch --locked` once before an offline build. Browser modes also need Google Chrome 116 or newer. Use PowerShell 7 and Node 24 for the release scripts. For deterministic builds include the Visual Studio Roslyn compiler component.

From the checkout, build the executable and check the requested mode (`browser`, `desktop` or `both`). Before installing, review [access and local data](#access-and-local-data). Browser control can read and change HTTP and HTTPS pages in the paired Chrome profile. Try a dedicated profile first.

```powershell
.\scripts\build-release.ps1
.\dist\keebzy.exe install both --json
```

The release script links the C runtime statically and stages `dist\keebzy.exe`, `INSTALL.md`, `install.ps1`, `install.sh`, docs and `LICENSE`, so the installed copy needs no Visual C++ runtime DLL or external runtime. If you prefer building directly, `cargo build --release --locked` produces `target\release\keebzy.exe`.

For extension browser access, open `chrome://extensions` → Developer mode → **Load unpacked** with the returned `extension_dir`. For Direct CDP, open `chrome://inspect/#remote-debugging` and enable remote debugging. Then add the returned `mcp` entry to your AI client:

```json
{"mcpServers": {"keebzy": {"command": "C:\\Users\\you\\AppData\\Local\\Keebzy\\keebzy.exe", "args": ["mcp"]}}}
```

Add `"--client", "Name"` to `args` (or set `KEEBZY_CLIENT`) to choose the name shown while it works. Otherwise Keebzy shows the product name for clients it recognizes, such as Claude Code, Codex, Cursor, VS Code, Windsurf, Cline, Gemini CLI, Antigravity and T3 Code, and the reported name for anything else.

Run `& "$env:LOCALAPPDATA\Keebzy\keebzy.exe" doctor` in PowerShell to check adapters, private state, browser connectivity, and the MCP tool list.

[Verify the connection in the active conversation](../INSTALL.md#step-4--verify-honestly-and-wrap-up) before reporting success.

## Choose how agents work

Keebzy starts in **Copilot**. Choose a default in the owner controls or CLI, set a preference for an integration or override one session. The session wins, then the integration, then your default. Use `inherit` to clear an override.

| Mode | What happens |
| --- | --- |
| **Autopilot** | Keebzy runs authorized actions without asking you to approve them, including submissions, verified sequences and observed non-pinned tab cleanup. OS prompts, site permissions, blocked targets, protected windows and secret masking still apply. |
| **Copilot** | Review consequential actions. For a named cleanup, check the profile and remaining names. **Allow once** covers one item and its matching dialog. **Allow all** covers the displayed list, even when the agent works through it one item at a time. Revoke the rest at any time. |
| **Passenger** | Agents can inspect permitted open pages and windows and report what they find. They cannot navigate, type, click, edit or submit. |

**Allow all pending** applies only to requests shown in that queue. Later requests stay pending. Closing the review leaves it undecided. Stop and Esc remain available in every mode. After a disconnect or a change in authority, check what happened before continuing. Never repeat an uncertain write.

For a named set, start with a fresh snapshot. Supply `click.task` with the operation (`delete`, `archive`, `export` or `send`), exact `items` and the intended `destination` where relevant. For a delivery, list the exact attachment names. Use `preflight: true` to check the proposal without dispatch. Resolve partial or ambiguous observations before continuing. Reuse fresh `after` results. Use single clicks for commitments, `fill_form` for static fields and `run_verified` for predictable ordinary transitions.

### Native mode and settings CLI

Use `keebzy.exe` directly under the account that installed Keebzy to inspect or change modes, UI settings, and badge colors:

```powershell
# Inspect current mode and settings
keebzy mode show default
keebzy settings show --json

# Change mode immediately (default, integration, or session)
keebzy mode set autopilot default
keebzy mode set copilot integration codex
keebzy mode set autopilot session <uuid>
keebzy mode set inherit session <uuid>

# Change UI settings, agent badge colors, and auto colors
keebzy settings set minimal true
keebzy settings set hideCursors false
keebzy settings set randomize true
keebzy settings set bottom false
keebzy settings set reducedMotion false
keebzy settings badge <64-hex-agent-key> cyan
keebzy settings shuffle
```

Every direct change writes atomically to local state, logs to `state/owner-audit.jsonl`, preserves existing Stop holds, and never auto-approves pending reviews.

## Running several agents

Keebzy coordinates clients that use this installation regardless of the agent app. Use one `keebzy mcp` process per independent agent when possible. All clients share one installation. The paired browser accepts up to 16 simultaneous connections, and background Windows UI Automation runs concurrently across separate windows.

If your integration shares a process across conversations, pass a stable opaque conversation ID in every `tools/call` request inside `params._meta`:

```json
{"_meta":{"keebzy.dev/session":"conversation-42","keebzy.dev/client":"Research assistant"}}
```

Use distinct IDs of 1–128 UTF-8 bytes without surrounding whitespace or control characters. Never use credentials as IDs. Send `notifications/keebzy/session_closed` with the same metadata when done. Idle multiplexed conversations release their peer after 15 minutes.

To show a task name above the client name, pass `keebzy.dev/taskTitle` in `_meta` or set `KEEBZY_TASK_TITLE` for a dedicated process. Web pages only see a generic activity label and the agent name on the cursor.

Each connection gets its own tabs, grouped under its name in its own color from the eight Chrome tab-group colors. Colors persist under `state/colors` across reconnects and upgrades. Change a color in the Keebzy popup or the desktop overlay. Agents work on different tabs in parallel; a conflicting request on the same shared tab gets `tab_busy` before any action is sent.

## Browser tools

A `control_offline` result means Keebzy could not verify saved control state. A `read_interrupted` result means a read lost its connection without sending input.

An open or navigation has a 20-second load wait. The ordinary check after an action shares one 10-second budget between settling and any late navigation. If the document is still loading, use `wait_for` rather than repeating the action.

For an ordinary click, Keebzy waits up to 750 ms when the observed control is briefly covered, detached or disabled, verifying it is still the exact same control on the same document. Form submission rechecks recorded field values right before clicking Submit.

Tools: `list_pages`, `new_page`, `navigate_page`, `take_snapshot`, `wait_for`, `click`, `fill`, `type_text`, `fill_form`, `run_verified`, `hover`, `scroll`, `go_back`, `reload_page`, `screenshot`, `press_key`, `close_page`, `presence_finish`, and `resume_control`.

- **Few round trips:** `new_page`, `navigate_page`, `click`, `fill`, `type_text`, `fill_form`, `hover`, `press_key`, `go_back` and `reload_page` wait for the page to load or settle and return it in `after` (trimmed to 150 controls and 4,000 characters), counting as a fresh observation.
- **`fill_form`:** Fills up to 30 fields in order and can click a submit button in one call. On failure it stops immediately and reports exactly which fields were already filled.
- **`take_snapshot`:** Reads visible text and controls from the main document, open shadow roots and same-origin frames. Use `offset`/`limit` (up to 300 controls) and `textOffset`/`textLimit` (up to 20,000 characters) for large pages, or `controlQuery` (+ `controlExact` / `controlRole`) to fetch one unique control immediately at load.
- **`atLoad` and `afterText`:** Pass `atLoad: true` on `new_page`, `navigate_page` or `reload_page` to skip the extra quiet wait. Pass `afterText` on `click` or `fill_form` to finish early when distinctive new text appears.
- **`screenshot`:** Captures an active tab without switching focus (requires all-sites permission), or an exact observed tab when `allowDebugger: true` is passed. In `both` mode, pass `pageId` for Chrome or `window` for a desktop window.
- **`trusted: true` and canvas clicks:** Reserve `trusted: true` on `click` / `press_key` for known trusted-only controls, or canvas clicks paired with `visual: {captureId, x, y}` from a fresh debugger screenshot.
- **`close_page`:** Closes tabs opened by this connection or orphaned tabs after observing them. For an observed, inactive, unpinned, ungrouped, silent pre-existing tab, pass exact `expectedTitle` (Copilot requests approval; Autopilot closes directly).
- **`presence_finish`:** Pass only tabs opened by this session in `resultPages`, `handoffPages` and `temporaryPages`. Closes listed temporary pages and collapses owned inactive groups.

Cross-origin frames, `chrome://` pages, local files and file uploads are not supported. Optional `blocked-sites` excludes matching host names and subdomains.

## Windows apps

Windows desktop control uses UI Automation through the embedded `KeebzyDesktop.exe` helper.

- **Parallel background UIA:** `get_window_state`, `desktop_action` (`invoke`, `set_value`, `scroll`), and `desktop_fill` lock per window (`HWND`) with per-window generation barriers. Multiple agents can read and edit **different Windows apps simultaneously** without invalidating each other’s observations or stealing foreground focus from you. Conflicting writes to the *same* window serialize cleanly and invalidate stale observations for that window only.
- **Foreground seat:** Physical `click`, `press_key`, `focus_window`, and `clipboard_write` serialize on the shared foreground seat. Physical `click` and `press_key` require the target window in the foreground (`focus_window` first).
- **Combined mode:** With `both` installed, Chrome and Windows tools work side by side in the same conversation with zero manual handoff — observations on Chrome and Windows stay independent, and Stop/Esc invalidates both.
- **Tools:** `list_windows`, `get_window_state`, `desktop_action`, `desktop_fill`, `focus_window`, `screenshot`, `press_key`, `clipboard_write`, `run_verified`, and `resume_control`.
- **Safety:** Elevated windows, password managers (`protected-apps`), password controls and sensitive fields stay excluded or masked. Single-use tokens prevent replaying stale actions.

### Verified actions

Use `after` before requesting another snapshot. For predictable changing controls (1–6 steps), use `run_verified` with `pageId` (Chrome) or `window` (Windows), the latest `first` token, and an exact `expect` control name or `expectText` line per step. In Copilot, consequential buttons still require single-action review; in Autopilot, ordinary non-sensitive buttons run end to end. If a result is partial, inspect `completed` and `uncertain` and never replay uncertain input.

### Clipboard

After a current desktop window observation, `clipboard_write` replaces the Windows clipboard with supplied plain text only. It never reads clipboard contents, transfers files/images, or pastes.

## Access and local data

Use a dedicated Chrome profile for the first trial. The connected agent receives page text, URLs, controls, screenshots or accessible desktop content. Keebzy masks recognized password, verification code, API key, PIN, payment and similar fields and refuses automated fills of recognized secrets.

The installation’s private `state` directory stores pairing, Control/Stop state, mode policy, agent colors (`state/colors`), per-window generation markers (`state/gen`), and a local SQLite WAL audit log (`state/audit.sqlite`, pruned to 30 days / 10,000 events). No page text, typed values, URLs, screenshots or raw errors are logged.

### Local performance records

`keebzy doctor --json` includes `host_failures_7d`, summarizing closed failure categories from the last seven days in `audit.sqlite` without storing page content or error details.

## While it works

![Windows activity controller](media/desk.png)

![Active agents and color choices](media/agent-colors.png)

- The Chrome cursor and label belong to that tab. Use the extension popup for pairing, site access, modes and activity.
- One floating controller stays on screen while agents work and fades to the tray when idle. Right-click to move it, open settings or stop all work.
- **Stop all** or **Esc** interrupts work across Chrome and Windows and survives restarts.
- **Resume** on the controller, in the popup, or via `resume_control` (only on a new explicit owner request) clears Stop; agents must observe again before acting.
- To switch Chrome profiles, load the extension in the other profile and click **Use this profile instead**.

## Upgrade or remove

Close active work and the paired browser profile, then run `upgrade` from the new executable:

```powershell
.\dist\keebzy.exe upgrade
```

`upgrade` preserves pairing, modes, colors, Stop state and audit history, replaces the executable, embedded helper and extension files, and rolls back automatically on failure.

To remove, remove the extension in `chrome://extensions` (or via **Remove** in the popup), run `& "$env:LOCALAPPDATA\Keebzy\keebzy.exe" remove`, and remove the `keebzy` entry from your MCP client.

## Commands

| Command | What it does |
| --- | --- |
| `plan [browser\|desktop\|both] [--json]` | Shows what a mode needs here and what is missing. Changes nothing. |
| `setup [browser\|desktop\|both] [--root DIR] [--label NAME]` | Guided choice (when no mode is given) and install. |
| `install browser\|desktop\|both [--root DIR] [--label NAME]` | Installs only the selected routes. |
| `upgrade [--root DIR]` | Replaces the installed build, helper and extension files, preserving state. |
| `config [--root DIR]` / `config set protected-apps\|blocked-sites VALUE` | Shows or updates protected apps or blocked sites without reinstalling. |
| `mode [show] [scope]` / `mode set <mode> [scope]` | Reads or updates default, integration, or session control mode directly. |
| `settings [show]` / `settings set\|badge\|shuffle ...` | Reads or updates UI settings, agent badge colors, and auto colors directly. |
| `verify [--root DIR]` | Checks the install, helper hash, loaded extension version and client’s tool list. |
| `doctor [--root DIR]` | Runs verify plus state writability, bridge diagnostics and 7-day failure summary. |
| `clients` / `connect <client> [--allow]` / `disconnect <client>` | Lists detected MCP clients and safely patches or reverses their Keebzy entry. |
| `remove [--root DIR]` | Undoes the install. |
| `mcp [--client NAME]` | The unified MCP server your client starts. |

## Development

`cargo test --offline --locked` runs the unit and integration tests.

```powershell
$work = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
node tests/e2e/browser-windows.mjs target\release\keebzy.exe "$work\browser" browser
node tests/e2e/browser-windows.mjs target\release\keebzy.exe "$work\both" both
cargo build --offline --locked --features test-harness
node tests/e2e/desktop-windows.mjs target\debug\keebzy.exe "$work\desktop"
node tests/e2e/parallel-windows.mjs target\debug\keebzy.exe "$work\parallel"
```

`scripts/build-release.ps1` builds a statically linked deterministic Windows release executable and stages it with docs and `LICENSE`.

See [AGENTS.md](../AGENTS.md) for adapter rules.

## License

Keebzy is licensed under the [MIT License](../LICENSE).

The extension and the desktop helper include the [Inter](https://rsms.me/inter/) typeface by The Inter Project Authors, subset to Latin, under the SIL Open Font License 1.1 ([assets/fonts/OFL.txt](../assets/fonts/OFL.txt), shipped as `extension/inter-OFL.txt`).
