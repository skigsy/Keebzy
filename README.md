![Keebzy · Local agent control for Windows, macOS and Linux](docs/media/keebzy-wordmark.png)

<a href="https://github.com/skigsy/Keebzy/raw/refs/heads/main/docs/media/keebzy.mp4">
  <picture>
    <source media="(prefers-reduced-motion: reduce)" srcset="docs/media/keebzy-opening.png">
    <img src="docs/media/keebzy.webp" width="100%" alt="An 18-second animation of agents using Chrome and Windows through Keebzy. Open the full film in 1080p.">
  </picture>
</a>

# Switch AI apps. Keep the same controls.

**Use your local AI agents in Chrome and desktop apps on Windows, macOS and Linux.** Connect Claude Code, Codex, Cursor, VS Code or any MCP client to one local binary. Choose your sites, review sensitive actions and stop every connected agent with one click or `Esc`.

## Get started in one chat

Copy this into your AI app of choice (Claude Code, Codex, Cursor, VS Code or any assistant that can run commands):

> Install https://github.com/skigsy/Keebzy for me, set up Chrome and desktop control, and connect the AI apps I want to use with it. Walk me through it in plain English with zero jargon by default, ask only what you need, and finish everything in this chat.

Your assistant installs Keebzy, sets up Chrome (via the paired extension or zero-extension Direct CDP) and desktop control, wires up the AI apps you name, and verifies a live check before finishing.

Prefer manual commands or direct downloads? See [INSTALL.md](INSTALL.md).

| Platform | Chrome | Desktop | Setup |
| --- | --- | --- | --- |
| Windows x64 | Paired extension or Direct CDP | Parallel Windows UI Automation | [INSTALL.md](INSTALL.md) (Windows download `0.6.0`) |
| macOS · Apple silicon and Intel | Paired extension or Direct CDP | Experimental Accessibility controls and window capture | [INSTALL.md](INSTALL.md) · [Unix notes](docs/unix.md) |
| Linux x64 | Paired extension or Direct CDP | X11 with AT-SPI (Wayland desktop control unavailable) | [INSTALL.md](INSTALL.md) · [Unix notes](docs/unix.md) |

Chrome 116+ (extension) or Chrome 144+ (Direct CDP) · Local MCP · [Platform tests and limits](docs/verification.md)

macOS and Linux desktop control acts on the active window (macOS also requires Accessibility and Screen Recording consent); the video shows Windows.

<a id="install-on-windows"></a>
<a id="install-in-one-prompt"></a>
<a id="features"></a>
<a id="compare"></a>

| Feature | What it does |
| :--- | :--- |
| **Use the AI you prefer** | |
| [Switch agents freely](INSTALL.md#step-3--connect-their-ai-apps-in-this-same-chat) | Connect another agent to the same installation and browser session. |
| [Work across Chrome and desktop apps](docs/architecture.md#switch-between-chrome-and-windows) | Move seamlessly between Chrome tabs and Windows apps in one task with no route handoffs. |
| **Work faster** | |
| [Run agents in parallel](docs/architecture.md#share-a-browser) | Agents work across separate Chrome tabs and separate Windows apps simultaneously without stealing focus. |
| [Fill a form in one call](docs/reference.md#browser-tools) | Set up to 30 fields, submit and get the updated page back in a single request. |
| [Check results as you go](docs/reference.md#verified-actions) | Keebzy waits for the right control and verifies the result locally, saving trips back to the model. |
| **Stay in control** | |
| [Choose how much to delegate](docs/reference.md#choose-how-agents-work) | Passenger (read-only), Copilot (review sensitive actions) or Autopilot (authorized work runs automatically). |
| [Stop actions across apps](docs/reference.md#while-it-works) | One Stop or `Esc` blocks new Keebzy actions across browser and desktop. An action already sent may finish. |

<a id="windows-apps"></a>
<a id="running-several-agents"></a>
<a id="what-if-both-agents-want-the-same-tab"></a>

## [How it works](docs/architecture.md)

[![AI apps, editors and terminal agents connect to one local copy of Keebzy to use Chrome and Windows.](docs/media/connections.png)](docs/architecture.md)

[MIT](LICENSE) © 2026 Micah Robertson · [Font license](docs/reference.md#license)
