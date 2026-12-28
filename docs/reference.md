# Keebzy manual

Everything the [front page](../README.md) skips: setup commands, tools, settings, data handling and development. Your agent reads this during install, so you rarely need to.

**Status:** development preview 0.5.17. Commands, tool names and local file formats may change between previews.

This preview supports **browser**, **desktop** and **both** on Windows. Desktop control requires an interactive, non-elevated x64 session with the .NET Framework compiler, Windows Forms and UI Automation. Run `plan` to check this machine. See [the architecture decision](adr/0001-architecture.md).

## Start with an agent

Paste this into an agent that can run commands on your PC. For manual setup, follow the [build and install guide](#setup-profiles).

```text
Install Keebzy from source on this Windows PC using https://github.com/skigsy/Keebzy.
Read AGENTS.md and docs/reference.md first. Check the build requirements
and tell me what’s missing. Ask whether I want browser control, desktop
control or both. Build it, show me the plan and install only what I choose.
For Chrome, explain the required debugger permission and when Keebzy uses
it before guiding me through loading the extension in my chosen profile
and granting site access. With my permission, connect this app and run
keebzy verify. Show me Stop, Esc, Resume, approvals and removal.
```

## Setup profiles

The same Windows executable runs the command line and the guided setup. Launch `KeebzySetup.exe` without arguments to review the scope before installation. Choose Chrome only, Windows only or both, then select **Install Keebzy**. Nothing is preselected. In Chrome, load the displayed folder, open the popup and choose the sites you want to allow. Select **Verify installation** and copy the MCP entry. Existing installs offer **Check installation** and **Upgrade**. Use your controller deployment workflow for managed upgrades. Explicit CLI modes and JSON output remain available.

![Setup before selecting a mode](media/installer.png)

| Choice | Preview command | Access |
| --- | --- | --- |
| Standard | `keebzy plan --profile standard` | One paired Chrome profile |
| Desktop only | `keebzy plan desktop` | Windows UI Automation |
| Advanced | `keebzy plan --profile advanced` | Both |
| Managed | `keebzy plan desktop --profile managed` | Explicit mode required. No remote enrollment or additional privileges. |

Substitute `install` for `plan` after choosing. Inspect local choices with `keebzy config`. Use `config set protected-apps example.exe` to extend the built-in exclusions and `config set blocked-sites example.org` for a browser block. Each setting replaces its previous custom list. Keep settings, pairing data and the installation root private.

## Setup commands (what the agent runs)

For source builds, use a standard Windows x64 account, stable Rust with the MSVC toolchain, and Visual Studio Build Tools with **Desktop development with C++** and a Windows SDK. The C compiler builds bundled SQLite. Building the embedded desktop helper also requires the .NET Framework 4.x compiler. Run `cargo fetch --locked` once before an offline build. Browser modes also need Google Chrome 116 or newer. Your agent client must support local MCP servers over standard input and output.

Open PowerShell in the checkout. Build a self-contained executable once, check the mode you want, then install. Replace `browser` with `desktop` for Windows apps only or `both` for both routes.

Before installing, review [access and local data](#access-and-local-data). Browser control can read and change HTTP and HTTPS pages in the paired Chrome profile. Try a dedicated profile first. [Automatic coexistence](#external-controllers) checks local Muse session events when available. To skip external checks, append `--yield-to off` to both commands that select a mode.

```powershell
.\scripts\build-release.ps1
.\dist\keebzy.exe plan browser
```

The release script links the C runtime statically and stages `dist\keebzy.exe`, README and LICENSE, so the installed copy does not need a separate Visual C++ runtime DLL. If you prefer building directly, `cargo build --release --locked` produces `target\release\keebzy.exe`; use that path in place of `.\dist\keebzy.exe` below.

If the plan says **Ready**, install that same mode. Running `keebzy setup` without a mode walks through the same choice; `keebzy setup browser` installs the named mode directly. This creates a per-user installation in `%LOCALAPPDATA%\Keebzy`. Desktop setup installs the embedded helper and verifies its bytes. Desktop-only installs skip Chrome registration and steps 1 and 2 below.

```powershell
.\dist\keebzy.exe setup browser
```

1. In the Chrome profile the agent should use, open `chrome://extensions`, turn on Developer mode, choose **Load unpacked** and select the printed `extension` folder.
2. Chrome requires debugger access at install time. Ordinary actions use extension APIs. Only an explicit trusted click, trusted key or exact-tab screenshot can attach the debugger to a single observed tab. Chrome may show a debugging banner during that action. Pin Keebzy. Its popup should say **Connected to this profile**. The first profile to connect is the paired one. Open **Site access**, enter the full HTTP or HTTPS address and click **Allow this site**. Chrome grants access to that scheme and host across ports. Only choose **Allow all sites and tab screenshots** if you want the broader grant. **Remove site access** revokes grants. The blocklist still applies. Check existing grants after an upgrade.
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

## Choose how agents work

Keebzy starts in **Copilot**. Choose a default in the owner controls, set a preference for an integration or override one session. The session wins, then the integration, then your default. Use the inheritance option to clear an override. A site, prompt or tool call cannot change modes.

| Mode | What happens |
| --- | --- |
| **Autopilot** | Keebzy runs authorized actions without asking you to approve them, including submissions and deletions. Choose it only where you trust the agent to act. OS prompts, site permissions, blocked targets, protected windows and the agent app’s own limits still apply. |
| **Copilot** | Review consequential actions. For a named cleanup, check the profile and remaining names. **Allow once** covers one item and its matching dialog. **Allow all** covers the displayed list, even when the agent works through it one item at a time. Revoke the rest at any time. |
| **Passenger** | Agents can inspect permitted open pages and windows and report what they find. They cannot navigate, type, click, edit or submit. |

**Allow all pending** applies only to requests shown in that queue. Later requests stay pending. Closing the review leaves it undecided. Stop and Esc remain available in every mode. After a disconnect or a change in authority, check what happened before continuing. Never repeat an uncertain write.

For a named set, start with a fresh snapshot. Supply `click.task` with the operation (`delete`, `archive`, `export` or `send`), exact `items` and the intended `destination` where relevant. For a delivery, list the exact attachment names. Use `preflight: true` to check the proposal without dispatch. Resolve partial or ambiguous observations before continuing. A different recipient, profile or added item never inherits the decision. Reuse fresh `after` results. Use single clicks for commitments, `fill_form` for static fields and `run_verified` for predictable ordinary transitions.

## Running several agents

Keebzy coordinates clients that use this installation regardless of the agent app. New installations also [detect external controllers](#external-controllers) by default.

Use one `keebzy mcp` process per independent agent when possible. All clients can share one installation. Keebzy declares the read-only tools as read-only. Clients still control their own permissions; `keebzy connect claude-code --allow` adds the Claude Code allowlist rule. A noninteractive client may cancel a call that requires confirmation. The paired browser accepts up to 16 simultaneous connections. No additional background service or specific agent app is required. Idle multiplexed conversations release their peer after 15 minutes even without an explicit close notice.

If your integration shares a process across conversations, pass a stable opaque conversation ID in every `tools/call` request. This optional example belongs in `params`, outside the tool arguments.

```json
{"_meta":{"keebzy.dev/session":"conversation-42","keebzy.dev/client":"Research assistant"}}
```

Use distinct IDs of 1–128 UTF-8 bytes without surrounding whitespace or control characters. Never use credentials as IDs. The client label is optional and set on the first call. Labels are for display and local audit records. Send `notifications/keebzy/session_closed` with the same metadata when done. Each process accepts 16 conversations. Requests run in order within one conversation and independently between conversations. Without an ID all calls on a shared process belong to a single conversation. Use separate processes if the client cannot supply IDs.

To show a task name above the client name, pass `keebzy.dev/taskTitle` in `_meta` or set `KEEBZY_TASK_TITLE` for a dedicated process. Use a short, non-sensitive label. The controller can also use a linked thread’s title. A title never selects a session, authorizes an action or changes a tab group. Web pages only see a generic activity label and the agent name on the cursor.

Each connection gets its own tabs, grouped under its name in its own color. The first time an agent appears, Keebzy gives it a random color from the eight usable Chrome tab-group colors, preferring a color no other agent working at the same time is using. The automatic color and any color you choose are stored locally under `state/colors` and keep the same agent the same color across reconnects, restarts and upgrades, in the tab strip, the popup and the agents overlay. To change a color, open the Keebzy popup and click the colored dot next to an agent, then pick one of the colors or **Auto** to return to its automatic color. In the desktop overlay, expand the list and click an agent row to use the same palette. Two clients with the same name get distinct labels. Only the opener can close a tab while it owns it. When the connection ends, its tabs stay open as ordinary tabs and its pending approvals close. If the opener disconnects or the native host restarts, those tabs become reclaimable for ten minutes: another connection can take a fresh snapshot and then close one. Standard MCP `notifications/cancelled` cancels the request and closes any approval it was waiting on; no late action is sent.

Agents can work on different tabs at the same time. On an existing shared tab, a conflicting request gets `tab_busy` before any action is sent. Take a snapshot before navigating a shared tab or using its controls. If another agent changes that tab, take a fresh snapshot. A full host returns `client_limit` before dispatch. Invalid or oversized tool arguments return `invalid_arguments` before reaching the browser or desktop.

### Managed installations

A managed profile records your choice of scope. It starts with no enrolled controller. For a local UI Automation install, use desktop or both. If an existing Windows controller will arbitrate Chrome and a separate Cua client, choose browser mode and stage the controller in its own folder. Enrolling a controller on an installation that also exposes local UI Automation is refused.

The release manifest covers the app, setup, controller, renderer and adapter modules. Verify its digest against the reviewed release before running scripts. For a new inactive slot use PowerShell 7.

```powershell
.\stage-managed.ps1 -Distribution . -ExpectedManifest $approvedSha256 -Destination $newSlot -Sources $privateCatalog
```

The catalog lives outside the checkout. It must contain a fallback, the reserved fixture entry and at least one real source. Give each source a short name, an accent and an exact executable path. Start with `integrations/controller/defaults.json` from the source tree and append a source like this to its `sources` array. Replace the example path with the absolute path to your installed executable.

```json
{"id":"browser","name":"Browser","accent":"#6DA8FF","match":{"kind":"image","image":"C:\\Apps\\Keebzy\\keebzy.exe"}}
```

For the optional desktop adapter, pass `-Driver` with the approved x64 Cua executable. The release adapter accepts only the pinned 0.73.7 executable. For a combined source, set `match.kind` to `adapter`, `match.client` to `uuid`, `match.image` to the absolute Node executable, `match.browserImage` to the absolute installed Keebzy executable and `match.host` to the expected ancestor. The two entry points cannot substitute for each other. Use a separate exact `image` source for the native Chrome host without the agent ancestor. Avoid granting a general-purpose interpreter unrestricted access. Keep local client and recovery settings, channels and all private metadata outside the distribution.

Optional integrations are disabled by default. In the private source catalog add a top-level `integrations` object. Set `allowKvm` to the boolean `true` only on a host using a trusted remote keyboard and mouse. Injected approval input is refused while automation owns the seat. A supervisor can supply an activity indicator via `activityFile` and `activitySchema`, or a remote session indicator via `sessionsFile` and `sessionsSchema`. Use an absolute local JSON path and the matching schema name for each feed. Neither feed grants access.

Staging verifies the local catalog and file hashes. It creates no live pipe, service, startup task or session. A controller operator must preserve the previous desk state and its Stop records, provision the local pipe, supervise the desk and test peer detection and recovery before activation. With the controller online and browser connections closed, the installed executable accepts `config set controller <absolute-slot-path>`. The separate desktop client uses Node 24, the staged `route.mjs Cua` and `KEEBZY_CUA_PROFILE` set to the private slot’s `profile.json`. Do not start a second owner desk.

### Native mode and settings CLI

Use `keebzy.exe` directly (or the standalone `KeebzyMode.exe` helper) under the Windows account that installed Keebzy. Both work on managed and standalone installs without opening Keebzy’s UI or requiring Windows Hello prompts.

```powershell
# Inspect current mode, settings, permissions and holds
keebzy mode show default
keebzy settings show --json

# Change mode immediately (default, integration, or session)
keebzy mode set autopilot default
keebzy mode set copilot integration t3
keebzy mode set autopilot session t3:<thread-id>
keebzy mode set inherit session t3:<thread-id>

# Managed T3 uses the full launcher thread ID automatically, including namespaced IDs
keebzy mode show
keebzy mode set autopilot

# Change UI settings, session badge colors, auto colors, and site/app permissions
keebzy settings set ask false
keebzy settings set transfers true
keebzy settings set minimal true
keebzy settings set color Blue
keebzy settings badge t3:<thread-id> cyan
keebzy settings permission https://example.com allow
keebzy settings permission https://example.com forget
keebzy settings shuffle
```

`KeebzyMode.exe` remains included beside `KeebzySetup.exe` with matching commands (`show`, `set`, `setting`, `badge`, `permission`, `shuffle`, plus optional `--root <dir>` and optional Windows Hello `check` / `verify`).

**Show** reads the effective mode, source, settings, permissions, integrations, sessions and holds. **Set** applies the change immediately through the running controller (on managed installs) or atomic state files (on standalone installs), syncs the UI, records the change in `owner-audit.jsonl`, and reads the updated state back. Every direct change preserves existing Stop/Esc holds and never auto-approves pending reviews. Mode changes invalidate stale leases and reviews whose effective mode changed.

For optional Windows Hello confirmation on a mode change, use `.\KeebzyMode.exe check autopilot default` and `.\KeebzyMode.exe verify autopilot default` (or `request --verify`). If an administrator enrolls a machine policy public key at `HKLM\SOFTWARE\Policies\Keebzy\OwnerPublicKey`, direct writes return `signature_required` and require signed `owner_apply` commands instead.

### Managed owner commands

The source build includes a PowerShell 7 client (`scripts/keebzy-owner.ps1`) for the managed Windows controller. Use the matching controller and script together. Each call returns JSON.

```powershell
$owner = './scripts/keebzy-owner.ps1'
& $owner show
& $owner show 'integration t3'
$scope = "session t3:$env:T3CODE_THREAD_ID"
& $owner show $scope
& $owner set "$scope autopilot"
& $owner set 'default - autopilot'
& $owner set 'setting minimal true'
& $owner set 'permission https://example.com allow'
& $owner set 'shuffle - colors'
```

Supported commands:
- Modes: `default - <passenger|copilot|autopilot>`, `integration <id> <passenger|copilot|autopilot|inherit>`, `session <key> <passenger|copilot|autopilot|inherit>`.
- Boolean settings: `setting <ask|transfers|minimal|randomize|bottom|reducedMotion> <true|false>`.
- Appearance and layout: `setting color <Gold|Blue|Violet|Teal>`, `setting monitor <primary|device>`, `shuffle - colors`, `badge <session-key> <blue|purple|cyan|green|orange|pink|yellow|red|inherit>`.
- Target permissions: `permission <origin-or-path> <allow|block|forget>`.

**Optional machine policy lock.** By default, direct `set` commands apply immediately for the local Windows account without enrolling any certificate. If an administrator explicitly enrolls a 2048-bit+ RSA CSP `PUBLICKEYBLOB` at `HKLM\SOFTWARE\Policies\Keebzy\OwnerPublicKey` (`REG_BINARY`), direct `set` returns `signature_required` and changes require `& $owner plan ...` followed by `& $owner apply $plan.payload -Signature $signature`. Mode and settings changes go to `desk/owner-audit.jsonl`. They preserve Stop holds and leave pending reviews undecided.

### Find and release a managed pause

Open **Settings** from the tray. Activity puts paused routes first. Check the agent, Windows or Chrome surface, local time and cause. **Resume** affects that row. **Resume everyone** is a separate local action. A session can end while its hold remains in force.

From an independent command channel on the managed computer, run `keebzy holds` or `keebzy holds --json`. This works while desktop control is paused. The same inventory is available through `& $owner show holds`. It includes the global Stop, the gate for new arrivals, each paused route, its origin in UTC and the exact command to preview. Earlier holds may have no recorded cause. Check the last action before releasing anything.

A remote release requires the owner's signature. Follow the [owner signing instructions](https://github.com/skigsy/Keebzy/blob/v0.5.9/docs/owner-signing.md) for enrollment and the independent signing terminal. Choose `ResumePublicKey` to enable signed recovery without changing ordinary mode, settings or permission commands. The broader `OwnerPublicKey` also locks direct settings writes. If both are enrolled, only the dedicated key can release a route. Use separate certificates and keep private keys away from the agent.

```powershell
# On the managed computer. Use ./keebzy-owner.ps1 in a release package.
$owner = './scripts/keebzy-owner.ps1'
& $owner show holds
$change = Read-Host 'Exact resume command for one paused row'
$plan = & $owner plan $change | ConvertFrom-Json
if (!$plan.signerConfigured) { throw 'Owner key required' }
$plan.signerPolicy
$plan.payload
```

On the independent terminal, verify the client or thread and surface yourself. Sign only that command with `sign-owner.ps1`. Return the signature to the managed computer.

```powershell
& $owner apply $plan.payload -Signature (Read-Host 'Owner signature')
& $owner show holds
```

A signed release clears only the selected row. Other holds and the Stop gate for new arrivals stay in force. The controller records the signing key fingerprint, UTC time, command and result in `desk/owner-audit.jsonl`. Signatures expire after five minutes. A new Stop, changed revision, open review or busy controller can prevent release. If the response is uncertain, read the inventory and audit before doing anything else. Observe the target again before acting. No command restarts a task or approves an action.

In enrolled browser mode the desk checks browser requests and receives Stop from Chrome. Resume at the desk or through an explicitly authorized chat request. For a technical gap, take a snapshot of the active tab and use `desktop_handoff`. Pass the returned session on every Cua call beginning with `list_windows`. Verify the title, process and window before input. Another browser tool call withdraws the session. It also expires after two minutes. The offer lists the supported operations and their time limit. A clipboard write follows the usual desktop rules. Paste is a separate action. For a window that needs focus, request `focusWindow: true` on the handoff. Keebzy asks Chrome to focus the observed tab’s window. If Chrome reports two focused windows or the document changes, Keebzy withholds the session. Check the native window again before sending input. Chrome and Windows use different window IDs.

### Browser tools

A `control_offline` result means Keebzy could not verify the controller or saved control state. Work is blocked. Check availability before making a fresh observation. A confirmed Stop still requires explicit authorization to resume. A `read_interrupted` result means a read lost its connection. That read sent no input. It cannot confirm whether an earlier action took effect.

An open or navigation has a 20-second load wait. The ordinary check after an action shares one 10-second budget between settling and any late navigation. Browser and controller calls can add time. If the document is still loading, the result can include the page ID and `after: null` with a loading note. Use `wait_for` on that page to verify the effect. Never repeat the action just because the new document is still loading.

For an ordinary click, Keebzy waits up to 750 ms when the observed control is briefly covered, detached or disabled. It checks that the same control still belongs to the same document and container, represents the same item and performs the same action. It never substitutes a matching label or retries a click. If the control was replaced, observe again and check which action is still needed. If a click response is lost, take a fresh observation and verify the effect without repeating it. If the next page blocks access, a click may already have been sent. Respect the block and do not click again.

A form submission skips the ordinary click recovery wait. Before clicking Submit, Keebzy checks the recorded field values again, including changes made by focus handlers. If the values changed, inspect the form before continuing.

Browser results can include `timingMs`. The `load` phase measures navigation through the browser load wait, `settle` measures the passive wait for the page to settle, and `snapshot` measures the document reads, including repeated reads during a wait. Only measured phases appear. An early read with `atLoad` skips settling. These phases exclude other work such as authorization, so their sum can be smaller than the total call time. The local audit keeps numeric phase durations under `timing_ms` without page content.

- A snapshot reports focus separately from the visible slice of controls. A combo box can have a highlighted option while the field still holds the old value. Check `selected` and the field after acting. If a targeted search misses, read a fresh snapshot before changing routes.
- For an ordinary canvas, take a snapshot followed by an exact-tab screenshot with `allowDebugger: true`. When the screenshot includes a `captureId`, pass the canvas uid, `trusted: true` and `visual: {captureId, x, y}` to `click`. Use viewport CSS pixels. The capture expires after 30 seconds or the next request. Keebzy checks the image and hit target again before it clicks. Verify the result before continuing.
- A standalone confirmation needs a matching action that opened the dialog in the same document. Copilot asks for a separate decision. A reply marked `effect: unverified` means the site still needs to confirm the result. Keebzy retains a local receipt to prevent a duplicate submission. Never retry a possible write.
- To close a pre-existing tab at the owner’s request, take a fresh snapshot and pass the exact `expectedTitle` to `close_page`. Each closure needs individual approval, even in Autopilot. Active, pinned, audible, grouped and other clients’ tabs stay open.

- Pass `project` on `new_page` to group task tabs. For a separate unfocused window use `visualWindow: true`. Leave existing user tabs in place.
- `list_pages` accepts `query`, `windowId` and `observeTitle`. An exact unique title can return a snapshot. Reuse its fresh controls. Use `wait_for` with either a visible text fragment or an exact enabled control name and optional role. The wait is bounded to 20 seconds. If the page has more than 300 controls, a control wait searches the same bounded inventory as a targeted snapshot and returns only the unique match. Names and roles are case-sensitive. A duplicate or incomplete search cannot establish a match.
- `type_text` appends to an observed ordinary text field. Use `fill` for replacement. Check the returned page before continuing.
- `presence_finish` accepts separate arrays of IDs for retained results, owner decisions and temporary pages. Only list tabs this session opened. It closes the explicit temporary set and reports which owned groups it could collapse. Active or mixed groups stay open.

`list_pages`, `new_page`, `navigate_page`, `take_snapshot`, `click`, `fill`, `fill_form`, `close_page`, `hover`, `scroll`, `go_back`, `reload_page`, `take_screenshot`, `screenshot`, `press_key` and `resume_control`.

- Built for few round trips. `new_page`, `navigate_page`, `click`, `fill`, `fill_form`, `hover`, `press_key`, `go_back` and `reload_page` wait for the page to load or go quiet, then return it in `after` (the same shape as `take_snapshot`, trimmed to 150 controls and 4,000 characters). That counts as a fresh observation, so an agent can open a page, fill it and confirm the result without separate snapshots. Results are compact JSON.
- `fill_form` fills up to 30 fields in order and can click a submit control in the same call. Each field gets the same checks as `fill`, including payment review. If a field fails, the call stops, nothing further is sent, and the error lists the fields already filled so the agent never fills them twice.

- `take_snapshot` reads visible text and controls from the main document, open shadow roots and same-origin frames. Use `offset`/`limit` (up to 300 controls per page) and `textOffset`/`textLimit` (up to 20,000 characters) for large pages. Password and payment values are hidden.
- If load completion is enough, pass `atLoad: true` on `new_page`, `navigate_page` or `reload_page` for the usual 150-control, 4,000-character observation without the extra quiet period. Reload waits for Chrome to report loading and completion. Discard previous uids. For content that appears later use `wait_for`. Keep the default for dynamic pages or when checking an inventory.
- For an ordinary `click` or a `fill_form` with a submit button, `afterText` can end the quiet wait early when new visible text appears. Use a distinctive fragment such as `"Saved draft 42"`. Existing text, reviewed actions, trusted clicks and named tasks keep the normal wait. Always verify `after`. A missing message says nothing about whether input was sent. Never repeat uncertain input. Use a fresh full snapshot to reconcile pending actions.
- To read one control, pass `controlQuery` to `new_page`, `navigate_page` or `take_snapshot`. For example, `{"pageId":7,"controlQuery":"Order 1023"}` matches a case-insensitive fragment of a visible control name. It never searches typed values. To separate Save from Save as, add `"controlExact":true`. When a field and a button have the same name, add `"controlRole":"textbox"` or `"controlRole":"button"`. Both options require `controlQuery`. Matching ignores case. Duplicate matches still return no usable control. Omit pagination. The result contains `match` and `controls`, with no page text. On navigation look in `after`. This reads immediately at load completion. Use `wait_for` for delayed content.
- Only `unique` returns a control with a fresh uid and the usual value masking. Check its full name before acting. `missing`, `ambiguous` and `incomplete` return no controls and invalidate previous uids. Narrow an ambiguous query or use a full snapshot if the scan reaches its size limit. Use ordinary observations for task inventories and action verification.
- `take_screenshot` and the browser route of `screenshot` require the all-sites grant. Normal capture reads the visible tab without changing focus. Check `active` in the page details first. For an inactive tab, use `take_snapshot` to read the page. The local audit distinguishes `background_tab` from capture quota, timeout, availability and size failures without recording images. For an exact tab, take a fresh snapshot and explicitly set `allowDebugger: true`. The same site and capture rules apply. If Chrome fails to paint within four seconds, Keebzy drops the frame and releases the tab. Use `take_snapshot` for page content after `capture_timeout`. If the encoded reply exceeds 4 MiB, Keebzy returns `capture_too_large` and keeps the browser connected. A missing frame says nothing about the outcome of an earlier action. Never repeat input based on a missing screenshot.
- In Copilot and Autopilot, opening a visual window, requesting a browser screenshot or starting a Windows handoff asks Windows to reset its display idle timer once. Background tab lists and DOM reads leave the timer alone. Keebzy does not unlock the desktop or change the power plan.
- For a known trusted-only control, use `click` with its current uid and `trusted: true`. For a named navigation key, check `focused` on a top-level control before using `press_key` with `trusted: true`. Modifier combinations and form submission via trusted Enter are refused. Verify the effect before continuing. No automatic fallback, arbitrary commands or replay are available.
- `press_key` accepts a key or combination such as `Enter`, `Tab`, `Escape`, `ArrowDown` or `Ctrl+A`.
- Optional `blocked-sites` in [configuration](#commands) excludes matching host names (and subdomains) from listing and refuses actions on them.

Cross-origin frames, browser chrome pages (`chrome://`), local files and file uploads are not supported. Screenshots capture the visible viewport only. When several requests arrive together, Keebzy may wait briefly for Chrome’s capture quota. It checks the active tab again before capture and discards the result if the target changes.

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

The managed Windows driver captures the primary display. Windows entirely outside it, minimized windows and hidden surfaces do not prevent capture. If a protected or unidentified window could appear in the image, Keebzy can return a **window-only preview** instead. Read the intended window with `get_window_state` first, then call `get_desktop_state` in the same session within one minute. Keebzy checks access again for that exact PID and window ID before asking the driver for an image.

A preview is marked `scope: "window"` and `display_only: true`. It has no desktop capture ID. Use the observed window controls. Never use preview coordinates for desktop input. If there is no suitable window or a protected surface appears during capture, Keebzy withholds the full image. A `sensitive_desktop` refusal ends that capture and does not identify any particular app.

- In the managed Windows adapter, `list_windows` accepts `observe_title` outside a browser handoff. If several windows have that title, use the verified `pid` and `observe_window_id` from the list along with the title. Only a unique match returns the controls. Never guess between windows.
- Start with `list_windows`, then use `get_window_state` on a returned window. Use `desktop_action` on one fresh element, or `desktop_fill` to set several plain text fields and optionally press one button (such as Save) in a single operation. Both return the window afterwards in `after`, with fresh element tokens for the next step, so no extra read is needed. Window and element tokens belong to that conversation. Observations for up to six windows can stay current at once (each for a minute). Elevated windows, protected apps, password controls and inaccessible UI are unavailable. Password managers are protected by default; customize the list with `keebzy config set protected-apps NAME,...`.
- `get_window_state` returns names, roles, action flags, current text values (hidden for password and recognized secret fields), checkbox state and selection state.
- Desktop actions are `invoke`, `set_value`, `click` and `scroll` (on a scrollable element, or use the window token as the element to scroll the window). Physical `click` and `press_key` require the target window to be in the foreground; use `focus_window` first. `screenshot` captures the observed window as an MCP image block.
- One controller stays on the selected display. Windows actions run one at a time. Copilot can offer task permission for matching actions on a verified target. A review has no countdown. The calling app can still cancel its request.
- After `input_busy`, a stale token or an interrupted action, inspect the window again. Never replay an uncertain action. If the helper exits, start again with `list_windows`.
- Combined mode starts in the browser. `list_windows` switches that conversation to the desktop, and `list_pages`, `take_snapshot` or `wait_for` switch it back. `desktop_handoff` with `to` set to `desktop` or `browser` also switches explicitly. Every switch invalidates the earlier route's observations, so read again before acting there. Changing routes grants no access and never clears a Stop.

### Managed 1Password actions

Use `list_windows` first. Keep the same session, PID and window ID. The owner’s effective Keebzy mode controls both actions below.

- **Autopilot** proceeds without a Keebzy approval prompt, including in T3 Full Access.
- **Copilot** requires one decision per request. Choose **Approve** on the Windows controller or approve the matching one-time form in a supervised T3 chat. The first decision closes the request. Typed chat text and a standing allow cannot approve it. A pending review expires after 55 seconds. Switching to Autopilot does not approve an existing request.
- **Passenger** blocks both actions.

Copilot chat approval requires the enrolled Windows launcher, the Codex provider in T3’s **Approval required** mode, a matching active run and a client that supports MCP forms. Keebzy checks the launcher, adapter and active run again before accepting the reply. In **Full Access**, T3 can answer a form automatically, so Copilot uses the controller button. Missing or unverified host information also leaves the decision on the controller. Keebzy never changes your T3 mode.

- `vault_navigate` selects Favorites, All Items or Watchtower. Set `section` to `favorites`, `all_items` or `watchtower`.
- `vault_rename` changes only the title of the selected item in an unlocked vault. Pass `vault`, `item` and `newTitle` as non-secret names. Copilot shows the proposed names for review. Never put passwords, codes or other secrets in these fields.

The adapter checks the visible vault and selected item, opens Edit, verifies the old title, changes it, checks the result, then saves once and reads back the selection. This requires an English accessibility tree with separate Vaults and Items lists, Item details and Edit item groups, a stable item identifier and a non-password Title field. Unsupported layouts stop the operation. A failed check after Edit can leave a draft open. If Save is uncertain, inspect the result before taking another action.

The tools return only a section name or a title-change confirmation. They cannot unlock the app, reveal or export values, capture the vault screen or accept a browser handoff. Passenger, explicit blocks, Stop and the app’s own security prompts still apply.

### Verified actions

Use `after` before requesting another snapshot. For a changing Chrome page use `run_verified` with an observed `pageId`, the latest control UID in `first`, and one to six ordinary steps. For example, after observing Start, supply these steps.

```json
[
  {"action":"click","name":"Start","expect":"Ready"},
  {"action":"click","name":"Ready","expectText":"Complete"}
]
```

The next control must appear uniquely and be enabled. If it starts disabled, the same control must become enabled. A replacement with the same label stops the plan. Text checks match a new complete line. Use only familiar, non-consequential controls. Never use a plan to authorize a submission or handle a secret. On Windows, supply a window token and first element instead. Single actions remain preferable for uncertain targets. For static forms, use `fill_form` or `desktop_fill`. If the result is partial, `completed` counts confirmed steps and `stoppedAt` is one-based. Never replay uncertain input. Stop or Esc ends the turn.

### Clipboard

After a current desktop window observation, `clipboard_write` replaces the Windows clipboard with supplied plain text without asking, even for sensitive text. It returns a status only. It cannot read the clipboard, transfer files or images, or paste. Other applications may see the text. Keep secrets out of agent prompts and tool logs. A separate paste requires a new observation and review.

## Access and local data

Use a dedicated Chrome profile for the first trial. The extension can read and change HTTP and HTTPS pages in its paired profile, group tabs, capture screenshots of the active tab and connect to the local app. Browser setup registers a native messaging host for the current Windows user. Only enable trusted MCP clients. Labels identify what a client calls itself and do not establish their identity.

The connected agent receives page text, URLs, controls, screenshots or accessible desktop content. Your client may send tool results to its provider. Keebzy masks recognized password, verification code, API key, PIN, payment and similar fields. Enter credentials and codes yourself. The browser adapter refuses automated fills of recognized secrets. Plain text that a page displays, custom controls and unmarked fields can still expose private information. Keep secrets out of agent prompts, labels and sessions.

The installation's private `state` directory stores pairing, connection and Stop data, each agent's automatic and chosen color under `state/colors`, and a local SQLite audit log. The log records timestamps, process and client labels, operations and outcomes. Each write drops records older than 30 days and keeps at most the newest 10,000 events. An idle installation keeps its last log until the next write or removal. Removal deletes this directory. Remove the extension separately to clear its profile data. Tabs opened by agents stay in Chrome, and changes made in apps or on websites remain.

### Local performance records

The MCP server uses the existing local SQLite audit database. Rows with process `metrics` store a known client family or "other", tool name, duration, result bytes, outcome flags, form and sequence candidates, and possible repeated observations. They share the 30-day and 10,000-event maximum. No values, page content, screenshots, raw errors, target identifiers or prompts go into those rows. They stay on this PC.

Run `keebzy doctor` to see recent host failures by category. In `doctor --json`, `host_failures_7d` counts failed, refused and cancelled host calls still in the log from the last seven days. One task can make several calls. A refusal can mean a safeguard worked as intended. These counts do not affect the health checks. The field is omitted when the log is unavailable.

Each failed host call adds a fixed `failure_category` to its existing selection record. For example, `timeout` covers a wait that expired, `observation` covers stale or missing controls, and `privacy` covers a protected capture or target. An unknown failure gets `other`. Earlier failures without a category appear as `uncategorized`. The category cannot tell you whether an interrupted action took effect. Check the result before you act again.

The managed Windows adapter records its own categories locally in `desktop-audit.sqlite`. Join `desktop_failures.call_id` to `desktop_calls.id` when investigating a driver failure. These rows are separate from the host summary. The extra table contains only the existing call ID and a fixed category.

A candidate means several ordinary fields were visible before a fill, a click led to another click or wait, or the client already batched the task. An unfiltered snapshot on the same page within 15 seconds of a fresh view may be redundant. These are diagnostic hints. Page changes, intent and actual task completion require separate checks. A successful finish event records tab cleanup only. The client does not reliably identify the underlying model or its cost.

## While it works

![Windows activity controller](media/desk.png)

![Active agents and color choices](media/agent-colors.png)


- The Chrome cursor and label belong to that tab. Use the extension popup for pairing, site access and activity.
- One floating controller stays on screen while agents work. It fades out when the last task ends. A client can stay connected without keeping it open. Right-click the capsule or roster to move it, open settings or stop all work and close it. Closing a stopped overlay leaves Stop in force. Restore it from the tray and choose **Resume** when you’re ready. Choose a face to find its row, open the gold badge for a pending decision or expand the roster to change an agent’s color. Chrome tab groups use the nearest supported color from a smaller palette.
- **Stop all** or **Esc** interrupts work. Holds survive restarts. A sent action can still finish. Check its effect before continuing.
- **Resume** on the controller lets agents continue. Standard installs also offer Resume in the popup. An agent can also call `resume_control` when you ask it to. Either way it must observe the active route again before acting.
- Copilot reviews recognized payment controls and submissions. Check the site and amount before deciding. Labels and form metadata vary across sites and languages.
- To use a different Chrome profile, load the extension there and press **Use this profile instead**.

## Upgrade or remove

Close active work and the paired browser profile, then run the installed command:

```powershell
.\dist\keebzy.exe upgrade
```

`upgrade` keeps pairing, the Stop hold and audit history, replaces the executable and helper, refreshes extension files and checks the Chrome registration. Run upgrade from the new distribution to replace the installed program. The installed command can repair only its own build. Keep the previous distribution for rollback. Updates stage files and restore earlier bytes on a failed replacement. If restoration fails, preserve the recovery folder and stop. Restart MCP clients afterwards. Reopen the paired profile; if Chrome kept the previous extension build loaded, press Reload on Keebzy in `chrome://extensions`. `verify` reports any mismatch between the loaded extension and the installed host. To change a setting during an upgrade, append `--yield-to auto`, `muse` or `off`.

To remove, use **Remove** in the popup or remove the card in `chrome://extensions`. Then run `& "$env:LOCALAPPDATA\Keebzy\keebzy.exe" remove` from PowerShell (or use the printed custom path), and delete the `keebzy` entry from your client. `remove` undoes everything `install` recorded, including the browser registration. Removal clears the local audit history, pairing and Stop state. Keep clients disconnected until you are ready for new work.

## Commands

| Command | What it does |
| --- | --- |
| `plan [browser\|desktop\|both] [--yield-to auto\|muse\|off] [--json]` | Shows what a mode needs here and what is missing. Changes nothing. |
| `setup [browser\|desktop\|both] [--root DIR] [--label NAME] [--yield-to …]` | Guided choice (when no mode is given) and install. |
| `install browser\|desktop\|both [--root DIR] [--label NAME] [--yield-to …]` | Installs only the selected adapters. |
| `upgrade [--root DIR] [--yield-to …]` | Replaces the installed build and extension files, preserving state. |
| `config [--root DIR]` / `config set yield-to\|protected-apps\|blocked-sites VALUE` | Shows or updates settings without reinstalling. |
| `mode [show] [scope]` / `mode set <mode> [scope]` | Reads or updates default, integration, or session control mode directly. |
| `settings [show]` / `settings set\|badge\|permission\|shuffle ...` | Reads or updates UI settings, session badge colors, auto colors, and managed target permissions directly. |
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
cargo build --offline --locked --features test-harness
node tests/e2e/desktop-windows.mjs target\debug\keebzy.exe "$work\desktop"
```

For repeatable crash and concurrency checks set `KEEBZY_STRESS` to a round count from 1 to 100 and optionally set `KEEBZY_SEED`. The browser suite terminates its own fixture host during review. Set `KEEBZY_VISUAL=1` to save screenshots of the test pages and owner UI in the fixture directory.

Set `KEEBZY_TEST_MUSE=1` to exercise automatic detection with a disposable process and a synthetic log. By default the tests simulate a PC without Muse. Both use an isolated application data directory.

`scripts/build-release.ps1` builds a statically linked Windows release executable and stages it with README and LICENSE for signing and publication.

See [AGENTS.md](../AGENTS.md) for how to add a client, browser or operating system.

## License

Keebzy is licensed under the [MIT License](../LICENSE).

The extension and the desktop helper include the [Inter](https://rsms.me/inter/) typeface by The Inter Project Authors, subset to Latin, under the SIL Open Font License 1.1 ([assets/fonts/OFL.txt](../assets/fonts/OFL.txt), shipped as `extension/inter-OFL.txt`).
