# Keebzy manual

Everything the [front page](../README.md) skips: setup commands, tools, settings, data handling and development. Your agent reads this during install, so you rarely need to.

**Status:** developer preview 0.3.0. Commands, tool names and local file formats may change between previews.

This preview supports **browser**, **desktop** and **both** on Windows. Desktop control requires an interactive, non-elevated x64 session with the .NET Framework compiler, Windows Forms and UI Automation. Run `plan` to check this machine. See [the architecture decision](adr/0001-architecture.md).

## Start with an agent

Paste the [one-prompt install](../README.md#install-in-one-prompt) into your agent's chat. The agent handles the build, setup, client configuration and verification. You answer its scope and privacy questions and do the Chrome **Load unpacked** step it prints.

## Setup commands (what the agent runs)

This preview ships as source. Use a standard Windows x64 account, stable Rust with the MSVC toolchain, and Visual Studio Build Tools with **Desktop development with C++** and a Windows SDK. The C compiler builds bundled SQLite. Browser modes also need Google Chrome 116 or newer. Your agent client must support local MCP servers over standard input and output.

Open PowerShell in the checkout. Build a self-contained executable once, check the mode you want, then install. Replace `browser` with `desktop` for Windows apps only or `both` for both routes.

Before installing, review [access and local data](#access-and-local-data). Browser control can read and change HTTP and HTTPS pages in the paired Chrome profile. Try a dedicated profile first. [Automatic coexistence](#external-controllers) checks local Muse session events when available. To skip external checks, append `--yield-to off` to both commands that select a mode.

```powershell
.\scripts\build-release.ps1
.\dist\keebzy.exe plan browser
```

The release script links the C runtime statically and stages `dist\keebzy.exe`, README and LICENSE, so the installed copy does not need a separate Visual C++ runtime DLL. If you prefer building directly, `cargo build --release --locked` produces `target\release\keebzy.exe`; use that path in place of `.\dist\keebzy.exe` below.

If the plan says **Ready**, install that same mode. Running `keebzy setup` without a mode walks through the same choice; `keebzy setup browser` installs the named mode directly. This creates a per-user installation in `%LOCALAPPDATA%\Keebzy`. Desktop setup builds a local helper from embedded source. Desktop-only installs skip Chrome registration and steps 1 and 2 below.

```powershell
.\dist\keebzy.exe setup browser
```

1. In the Chrome profile the agent should use, open `chrome://extensions`, turn on Developer mode, choose **Load unpacked** and select the printed `extension` folder.
2. Pin Keebzy. Its popup should say **Connected to this profile**. The first profile to connect is the paired one.
3. Add the printed MCP entry to your agent client, or let Keebzy patch a known client's config with a backup:
   ```powershell
   .\dist\keebzy.exe clients
   .\dist\keebzy.exe connect claude-code
   ```
   `connect` supports `claude-code`, `claude-desktop`, `cursor`, `windsurf`, `cline`, `vscode` and `codex`. Each edit is verified and leaves a `.keebzy.bak` beside the file. `--allow` with `claude-code` also adds `mcp__keebzy` to its permission allowlist so normal tools do not need a prompt on every call. `disconnect <client>` reverses the edit. For JSON clients the equivalent manual entry is:
   ```json
   {"mcpServers": {"keebzy": {"command": "C:\\Users\\you\\AppData\\Local\\Keebzy\\keebzy.exe", "args": ["mcp"]}}}
   ```
   Add `"--client", "Name"` to `args` (or set `KEEBZY_CLIENT`) to choose the name shown while it works. Otherwise Keebzy shows the product name for clients it recognizes, such as Claude Code, Codex, Cursor, VS Code, Windsurf, Cline, Gemini CLI, Antigravity and T3 Code, and the reported name for anything else.
4. Run `& "$env:LOCALAPPDATA\Keebzy\keebzy.exe" verify` in PowerShell. For a custom install, use the printed path. The installer leaves PATH unchanged. Verification checks the adapters, private state, loaded extension version and tool list. A successful install check can still show **Browser connected: no** when Chrome is closed. Open the paired profile, check the popup and run verification again. `keebzy doctor` runs the same checks with plain-language fixes for common problems.

For a first check, ask your agent to list open tabs with `list_pages` or, in desktop mode, list windows with `list_windows`. Neither needs to click or type. If your client cannot start Keebzy, check the command path and the `mcp` argument in its configuration.

## Running several agents

Keebzy coordinates clients that use this installation regardless of the agent app. New installations also [detect external controllers](#external-controllers) by default.

Use one `keebzy mcp` process per independent agent when possible. All clients can share one installation. Keebzy declares the read-only tools as read-only. Clients still control their own permissions; `keebzy connect claude-code --allow` adds the Claude Code allowlist rule. A noninteractive client may cancel a call that requires confirmation. The paired browser accepts up to 16 simultaneous connections. No additional background service or specific agent app is required. Idle multiplexed conversations release their peer after 15 minutes even without an explicit close notice.

If your integration shares a process across conversations, pass a stable opaque conversation ID in every `tools/call` request. This optional example belongs in `params`, outside the tool arguments.

```json
{"_meta":{"keebzy.dev/session":"conversation-42","keebzy.dev/client":"Research assistant"}}
```

Use distinct IDs of 1–128 UTF-8 bytes without surrounding whitespace or control characters. Never use credentials as IDs. The client label is optional and set on the first call. Labels are for display and local audit records. Send `notifications/keebzy/session_closed` with the same metadata when done. Each process accepts 16 conversations. Requests run in order within one conversation and independently between conversations. Without an ID all calls on a shared process belong to a single conversation. Use separate processes if the client cannot supply IDs.

Each connection gets its own tabs, grouped under its name in its own color. The first time an agent appears, Keebzy gives it a random color from the eight usable Chrome tab-group colors, preferring a color no other agent working at the same time is using. The automatic color and any color you choose are stored locally under `state/colors` and keep the same agent the same color across reconnects, restarts and upgrades, in the tab strip, the popup and the agents overlay. To change a color, open the Keebzy popup and click the colored dot next to an agent, then pick one of the colors or **Auto** to return to its automatic color. In the desktop overlay, expand the list and click an agent row to use the same palette. Two clients with the same name get distinct labels. Only the opener can close a tab. When the connection ends, its tabs stay open as ordinary tabs and its pending approvals close. If the opener disconnects or the native host restarts, those tabs become reclaimable for ten minutes: another connection can take a fresh snapshot and then close one. Standard MCP `notifications/cancelled` cancels the request and closes any approval it was waiting on; no late action is sent.

Agents can work on different tabs at the same time. On an existing shared tab, a conflicting request gets `tab_busy` before any action is sent. Take a snapshot before navigating a shared tab or using its controls. If another agent changes that tab, take a fresh snapshot. A full host returns `client_limit` before dispatch. Invalid or oversized tool arguments return `invalid_arguments` before reaching the browser or desktop.

### Browser tools

`list_pages`, `new_page`, `navigate_page`, `take_snapshot`, `click`, `fill`, `fill_form`, `close_page`, `hover`, `scroll`, `go_back`, `reload_page`, `screenshot`, `press_key` and `resume_control`.

- Built for few round trips. `new_page`, `navigate_page`, `click`, `fill`, `fill_form`, `hover`, `press_key`, `go_back` and `reload_page` wait for the page to load or go quiet, then return it in `after` (the same shape as `take_snapshot`, trimmed to 150 controls and 4,000 characters). That counts as a fresh observation, so an agent can open a page, fill it and confirm the result without separate snapshots. Results are compact JSON.
- `fill_form` fills up to 30 fields in order and can click a submit control in the same call. Each field gets the same checks as `fill`, including payment review. If a field fails, the call stops, nothing further is sent, and the error lists the fields already filled so the agent never fills them twice.

- `take_snapshot` reads visible text and controls from the main document, open shadow roots and same-origin frames. Use `offset`/`limit` (up to 300 controls per page) and `textOffset`/`textLimit` (up to 20,000 characters) for large pages. Password and payment values are hidden.
- `screenshot` returns an MCP image block. On the browser route it briefly brings the tab forward, captures the visible tab and restores the previous tab. The `<all_urls>` host permission is used for this capture; Keebzy still acts only on regular HTTP and HTTPS tabs.
- `press_key` accepts a key or combination such as `Enter`, `Tab`, `Escape`, `ArrowDown` or `Ctrl+A`.
- Optional `blocked-sites` in [configuration](#commands) excludes matching host names (and subdomains) from listing and refuses actions on them.

Cross-origin frames, browser chrome pages (`chrome://`), local files and file uploads are not supported. Screenshots capture the visible viewport only.

### External controllers

New browser, desktop and combined installs use `--yield-to auto`. No extra app or service is required. Run `verify` to see the setting and current status. To change it without reinstalling, run `keebzy config set yield-to auto` (or `muse` or `off`); a running browser host applies the change on its next check.

- **auto** checks for cooperating Windows apps and reads local Muse for Windows diagnostics if present. A missing Muse installation is normal. An incomplete line at the end of the log is buffered until it finishes and never counts as an error.
- **muse** adds a strict requirement for readable Muse diagnostics. Missing diagnostics block writes.
- **off** skips both external checks and reads no Muse logs. Older installations with no setting retain this behavior. Keebzy still coordinates its own clients.

During a detected session (`peer_control`), agents can read. Keebzy refuses new writes and cancels pending reviews. If a check fails (`peer_unavailable`), resolve the error and verify again. Observe the target again after control returns. Keebzy never queues refused actions. Stop stays in effect until you explicitly resume.

**App developers** can create or open the named Windows event `Local\Keebzy.ExternalControl.v1` in the same interactive session before taking control. Hold a handle until the session ends, then close it. Keebzy checks for existence only. The event's set/reset state is irrelevant. Multiple apps can hold handles. This one-way signal asks Keebzy to yield and provides no exclusive lock between other controllers.

For Muse, Keebzy checks the local diagnostic log for session events and verifies the recorded Windows process. It keeps a file position and session identity in memory and writes no log lines to its audit database. A matching end or process exit releases the block. The format observed in Muse 6.33 can change. A missed end can keep writes blocked until Muse exits.

Independent apps that send no recognizable signal can go undetected. A foreground change during desktop review cancels that action. Brief sessions between checks can be missed and an action already sent may finish. Finish unsupported control sessions before sharing the desktop.

## Windows apps

- Start with `list_windows`, then use `get_window_state` on a returned window. Use `desktop_action` on one fresh element, or `desktop_fill` to set several plain text fields and optionally press one button (such as Save) under a single review. Both return the window afterwards in `after`, with fresh element tokens for the next step, so no extra read is needed. Window and element tokens belong to that conversation. Observations for up to six windows can stay current at once (each for a minute). Elevated windows, protected apps, password controls and inaccessible UI are unavailable. Password managers are protected by default; customize the list with `keebzy config set protected-apps NAME,...`.
- `get_window_state` returns names, roles, action flags, current text values (hidden for password and recognized secret fields), checkbox state and selection state.
- Desktop actions are `invoke`, `set_value`, `click` and `scroll` (on a scrollable element, or use the window token as the element to scroll the window). Physical `click` and `press_key` require the target window to be in the foreground; use `focus_window` first. `screenshot` captures the observed window as an MCP image block.
- The desktop bar sits on the target window's monitor and scales with its DPI. The first write asks for approval with **Allow once** or **Allow 5 min**. After **Allow 5 min**, ordinary non-sensitive actions in that conversation run without another click for five minutes while the bar stays visible; Stop or Esc still ends control immediately and recognized secret fields still ask each time. Reviews close after 45 seconds without a choice. Only one desktop dispatch runs at a time, but multiple conversations may have reviews open at once.
- After `input_busy`, a stale token or an interrupted action, inspect the window again. Never replay an uncertain action. If the helper exits, start again with `list_windows`.
- Combined mode starts in the browser. `list_windows` switches that conversation to the desktop, and `list_pages` or `take_snapshot` switch it back; `desktop_handoff` with `to` set to `desktop` or `browser` also switches explicitly. Every switch invalidates the earlier route's observations, so read again before acting there. Changing routes grants no access and never clears a Stop.

## Access and local data

Use a dedicated Chrome profile for the first trial. The extension can read and change HTTP and HTTPS pages in its paired profile, group tabs, capture screenshots of the active tab and connect to the local app. Browser setup registers a native messaging host for the current Windows user. Only enable trusted MCP clients. Labels identify what a client calls itself and do not establish their identity.

The connected agent receives page text, URLs, controls, screenshots or accessible desktop content. Your client may send tool results to its provider. Keebzy masks recognized password, verification code, API key, PIN, payment and similar fields. Enter credentials and codes yourself. The browser adapter refuses automated fills of recognized secrets. Plain text that a page displays, custom controls and unmarked fields can still expose private information. Keep secrets out of agent prompts, labels and sessions.

The installation's private `state` directory stores pairing, connection and Stop data, each agent's automatic and chosen color under `state/colors`, and a local SQLite audit log. The log records timestamps, process and client labels, operations and outcomes. Each write drops records older than 30 days and keeps at most the newest 10,000 events. An idle installation keeps its last log until the next write or removal. Removal deletes this directory. Remove the extension separately to clear its profile data. Tabs opened by agents stay in Chrome, and changes made in apps or on websites remain.

## While it works

- The page notice names the agent. The badge counts clients working now or within the last 15 seconds. The popup lists live activity with the page title when available; click a row to bring that tab forward, or click the colored dot to choose or reset that agent's color.
- Desktop and combined installs also show one always-on-top **agents overlay** at the top of the main screen while any agent works. It lists every conversation in this installation, browser and desktop alike, with the same color as its tab group, what it is doing and the page or window title. Click it for the full list; click an agent row to choose one of the eight colors or **Auto**. It never takes focus, publishes no URLs or typed values, hides after a minute without activity and exits shortly after the last client closes.
- **Stop** or **Esc** while the desktop bar is visible, **Stop all** on the agents overlay, **Stop** in the page notice, **Esc** on that page or **Stop all agents** in the popup stops every agent at once. **Resume** on the overlay responds only to your own mouse. The hold survives restarts and upgrades. An action already sent to an app may still finish. Check its effect before doing anything else.
- **Enable new work** in the popup lets agents continue. An agent can also call `resume_control` when you ask it to. Either way it must observe the active route again before acting.
- Recognized card fields, payment form submissions and common checkout buttons ask for **Allow once** or **Deny** in a small extension window (keys `Y` and `N` work). Closing the prompt or waiting 45 seconds denies the request. The adapter rechecks the control and page when you approve. These checks rely on form metadata and common labels, so custom or translated flows can go unrecognized. Check the site and amount yourself.
- To use a different Chrome profile, load the extension there and press **Use this profile instead**.

## Upgrade or remove

Close active work and the paired browser profile, then run the installed command:

```powershell
& "$env:LOCALAPPDATA\Keebzy\keebzy.exe" upgrade
```

`upgrade` keeps pairing, the Stop hold and audit history, replaces the executable and helper, refreshes extension files and checks the Chrome registration. When the running copy upgrades itself, the new executable replaces the running copy a few seconds after the command exits. Restart MCP clients afterwards. Reopen the paired profile; if Chrome kept the previous extension build loaded, press Reload on Keebzy in `chrome://extensions`. `verify` reports any mismatch between the loaded extension and the installed host. To change a setting during an upgrade, append `--yield-to auto`, `muse` or `off`.

To remove, use **Remove** in the popup or remove the card in `chrome://extensions`. Then run `& "$env:LOCALAPPDATA\Keebzy\keebzy.exe" remove` from PowerShell (or use the printed custom path), and delete the `keebzy` entry from your client. `remove` undoes everything `install` recorded, including the browser registration. Removal clears the local audit history, pairing and Stop state. Keep clients disconnected until you are ready for new work.

## Commands

| Command | What it does |
| --- | --- |
| `plan [browser\|desktop\|both] [--yield-to auto\|muse\|off] [--json]` | Shows what a mode needs here and what is missing. Changes nothing. |
| `setup [browser\|desktop\|both] [--root DIR] [--label NAME] [--yield-to …]` | Guided choice (when no mode is given) and install. |
| `install browser\|desktop\|both [--root DIR] [--label NAME] [--yield-to …]` | Installs only the selected adapters. |
| `upgrade [--root DIR] [--yield-to …]` | Replaces the installed build and extension files, preserving state. |
| `config [--root DIR]` / `config set yield-to\|protected-apps\|blocked-sites VALUE` | Shows or updates settings without reinstalling. |
| `verify [--root DIR]` | Checks the install, loaded extension version and client's tool list. |
| `doctor [--root DIR]` | Runs those checks plus writability and bridge diagnostics with suggested fixes. |
| `clients` / `connect <client> [--allow]` / `disconnect <client>` | Lists detected MCP clients and safely patches or reverses their Keebzy entry. |
| `remove [--root DIR]` | Undoes the install. |
| `mcp [--client NAME]` | The MCP server your client starts. |

## Development

`cargo test --offline --locked` runs the unit and protocol tests. `tests/e2e/browser-windows.mjs` is the browser end-to-end check. It needs Node and Playwright with Chromium, and it registers and removes a uniquely named browser host for the current Windows user:

```powershell
$work = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
node tests/e2e/browser-windows.mjs target\release\keebzy.exe "$work\browser" browser
node tests/e2e/browser-windows.mjs target\release\keebzy.exe "$work\both" both
```

`tests/e2e/desktop-windows.mjs` exercises desktop observation, approvals, Stop, crash recovery and helper replacement. The last step covers real `invoke`, `set_value`, lease approval, screenshots and readback through a test-only desktop mode. Build with `--features test-harness` and set `KEEBZY_TEST_DESKTOP_MODE` only on the disposable MCP process when running that step; normal builds never read it.

```powershell
cargo build --release --offline --locked --features test-harness
node tests/e2e/desktop-windows.mjs target\release\keebzy.exe "$work\desktop"
```

For repeatable crash and concurrency checks set `KEEBZY_STRESS` to a round count from 1 to 100 and optionally set `KEEBZY_SEED`. The browser suite terminates its own fixture host during review. Set `KEEBZY_VISUAL=1` to save screenshots of the test pages and owner UI in the fixture directory.

Set `KEEBZY_TEST_MUSE=1` to exercise automatic detection with a disposable process and a synthetic log. By default the tests simulate a PC without Muse. Both use an isolated application data directory.

`scripts/build-release.ps1` builds a statically linked Windows release executable and stages it with README and LICENSE for signing and publication.

See [AGENTS.md](../AGENTS.md) for how to add a client, browser or operating system.

## License

Keebzy is licensed under the [Apache License, Version 2.0](../LICENSE).

The extension and the desktop helper include the [Inter](https://rsms.me/inter/) typeface by The Inter Project Authors, subset to Latin, under the SIL Open Font License 1.1 ([assets/fonts/OFL.txt](../assets/fonts/OFL.txt), shipped as `extension/inter-OFL.txt`).
