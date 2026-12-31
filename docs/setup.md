[Keebzy](../README.md) · **Setup** · [How it works](architecture.md) · [Reference](reference.md)

# Set up Keebzy from your agent

Give your agent the [request in the README](../README.md#install-on-windows). The agent sets up the requested routes and checks the connection from your conversation. You decide which apps, profile and sites it can use.

## Requirements

On **macOS (Apple silicon or Intel) and Linux x64**, follow the [source setup and permission guide](unix.md). The installation commands below cover **Windows x64**. Browser control uses Chrome 116 or later. Desktop control needs a signed-in, non-elevated interactive desktop. This preview is unsigned. The setup script checks the [Windows release](https://github.com/skigsy/Keebzy/releases/tag/v0.5.24) against its pinned SHA-256 before launching it.

An agent with permission to run local commands can set up Keebzy. Once connected, agents can use local MCP over standard input and output or the [terminal client](#terminal-access). A cloud chat with neither route cannot reach your PC. Your AI app may send results to its provider. Review [what agents can see](reference.md#access-and-local-data).

## Instructions for the agent

Work in a trusted copy of this repository on the target PC. Use the host’s approved integration if it already provides Keebzy. Respect the current mode, blocked targets, holds and permissions. If you already have the tools, go straight to [the connection check](#verify-this-conversation).

On macOS or Linux, follow [Unix setup](unix.md), then [pair Chrome](#pair-chrome) if needed and [verify the conversation](#verify-this-conversation) over MCP. The PowerShell setup and terminal client are for Windows.

### Find or set up the local runtime

1. Check the app’s existing MCP entry first. From the repository root, run `.\scripts\agent-setup.ps1` in PowerShell. Pass `-Root` on every call for a custom installation. Reuse a working setup. Leave managed installations under their existing controller.
2. For a new setup, use the scope the user requested. If unclear, ask whether they want Chrome, desktop or both. Preview it with `.\scripts\agent-setup.ps1 -Mode both`, replacing `both` with `browser` or `desktop` for a single route. Explain the access and unsigned local runtime before making changes. Browser setup registers a native messaging host for this Windows user. Desktop setup adds a local helper.
3. With permission, run the same command with `-Apply`. The script downloads and checks the runtime without opening an installer. For an offline setup, supply the matching release binary with `-Package`. Retain the returned root. Do not change existing access, upgrade or replace a different build just to connect.
4. [Connect the current app](#connect-another-agent). For Chrome, complete [profile pairing](#pair-chrome) and repeat the check. If the script returns `stopped`, leave Stop in effect. For `verify_existing`, confirm the existing build through its own trusted installation records before running it. A different scope or an incomplete installation needs a deliberate repair. Do not install a second copy.

### Connect another agent

Connect each new app to the existing runtime. A new agent uses its own conversation and permissions. It does not inherit another agent’s chat.

For a supported client, add `-Client <id>` to the approved `-Apply` command. This backs up existing settings before adding an entry and preserves an existing Keebzy registration. The built-in configuration writers support `claude-code`, `claude-desktop`, `cursor`, `windsurf`, `cline`, `vscode` and `codex`.

For any other local MCP client, use its supported configuration method. Set the command to the absolute path returned in `command` and the argument to `mcp`. Use the client’s normal reload if needed. If the current conversation cannot load the new tools and the host permits local commands, use the terminal client. Never use it to get around denied access, an approval or Stop.

### Pair Chrome

Use the profile the owner chose. For a new pairing, open `chrome://extensions`, enable Developer mode and use **Load unpacked** with the returned `extension` folder. Help directly if permitted. Leave protected prompts to the owner. Check **Connected to this profile** in the popup. When a profile is already paired, reopen it instead of switching profiles.

Chrome requires the debugger permission at installation. Ordinary work uses extension APIs. An explicit trusted click, navigation key or screenshot can attach to a single observed tab. Under **Site access**, grant only the requested sites. A site grant covers that scheme and host across ports. Tab screenshots require the broader **Allow all sites and tab screenshots** grant. Never expand access automatically.

### Terminal access

Use a separate session for each conversation. The script keeps one local MCP process alive between commands. Run the following in PowerShell from the checkout. Supply the verified `-Root` on start for a custom path. Set `-Client` to the actual agent name.

```powershell
$session = (.\scripts\terminal.ps1 start -Client 'Terminal' | ConvertFrom-Json).session
.\scripts\terminal.ps1 tools -Session $session
```

Keep the returned session ID private. If the shell resets between calls, pass that same ID in each invocation. Use `call -Session $session -Tool <name>` and pass a JSON object through the pipeline or `-Arguments`. Read the tool result in `content` and check for errors. Keep calls sequential and reuse the latest observation. If a result is uncertain, inspect the target before continuing. Never repeat an uncertain action.

At the end of the task run `.\scripts\terminal.ps1 stop -Session $session`. This closes just that conversation. Idle sessions expire after 15 minutes. Start a new one and observe again after expiry.

### Verify this conversation

Call the requested tools **from the agent that will do the work**. With local MCP, invoke them directly. For the terminal connection, use the session from above. Run only the checks for the requested routes.

```powershell
.\scripts\terminal.ps1 call -Session $session -Tool list_pages
.\scripts\terminal.ps1 call -Session $session -Tool list_windows
```

For Chrome, confirm the paired profile is connected and the loaded extension matches the host. Check for a successful page list. For desktop, check for a successful window list. Lists can be empty. Avoid including private window and tab titles in the report. Switching routes invalidates prior observations.

**Only report the routes that worked here.** A saved configuration, `check_session` result or successful `verify` alone does not prove the agent can use Keebzy. If a grant or reconnect is still needed, say exactly which one. Keep the verified connection for the requested work.

[Modes and approvals](reference.md#choose-how-agents-work) · [Stop and Resume](reference.md#while-it-works) · [Upgrade or remove](reference.md#upgrade-or-remove) · [Build from source](reference.md#setup-commands-what-the-agent-runs)
