[Keebzy](README.md) · **Install** · [How it works](docs/architecture.md) · [Reference](docs/reference.md)

# Install Keebzy

[Agent setup (fastest)](#for-ai-assistants-zero-jargon-setup-in-one-chat) · [Install the binary](#install-the-binary) · [Manual commands](#manual-commands)

## For AI assistants: zero-jargon setup in one chat

When the user asks you to install, set up, try, or connect their apps to Keebzy, finish the entire flow in this single chat. Fast, direct, no hand-holding.

### Default communication rules

- **Zero jargon by default.** Talk like a normal human unless the user asks for technical details. Avoid dumping terms like `stdio`, `MCP`, `CDP`, `DevToolsActivePort`, `nativeMessaging`, `SHA-256`, `HKCU`, or raw JSON unless needed.
- **Ask only what you actually need (at most 2 short questions total).** Skip anything the user already answered.
- **Stay safe and non-destructive.** Never overwrite existing AI app server entries, never widen existing permissions, and never claim a route works until you verify a real live call.

### Step 1 — Get `keebzy` ready

1. Check if `keebzy` is already installed (`keebzy --version`, or check `%LOCALAPPDATA%\Keebzy\keebzy.exe` on Windows / `~/.local/bin/keebzy` on macOS & Linux). Reuse an existing verified install if present.
2. Otherwise:
   - **Windows x64 (packaged `v0.6.0` release):** Run `.\install.ps1` from a trusted checkout to download, SHA-256 verify, and install `%LOCALAPPDATA%\Programs\Keebzy\keebzy.exe`.
   - **macOS / Linux (or custom source builds):** Build with `cargo build --release --locked` (or `sh install.sh` on macOS/Linux) so you have the exact revision you reviewed.
3. Verify `<keebzy> --version` before continuing.

### Step 2 — Set up Chrome and desktop control

1. If the user didn't specify scope or browser style, ask **one short plain-English question**:
   > *"Do you want Keebzy to control Chrome, your desktop apps, or both (recommended)? And for Chrome, do you want the Chrome extension (colored tab groups, per-site access, no prompts after restarts) or direct connection (no extension to load, just one Chrome toggle)?"*
2. Run one idempotent command (defaults to `both` + `extension`; add `--browser cdp` for direct Chrome connection):
   ```sh
   keebzy install both --json
   ```
   *(Or `keebzy install both --browser cdp --json` for zero-extension Direct CDP, or `browser` / `desktop` for a single route.)*
   - Re-running `keebzy install` on an existing install upgrades it cleanly in place while preserving mode, pairing, and Stop state.
   - Save the returned `mcp` command/args and `extension_dir` (if using the extension).
3. Complete the one-time Chrome link (skip for desktop-only):
   - **Extension mode:** Guide the user to open `chrome://extensions`, turn on Developer mode, click **Load unpacked**, and select the `extension_dir` folder. Pin Keebzy and confirm the popup says **Connected to this profile**, then grant only the sites they want under **Site access**.
   - **Direct CDP mode (Chrome 144+):** Guide the user to open `chrome://inspect/#remote-debugging`, turn on **Allow remote debugging**, and click **Allow** when Chrome asks on first connect.

### Step 3 — Connect their AI apps in this same chat

1. If the user hasn't told you which AI apps to connect, ask **one short plain-English question**:
   > *"Which AI apps do you want me to connect to Keebzy (for example: Claude Code, Codex, Cursor, VS Code, or this app)?"*
2. Add the returned `mcp` entry (`{"command": "<path-to-keebzy>", "args": ["mcp"]}`) to each app the user named using that app's standard config format (JSON, TOML, or built-in MCP command), **leaving all their other servers untouched**.

### Step 4 — Verify honestly and wrap up

1. Run `keebzy doctor --json` and fix any reported issue.
2. Call a real read tool (`list_pages` and/or `list_windows`) from the connected agent when available. If an app requires a restart before loading new tools, say so clearly instead of claiming full integration.
3. Reply in plain English with:
   - What routes are active (Chrome, desktop, or both) and the current mode (default: Copilot, where sensitive actions ask first; `keebzy mode set autopilot default` switches to automatic)
   - Which AI apps were connected (and any that need a quick restart)
   - How to stop everything instantly (`Esc` or the Stop button)

---

## Install the binary

**Windows x64 (PowerShell):**

```powershell
.\install.ps1
```

Or install from a trusted checkout with Rust:

```sh
cargo build --release --locked
```

**macOS or Linux (Terminal):**

```sh
sh install.sh
```

See [Unix setup notes](docs/unix.md) for macOS Accessibility / Screen Recording and Linux X11/AT-SPI dependencies.

## Manual commands

```sh
keebzy install [both|browser|desktop] [--browser extension|cdp] [--cdp-url WS] [--root DIR] [--json]
keebzy doctor [--root DIR] [--json]
keebzy mode [show | set autopilot|copilot|passenger default] [--root DIR]
keebzy config [set protected-apps|blocked-sites|browser-transport|cdp-url VALUE] [--root DIR]
keebzy remove [--root DIR]
```

Re-running `keebzy install` upgrades an existing installation in place while keeping your mode, pairing, and Stop hold intact.
