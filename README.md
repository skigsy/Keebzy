<div align="center">

<img src="docs/media/keebzy-wordmark.png" width="100%" alt="Keebzy — Run any mix of AI agents in parallel. Browser and desktop control. Cursors for Claude, Codex, T3 Code, Orca, Antigravity and OpenCode.">

# Many agents. One Stop.

**Run Claude Code, Codex and other AI agents side by side in Chrome and Windows.**

[**Try the simulation**](https://skigsy.github.io/Keebzy/#try) · [**Windows download and permissions**](#install-on-windows) · [Manual](docs/reference.md)

Windows x64 · Chrome 116+ for browser control · Local MCP · Source preview 0.5.6

</div>

## What if both agents want the same tab?

Claude has an invoice open in Chrome. Codex tries to navigate that tab to another page. Keebzy refuses the request before the page changes.

> Another agent is using this tab. No action sent. Choose another tab.

Codex can keep working in its own tab. The shared bar shows which agent is doing what. **Stop** blocks new actions through Keebzy across connected apps. An action already sent may finish.

[Inspect the two-client test](https://github.com/skigsy/Keebzy/blob/0528ef66472bde579b6f3e59cff62bee193e08e9/tests/e2e/browser-windows.mjs#L1054-L1077) · [See how tab ownership works](https://github.com/skigsy/Keebzy/blob/0528ef66472bde579b6f3e59cff62bee193e08e9/extension/worker.js#L505-L511)

<a href="https://skigsy.github.io/Keebzy/">
  <picture>
    <source media="(prefers-reduced-motion: reduce)" srcset="docs/media/keebzy-opening.png">
    <img src="docs/media/keebzy.webp" width="100%" alt="Six simulated agents work in parallel. Autopilot updates a budget, Copilot waits for approval on an invitation, and Stop halts the team.">
  </picture>
</a>

*The interactive demo simulates six agents. You can try it without installing Keebzy.*

<a id="install-in-one-prompt"></a>

## Install on Windows

[Download KeebzySetup.exe for Windows x64](https://github.com/skigsy/Keebzy/releases/latest/download/KeebzySetup.exe) · [ZIP and release details](https://github.com/skigsy/Keebzy/releases/latest) · [Build from source](docs/reference.md#start-with-an-agent)

The installer is unsigned. The download links follow the latest published release, which can lag behind this branch. Check the version and source on the release page and review the permissions below before installing.

1. Choose browser control, desktop control or both. Use an AI app with local MCP support. Desktop control needs an interactive, non-elevated Windows session.
2. For Chrome, use a profile you choose. Enable Developer Mode, load the unpacked extension and pair it. Chrome requires debugger permission at install time. Ordinary actions use extension APIs. [Read about trusted actions and screenshots](docs/reference.md).
3. Pin the extension and allow only the sites you want agents to use. Tab screenshots require **Allow all sites and tab screenshots**. A dedicated profile lets you keep your usual logins separate.
4. Confirm the connection in the installer. Find **Stop** and **Resume** before giving an agent a task. [Upgrade or remove Keebzy](docs/reference.md#upgrade-or-remove).

## Choose how agents work

Keebzy starts in **Copilot**. A session override takes precedence over the integration setting, then the default.

Web pages and Keebzy’s browser actions can’t change the mode. An agent with separate permission to run local commands under the installing Windows account may be able to change it through the [native CLI](docs/reference.md#native-mode-and-settings-cli). Those changes preserve Stop holds and never approve pending requests.

| Mode | What happens |
| --- | --- |
| **Autopilot** | Keebzy runs authorized actions without asking you to approve them, including submissions and deletions. Choose it only where you trust the agent to act. OS prompts, site permissions, blocked targets, protected windows and the agent app’s own limits still apply. |
| **Copilot** | Review consequential actions. For a named cleanup, check the profile and remaining names. **Allow once** covers one item and its matching dialog. **Allow all** covers the displayed list, even when the agent works through it one item at a time. Revoke the rest at any time. |
| **Passenger** | Agents can inspect permitted open pages and windows and report what they find. They cannot navigate, type, click, edit or submit. |

**Allow all pending** applies only to requests shown in that queue. Later requests stay pending. Closing the review leaves it undecided. Stop and Esc remain available in every mode. After a disconnect or a change in authority, check what happened before continuing. Never repeat an uncertain write.

## How it works

<a id="running-several-agents"></a>
<a id="windows-apps"></a>

Each connected app uses Keebzy’s local MCP server. Separate Chrome tabs can run in parallel. A conflicting request on a busy tab gets `tab_busy`. Windows desktop actions run one at a time through Windows UI Automation.

If you already use a browser automation tool, try connecting **two separate AI apps** to the same installation. Check who owns a tab, what the other app sees when it tries to navigate there and whether Stop blocks the next action from both. Keebzy can only enforce these controls for actions routed through it.

<img src="docs/media/keebzy-crew.png" width="100%" alt="Claude has the invoice tab. Codex gets a busy response and its click never goes through.">

## Speed

Use `fill_form` or `desktop_fill` for ordinary static fields. Both return an observation after the action. When a button appears only after the previous step finishes, `run_verified` can wait for the exact control and check the result locally.

In [controlled Windows trials](docs/trials.md), a synthetic Chrome dialog needed one MCP call instead of five. A two-step Windows interaction used fewer calls but took longer. These measurements exclude model time.

## Controls

![Three active agents and Stop all](docs/media/desk.png)

The managed desk also lets you pause one agent, inspect its routes or end a session. Resume releases only the selected scope. The next action requires a fresh observation. Run `keebzy holds` to see what’s paused and why. An owner with a separate signing key can [release a single route remotely](docs/reference.md#find-and-release-a-managed-pause).


<img src="docs/media/keebzy-icon-stop.png" width="26" align="absmiddle" alt=""> **Stop every connected agent.** Click **Stop** or press **Esc** on the controlled page or while the desktop bar is visible. Keebzy blocks new actions across the installation, even after a restart or upgrade. An action already sent may finish. Check the result before choosing **Resume**.

<img src="docs/media/keebzy-stop.png" width="100%" alt="Esc stops new Keebzy actions from Claude, Codex, Orca and T3 Code together.">

<img src="docs/media/keebzy-icon-ask.png" width="26" align="absmiddle" alt=""> **Check the destination.** Copilot asks before recognized payments and sensitive desktop actions. Check the amount, recipient and attachments. Unfamiliar or translated controls can go unrecognized. Clipboard replacement and pasting are separate actions.

For a list of named items, **Allow once** covers one item and its confirmation. **Allow all** covers the names shown in the review, even if each dialog opens separately. Revoke the remaining permission from the progress card. **Allow all pending** is a separate choice for the requests already in the queue.

![Review 38 named skills before deleting them](docs/media/keebzy-approval.png)

<img src="docs/media/keebzy-icon-yield.png" width="26" align="absmiddle" alt=""> **Share control with other apps.** Keebzy checks for [other automation controllers](docs/reference.md#external-controllers) through a Windows signal and, where available, Muse session events. During a detected session, agents can read, pending approvals close and new writes are refused. Unsignaled sessions can go undetected.

<img src="docs/media/keebzy-yield.png" width="100%" alt="When another controller is detected, Keebzy switches to read only. Agents must check the target again afterwards. Refused actions never replay.">

<img src="docs/media/keebzy-icon-local.png" width="26" align="absmiddle" alt=""> **Know what leaves your PC.** Keebzy runs locally without a Keebzy account. Your AI app can send page text, screenshots and tool results to its provider. Use a separate Chrome profile for sensitive work and enter credentials yourself.

## Compare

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

Choose **Watch → Custom → Releases** for updates.

If your agents also edit the same codebase, [Mineframe](https://github.com/skigsy/Mineframe) coordinates file claims and handoffs between them.

## License

[Apache License 2.0](LICENSE).
