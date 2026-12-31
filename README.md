![Keebzy · Local agent control for Windows, macOS and Linux](docs/media/keebzy-wordmark.png)

<a href="https://github.com/skigsy/Keebzy/raw/refs/heads/main/docs/media/keebzy.mp4">
  <picture>
    <source media="(prefers-reduced-motion: reduce)" srcset="docs/media/keebzy-opening.png">
    <img src="docs/media/keebzy.webp" width="100%" alt="An 18-second animation of agents using Chrome and Windows through Keebzy. Open the full film in 1080p.">
  </picture>
</a>

# Switch AI apps. Keep the same controls.

**Use your local AI agents in Chrome and desktop apps on Windows, macOS and Linux.** Connect Claude Code, Codex, Cursor or VS Code to the same local MCP server. You choose the sites, review actions and can stop every connected agent.

| Platform | Chrome | Desktop | Setup |
| --- | --- | --- | --- |
| Windows x64 | Paired profile | Windows UI Automation | [Windows download 0.5.24](docs/setup.md#requirements) |
| macOS · Apple silicon and Intel | Paired profile | Experimental Accessibility controls and window capture | [Source preview](docs/unix.md) |
| Linux x64 | Paired profile | X11 with AT-SPI. Wayland desktop control is unavailable. | [Source preview](docs/unix.md) |

Mac and Linux builds use the [active window](docs/unix.md#desktop-scope) for individual button and text actions. Mac requires Accessibility and separate screen recording consent. See [what the platform tests cover](docs/verification.md#macos-and-linux) before enabling input. The video shows Windows.

<a id="install-on-windows"></a>
<a id="install-in-one-prompt"></a>

**[Tell your agent](docs/setup.md)**

> Set up https://github.com/skigsy/Keebzy for me. Verify it works in this chat and use it for browser and desktop tasks.

Chrome 116+ for browser control · Local MCP · [Platform tests and limits](docs/verification.md)

<a id="features"></a>
<a id="compare"></a>

| Feature | What it does |
| :--- | :--- |
| **Use the AI you prefer** | |
| [Switch agents freely](docs/setup.md#connect-another-agent) | Connect another agent to the same installation and paired Chrome profile. |
| [Work across Chrome and desktop apps](docs/architecture.md#switch-between-chrome-and-windows) | Move between tabs and desktop apps in one task. Return to the same tab when you’re done. |
| **Work faster** | |
| [Fill a form in one call](docs/reference.md#browser-tools) | Set up to 30 fields, press a button and get the updated form back in a single request. |
| [Check results as you go](docs/reference.md#verified-actions) | Keebzy waits for the right control and checks the result locally, saving trips back to the model. |
| **Stay in control** | |
| [Keep agents on separate tabs](docs/architecture.md#share-a-browser) | One agent can work while another waits for approval. Keebzy blocks conflicting clicks on the same tab. |
| [Choose how much to delegate](docs/reference.md#choose-how-agents-work) | Limit agents to reading, review sensitive actions or let authorized work proceed automatically. |
| [Stop actions across apps](docs/reference.md#while-it-works) | One Stop blocks new Keebzy actions. An action already sent may finish. |

<a id="windows-apps"></a>
<a id="running-several-agents"></a>
<a id="what-if-both-agents-want-the-same-tab"></a>

## [How it works](docs/architecture.md)

[![AI apps, editors and terminal agents connect to one local copy of Keebzy to use Chrome and Windows.](docs/media/connections.png)](docs/architecture.md)

[MIT](LICENSE) © 2026 Micah Robertson · [Font license](docs/reference.md#license)
