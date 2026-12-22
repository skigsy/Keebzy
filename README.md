<div align="center">

<img src="docs/media/keebzy-wordmark.png" width="100%" alt="Keebzy — Run any mix of AI agents in parallel. Browser and desktop control. Cursors for Claude, Codex, T3 Code, Orca, Antigravity and OpenCode.">

# Many agents. One Stop.

**Run Claude Code, Codex and other AI agents side by side in Chrome and Windows.** See who’s working where and stop new actions with one click.

<a href="#install-in-one-prompt"><img src="docs/media/keebzy-install.png" width="272" alt="Install in one prompt"></a>

Windows x64 · Chrome 116+ for browser control · Local MCP · Development preview 0.5.3

[**Try the demo**](https://skigsy.github.io/Keebzy/#try) · [Compare](#compare) · [How it works](#how-it-works) · [Speed](#speed) · [Controls](#controls) · [Questions](#questions) · [Manual](docs/reference.md)

<a href="https://skigsy.github.io/Keebzy/">
  <picture>
    <source media="(prefers-reduced-motion: reduce)" srcset="docs/media/keebzy-opening.png">
    <img src="docs/media/keebzy.webp" width="100%" alt="Six simulated agents work in parallel. Autopilot updates a budget, Copilot waits for approval on an invitation, and Stop halts the team.">
  </picture>
</a>

</div>

## Compare

**Claude can read an invoice in Chrome while Codex updates the spreadsheet in Excel.** Connect both to Keebzy and you can see who’s doing what in one bar. If both try to click the same tab at once, Keebzy blocks the second click.

<img src="docs/media/keebzy-compare.png" width="100%" alt="Keebzy, Codex, Claude, Antigravity, T3 Code, Orca and OpenCode on Windows. Keebzy adds a shared agent bar, tab protection and one Stop across connected apps.">

**Stop all** blocks new actions through Keebzy. Your chats keep running, and an action already sent can finish.

<details>
<summary><strong>Read the comparison and check the sources</strong></summary>

| On Windows | **Keebzy** | Codex | Claude | Antigravity | T3 Code | Orca | OpenCode |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| Click and type on websites | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ |
| Work directly in your Chrome profile | ✓ | ✓ | ✓ | ✓ | — | — | — |
| Control Windows desktop apps | ✓ | ✓ | ✓ | — | — | ✓ | — |
| **Across separate AI apps** | | | | | | | |
| Block conflicting clicks on the same tab | ✓ | — | — | — | — | — | — |
| See all connected agents in one bar | ✓ | — | — | — | — | — | — |
| Stop new actions across apps at once | ✓ | — | — | — | — | — | — |

A ✓ means the app supports this on Windows, including through its own browser extension. A dash means the guides below don’t list it as a native feature. Availability varies by plan and setup. Keebzy uses the combined browser and desktop install here.

- [Codex](https://help.openai.com/en/articles/20001277-using-the-built-in-browser-in-the-chatgpt-desktop-app) supports its own Chrome extension and [Windows desktop control](https://help.openai.com/en/articles/11391654-chatgpt-business-release-notes). [Claude Desktop](https://support.claude.com/en/articles/14128542-let-claude-use-your-computer-in-cowork) offers both through computer use and Claude in Chrome.
- [Antigravity](https://antigravity.google/docs/separate-chrome-profile) can use your running Chrome profile in the IDE, CLI and eligible business accounts. Its personal app has a separate browser.
- [T3 Code](https://t3.codes/docs/browser), [Orca](https://orca.dev/docs/browser/profiles) and [OpenCode](https://opencode.ai/changelog/v2.4.0) can import sign-ins into their own browsers. [Orca also controls desktop apps](https://orca.dev/docs/cli/computer-use). T3 Code can also enable Claude’s Chrome integration. OpenCode offers [Browse](https://opencode.ai/product/browse) as a separate tool for your regular browser.

The last three rows cover agents working from separate apps on the same PC, such as Claude Desktop and Codex. Running several agents inside one app is a different setup.

</details>

<img src="docs/media/keebzy-opening.png" width="100%" alt="Claude reads an $84.20 invoice in Chrome while Codex edits an expense report in Windows.">

## How it works

<img src="docs/media/keebzy-icon-plug.png" width="26" align="absmiddle" alt=""> **Bring your AI app.** Keebzy gives each connected app the same browser and desktop tools through the Model Context Protocol (MCP). Switch apps without rebuilding your setup. Each app still has its own chat history.

<img src="docs/media/keebzy-anyapp.png" width="100%" alt="Claude, Codex, Antigravity, T3 Code, Orca and OpenCode connect to the same local Keebzy tools through MCP.">

<img src="docs/media/keebzy-icon-apps.png" width="26" align="absmiddle" alt=""> **Choose your Chrome profile.** Load the extension in your usual Chrome profile to keep your logins, tabs and extensions, or use a dedicated profile to limit access.

<img src="docs/media/keebzy-chrome.png" width="100%" alt="An agent opens a quarterly report in an existing, signed-in Chrome profile.">

## Choose how agents work

Keebzy starts in **Copilot**. Choose a default in the owner controls, set a preference for an integration or override one session. The session wins, then the integration, then your default. Use the inheritance option to clear an override. A site, prompt or tool call cannot change modes.

| Mode | What happens |
| --- | --- |
| **Autopilot** | Keebzy runs authorized actions without asking you to approve them, including submissions and deletions. Choose it only where you trust the agent to act. OS prompts, site permissions, blocked targets, protected windows and the agent app’s own limits still apply. |
| **Copilot** | Review consequential actions. For a named cleanup, check the profile and remaining names. **Allow once** covers one item and its matching dialog. **Allow all** covers the displayed list, even when the agent works through it one item at a time. Revoke the rest at any time. |
| **Passenger** | Agents can inspect permitted open pages and windows and report what they find. They cannot navigate, type, click, edit or submit. |

**Allow all pending** applies only to requests shown in that queue. Later requests stay pending. Closing the review leaves it undecided. Stop and Esc remain available in every mode. After a disconnect or a change in authority, check what happened before continuing. Never repeat an uncertain write.

### Running several agents

<img src="docs/media/keebzy-icon-crew.png" width="26" align="absmiddle" alt=""> **Tell agents apart at a glance.** New tabs are grouped by agent. Each new name gets a random color, even for an app Keebzy has never seen. Keebzy remembers the color on this PC.

To change it, click the colored dot in the Chrome popup or the agent’s row in the expanded desktop overlay. Pick one of eight colors or choose **Auto** to restore the original.

<img src="docs/media/keebzy-swarm.png" width="100%" alt="Claude, Codex and T3 Code have separate tab groups. The color picker shows eight swatches and an Auto button for Codex.">

<img src="docs/media/keebzy-icon-see.png" width="26" align="absmiddle" alt=""> **See the whole team.** Choose an agent in the Chrome popup to jump to its tab. One floating controller covers Chrome and Windows. It shows the task name above the agent and fades out when work ends. Choose a face to see the details or open a waiting review. Right-click to move the controller, change settings or stop everyone and close it. Closing it leaves Stop in place.

<img src="docs/media/keebzy-presence.png" width="100%" alt="One overlay shows Claude reading an invoice, Codex editing an expense report and Orca checking a calendar, with Stop all in reach.">

**Different tabs can run in parallel.** Keebzy accepts up to 16 browser connections. On a shared tab, a conflicting request gets `tab_busy` before the action is sent. If the page changed, the agent needs a fresh snapshot.

<img src="docs/media/keebzy-crew.png" width="100%" alt="Claude has the invoice tab. Codex gets a busy response and its click never goes through.">

### Windows apps

On a combined install, use the same connection to enter data in a desktop app, even when there’s no web version. Keebzy reads controls through Windows UI Automation. Your chosen mode controls reviews. Windows actions run one at a time.

## Speed

Use `fill_form` or `desktop_fill` for ordinary static fields. Both return an observation after the action. When a button appears only after the previous step finishes, `run_verified` can wait for the exact control and check the result locally.

In [controlled Windows trials](docs/trials.md), a synthetic Chrome dialog needed one MCP call instead of five. A two-step Windows interaction used fewer calls but took longer. These measurements exclude model time.

## Controls

![Three active agents and Stop all](docs/media/desk.png)

Open the capsule to see what each agent is doing. Click a colored dot to choose one of eight colors or return to Auto. The Chrome popup, tab group and named cursor use the same preference. The browser uses the nearest color available for a tab group.

| Managed Windows roster | Chrome popup |
| --- | --- |
| ![Agent color picker](docs/media/agent-colors.png) | ![Connected Chrome profile](docs/media/chrome.png) |

![Stopped with all three agents held](docs/media/stop.png)

The managed desk also lets you pause one agent, inspect its routes or end a session. Resume releases only the selected scope. The next action requires a fresh observation.


<img src="docs/media/keebzy-icon-stop.png" width="26" align="absmiddle" alt=""> **Stop every connected agent.** Click **Stop** or press **Esc** on the controlled page or while the desktop bar is visible. Keebzy blocks new actions across the installation, even after a restart or upgrade. An action already sent may finish. Check the result before choosing **Resume**.

<img src="docs/media/keebzy-stop.png" width="100%" alt="Esc stops new Keebzy actions from Claude, Codex, Orca and T3 Code together.">

<img src="docs/media/keebzy-icon-ask.png" width="26" align="absmiddle" alt=""> **Check the destination.** Copilot asks before recognized payments and sensitive desktop actions. Check the amount, recipient and attachments. Unfamiliar or translated controls can go unrecognized. Clipboard replacement and pasting are separate actions.

For a list of named items, **Allow once** covers one item and its confirmation. **Allow all** covers the names shown in the review, even if each dialog opens separately. Revoke the remaining permission from the progress card. **Allow all pending** is a separate choice for the requests already in the queue.

![Review 38 named skills before deleting them](docs/media/keebzy-approval.png)

<img src="docs/media/keebzy-icon-yield.png" width="26" align="absmiddle" alt=""> **Share control with other apps.** By default Keebzy checks for Muse session events and a [Windows signal](docs/reference.md#external-controllers) other apps can use. During a detected session, agents can read, pending approvals close and new writes are refused. Unsignaled sessions can go undetected.

<img src="docs/media/keebzy-yield.png" width="100%" alt="When another controller is detected, Keebzy switches to read only. Agents must check the target again afterwards. Refused actions never replay.">

<img src="docs/media/keebzy-icon-local.png" width="26" align="absmiddle" alt=""> **Know what leaves your PC.** Keebzy runs locally without a Keebzy account. Your AI app can send page text, screenshots and tool results to its provider. Use a separate Chrome profile for sensitive work and enter credentials yourself.

## Install in one prompt

**Change modes and settings from an agent or terminal.** The distribution includes `KeebzyMode.exe` beside the installer. Run `KeebzyMode show` to inspect effective modes, settings and permissions, or `KeebzyMode set autopilot` / `KeebzyMode setting ask false` / `KeebzyMode permission https://example.com allow` to update Keebzy directly without opening the UI. [CLI mode and settings reference](docs/reference.md#native-mode-and-settings-cli).

On Windows x64, open **KeebzySetup.exe** from a verified build. Choose browser, desktop or both. Select **Install Keebzy** to confirm. The installer walks you through pairing and checks the installed tools. Browser control requires Chrome 116+ and a separate extension pairing step. Desktop control requires an interactive, non-elevated Windows session. Use an AI app with local MCP support.

For source builds, follow the [prerequisites and commands](docs/reference.md). Choose a [setup profile](docs/reference.md#setup-profiles) or configure protected apps, blocked sites and controller coexistence individually.

Paste this into an agent that can run commands on your PC. For manual setup, follow the [build and install guide](docs/reference.md).

```text
Install Keebzy on this Windows PC from https://github.com/skigsy/Keebzy.
Read AGENTS.md and docs/reference.md first. Check the build requirements
and tell me what's missing. Ask whether I want browser control, desktop
control or both. Build it, show me the plan and install only what I choose.
For browser control, guide me through loading the extension in the Chrome
profile I choose and granting site access. With my permission, connect
this app, run verify and
show me Stop, Esc, Resume, approvals and removal.
```

Chrome requires debugger access at install time. Ordinary actions use extension APIs. Only an explicit trusted click, trusted key or exact-tab screenshot can attach the debugger to a single observed tab. Chrome may show a debugging banner during that action.

For browser control, you’ll click **Load unpacked** in Chrome. Pin Keebzy and open **Site access**. Enter a website address and choose **Allow this site**. Tab screenshots require **Allow all sites and tab screenshots**.

## Questions

<details>
<summary><strong>Which AI apps can I connect?</strong></summary>

Keebzy can add its configuration to Claude Code, Claude Desktop, Cursor, Windsurf, Cline, VS Code and Codex. It backs up the settings file first. For T3 Code, Antigravity or another compatible client, add the local server entry from the [manual](docs/reference.md).

</details>

<details>
<summary><strong>What can agents see?</strong></summary>

Agents can receive page text, URLs, screenshots, accessible desktop content and controls. Keebzy masks recognized sensitive fields and refuses automated browser fills of recognized secrets. Plain text, images and custom controls can still reveal private information. Only connect apps you trust.

</details>

<details>
<summary><strong>What stays on my PC?</strong></summary>

Each time Keebzy writes to its local activity log, it drops entries older than 30 days and keeps the newest 10,000 events at most. See [access and local data](docs/reference.md#access-and-local-data) for what’s recorded.

</details>

<details>
<summary><strong>What happens after Stop?</strong></summary>

Check whether the last action took effect. Choose **Resume** on the controller or explicitly ask the agent to resume. It must observe the page or window again before acting.

</details>

<details>
<summary><strong>Which Windows apps work?</strong></summary>

Standard controls exposed through Windows UI Automation work best. Elevated windows are off limits, password managers are blocked by default and custom interfaces may hide their controls.

</details>

<details>
<summary><strong>Can I use macOS, Linux, Edge or Brave?</strong></summary>

This preview supports Windows x64 and Chrome. The [porting guide](docs/porting.md) explains how to add other systems, browsers and AI clients.

</details>

<details>
<summary><strong>How do I upgrade or remove Keebzy?</strong></summary>

Follow [upgrade or remove](docs/reference.md#upgrade-or-remove) to keep pairing, Stop state and activity history during an upgrade, or to uninstall the extension, local tools and client entry. Changes agents made in apps and websites remain.

</details>

## Tool reference

The [full manual](docs/reference.md) covers browser and Windows actions, batch forms, MCP configuration, troubleshooting and local data. The [porting guide](docs/porting.md) covers development.

## Keep Keebzy handy

**Star this repo** to find it again when you set up your next AI app. For new versions, choose **Watch → Custom → Releases**.

If your agents also edit the same codebase, [Veebzy](https://github.com/skigsy/Veebzy) coordinates file ownership and handoffs between them.

## License

[Apache License 2.0](LICENSE).
