[Keebzy](../../README.md) · [Current architecture](../architecture.md) · [Reference](../reference.md)

# 1. One binary, replaceable adapters, browser first

Historical design record. See the [current setup guide](../setup.md) for supported clients and access.

Accepted December 16, 2026. Milestone 1, browser-only setup for Chrome on Windows, implements it. The product was named AnyHelm until December 17, 2026.

## December 17 update

The Windows preview now implements the desktop part of milestone 3. The installed Rust executable holds the MCP transport and starts a verified child on demand for each desktop conversation. The child runs UI Automation and a native approval bar. Its only transport is inherited standard input and output. It exits on disconnect. No separate service is installed. A Windows session mutex serializes desktop dispatch, while the install's control file and observation generation invalidate stale work. See [the operating rules](../../README.md#windows-apps).

A multiplexing client can supply the [conversation metadata](../../README.md#running-several-agents). Each conversation gets a separate ordered queue, browser connection and native token store. Labels are presentation data only. Legacy clients share a single conversation per process. This separates cooperative clients without treating a client-supplied ID as an authentication boundary.

## December 18 hardening update

- A partially written Muse log line is buffered instead of making controller status unavailable, so normal log writes never cancel a review or invalidate observations.
- Desktop reviews may run concurrently; the input mutex covers validation and dispatch only. After one explicit approval, **Allow 5 min** covers ordinary non-sensitive actions while Stop and Esc remain live. Snapshots include text values and toggle/selection state, keep tokens for several windows, and scale with the target monitor's DPI.
- Desktop adds `focus_window`, `press_key`, `screenshot`, window/element scrolling and foreground checks before asking for a physical click. Browser adds screenshots, hover, scroll, key presses, history/reload, pagination, open shadow roots and same-origin frames. Tool arguments are validated at the MCP boundary and browser commands have a byte cap.
- Standard MCP cancellation revokes an in-flight call and closes its approval. Native host restarts retry briefly before reporting an error. Orphaned browser tabs can be reclaimed after a fresh snapshot within ten minutes.
- `upgrade` swaps the installed build in place while preserving pairing, control and audit state. `config` changes yield-to, protected apps and blocked sites without reinstalling. `clients`/`connect` safely patch common MCP client configs with backups. `verify` checks the extension version the browser actually loaded.

## December 18 speed and visibility update

- Actions return what they changed. Browser actions and `new_page` return the page afterwards in `after`, desktop actions return the window with fresh element tokens, and both sides count that result as the observation the next write needs. `fill_form` and `desktop_fill` set a whole form and can press one control in a single call, under one desktop review, stopping at the first failure with an exact count and never replaying. A form that took about 16 calls takes 2 or 3.
- In combined installs a read on the other route (`list_windows`, or `list_pages`/`take_snapshot`) switches the conversation the same way `desktop_handoff` does, including invalidating the old route's observations. Writes on the inactive route are still refused.
- Agents are named by the product people know (`claude-code` shows as Claude Code) and keep one color everywhere: a fixed brand color for known apps and an FNV-1a hash otherwise, shared by the extension and the overlay.
- Each `keebzy mcp` process publishes its conversations' name, color, route, plain action and page or window title to `state/activity/<pid>.json`, never URLs or values. Desktop and combined installs run one detached overlay per installation from the verified helper (`--overlay`, a named mutex per root). It is the single on-screen roster with Stop all and a hardware-input-only Resume, never takes focus and exits shortly after the last client; `upgrade` and `remove` wait for it to release the helper. Browser-only installs have no native helper, so the tab groups and popup remain their roster.
- Inter (OFL 1.1) is embedded in the helper as resources and loaded for both GDI+ and GDI, and shipped as a WOFF2 for the extension's pages. The in-page notice keeps a system font stack, because loading an extension font there would expose the extension's files to every page.

## Context

Keebzy lets an agent work in the owner's browser, desktop or both. It has to fit many agent clients, browsers and operating systems, and the same safety rules must hold for every combination. Owners should be able to set it up, see who is working, stop it and remove it without reading source.

## Decision

### Shape

```
agent client ──MCP stdio──▶ keebzy mcp ──loopback + HMAC──▶ keebzy (native host) ⇄ extension
                                 │                                  │
                                 └──────── install root/state ──────┘
                                   Stop hold · pairing · audit · rendezvous
```

- **One Rust binary.** `plan`, `install`, `verify` and `remove` are for the owner. The client starts `keebzy mcp`. The browser starts the same executable as its native host. A native messaging manifest cannot pass arguments, so host mode is detected from the extension origin the browser passes.
- **Core in the binary, not a daemon.** Both processes share one install root. Its `state` folder holds the Stop hold, profile pairing, rendezvous file and a metadata-only audit log (SQLite, WAL). Anything unreadable counts as stopped.
- **Three adapter kinds.** Client, browser and OS adapters each detect, plan, apply, verify and remove their own changes. A receipt records every change, failure rolls back, and an unsupported target is reported by name (`missing`) instead of falling back to wider access.

### Browser bridge

- **Pairing gates the bridge.** The browser starts one host per profile. A host publishes the rendezvous file (port and key) only after its extension proves it belongs to the paired profile. The first profile to connect pairs itself. Switching requires the owner to press *Use this profile instead* in the other profile's popup. An unpaired profile never touches the rendezvous file.
- **One transport everywhere.** Loopback TCP with an HMAC challenge, then a host proof before any command is sent. This protects against other users, not against malware running as the owner.
- **Stable identity.** The manifest carries Keebzy's own public key, so the extension ID is fixed and the host manifest allows only that origin. The private key was never stored. A store listing will get its own ID.

### Owner controls in browser-only mode

Browser-only mode has no native app, so the extension is the owner surface. Each choice below favors ease of use while still failing closed.

- **Stop** comes from the popup, the Stop button on the in-page notice, or Esc on the tab the agent is working in while the notice is showing. Only real owner input (`isTrusted`) counts. There is no global hotkey without a native app.
- **The hold survives** client restarts, host restarts and browser restarts. A Stop pressed while the app is unreachable is sent before anything else when the extension reconnects.
- **Resume** happens through *Resume* in the popup, or through `resume_control` when the owner asks in a new message. Either way every client must observe again before its next action.
- **Sensitive actions ask in a small extension window.** In this milestone that means typing into a payment field or submitting a payment form. Allow once proceeds. Deny, closing the window, the 60-second timeout, Stop and disconnection all leave the action unsent.

### Milestone 1 tools

`list_pages`, `new_page`, `navigate_page`, `take_snapshot`, `click`, `fill`, `close_page` and `resume_control`. Reads may be retried once on a fresh connection. Writes are sent at most once. The client gets instructions through the MCP `instructions` field. Keebzy never edits the client's own instruction files.

### Installation on Windows

- `HKCU\Software\Google\Chrome\NativeMessagingHosts\<host>` points to `host.json` in the install root. The root holds the executable, the extension, the receipt and `state`. Only the user, SYSTEM and Administrators can read `state`. The registry entry is written last.
- The extension cannot be installed silently: branded Chrome ignores `--load-extension` from version 137, and installing an extension from outside the store requires a managed device. Setup guides the owner through *Load unpacked* for now.
- The generic client adapter prints a standard MCP entry. `verify` launches the registered command exactly as a client would and requires the exact tool list for the selected routes.
- `remove` works from any copy, including the installed one, which finishes deleting itself after it exits. The extension card and the client entry are the owner's to remove. The popup offers the first.
- Host permissions for all http and https sites are required in this milestone. An unpacked install grants them without a prompt. Per-site optional permissions come before any store listing.

### Plain JavaScript extension

The extension is plain JavaScript embedded in the binary, so `cargo build` is the only build step and `install` writes it out. TypeScript can arrive with a store build.

## Support tiers

| Tier | Target | Notes |
| --- | --- | --- |
| 1 · done | Windows x64, Chrome, generic MCP client | This milestone |
| 2 | Edge, Brave | Same extension. Different registration location. |
| 2 | macOS and Linux Chrome, browser-only | JSON host files per browser and 0700/0600 state instead of an ACL |
| 2 | Named clients | Small config writers. Each is verified the same way. |
| 3 | Firefox | Separate build: `allowed_extensions`, no `chrome.debugger` |
| 1 · preview | Windows x64 desktop modes | Native approval bar, window-bound input, explicit browser–desktop handoff |
| Out | Safari, Wayland desktop input, elevated apps, UAC and lock screens | Safari needs a signed macOS app. The rest are OS boundaries. |

## Parallel browser clients

The native host admits up to 16 authenticated connections per paired profile. Admission follows the host proof and precedes any command. The host assigns a random peer ID to each connection. Names from MCP initialization or the command line are display labels only. Requests run serially within one MCP process.

The worker reserves a new tab for the opening peer before waiting for its load. On shared tabs it admits one operation per tab, including any approval wait. A conflict fails immediately. Click and fill require controls from that peer's latest snapshot, and changing the page invalidates other peers' snapshots. Separate tabs have no shared execution queue.

Stop invalidates calls and snapshots and dismisses approvals. Closing the MCP input stream, losing a peer or switching profiles revokes pending work. Close rights expire on disconnect and never transfer to another peer. Browser tabs remain available to the owner. The worker keeps peer state in memory and never reconstructs ownership from a group name or URL.

## Consequences

- Owners get one install folder, one receipt and one remove command, and they can stop the agent from where it is working.
- A generic client has no turn identity, so "never resume in the same turn as a Stop" relies on instructions plus the observe-first rule, not on structure. A client adapter that knows its turns can enforce more.
- Remaining gaps include a restart cap for a host that keeps crashing and support for frames and shadow DOM in snapshots.

## Verification

`cargo test --offline --locked` covers the plan, the tool inventory, Stop and resume, corrupt state and the extension ID. `tests/e2e/browser-windows.mjs` installs into a throwaway folder with a uniquely named host, drives throwaway Chromium profiles and checks attribution, approvals, Stop from the page, Esc and the popup, restart persistence, observe-first, second-profile isolation and clean removal.
