[Keebzy](../README.md) · [Setup](setup.md) · [Verification](verification.md)

# Set up Keebzy on macOS or Linux

Use the current source checkout as the signed-in desktop user. The **0.5.24 download is Windows-only**. Current source still uses that version for host and extension compatibility. Record the Git revision when reporting problems.

## Requirements

Use current stable Rust, a C compiler for bundled SQLite, a local MCP client and a graphical login. Browser access requires Google Chrome 116 or later with unpacked extensions allowed. Use a standard user profile. Sandboxed browsers and custom Chrome data directories may look elsewhere for the host.

- **macOS** · Apple silicon or Intel, Xcode Command Line Tools and Python 3.12 available as `python3.12`. Use the native architecture of the Mac.
- **Linux** · Ubuntu 24.04 x64 with system Python 3.12. For native control use a local X11 session with an EWMH window manager, a session bus and accessibility enabled. The test environment installs the following packages in addition to Rust.

```sh
sudo apt-get install build-essential python3-venv python3-pyatspi python3-xlib \
  gir1.2-gtk-3.0 at-spi2-core libegl1 libgl1 libxcb-cursor0 libxkbcommon-x11-0 \
  libxcb-icccm4 libxcb-keysyms1 libxcb-shape0 libxcb-xinerama0
```

## Install and connect

Check for an existing client entry first. From a trusted checkout, choose **browser**, **desktop** or **both** with the owner. For Chrome only, run

```sh
sh scripts/setup-unix.sh install browser --json
```

The script installs Python dependencies in `~/.local/share/keebzy-runtime` and builds Keebzy with the locked Cargo dependencies. It uses PySide6 Essentials for the owner window, PyObjC on Mac and system desktop bindings on Linux. Keep this environment private. Never run setup as root.

| Location | macOS | Linux |
| --- | --- | --- |
| Default install | `~/Library/Application Support/Keebzy` | `~/.local/share/Keebzy` |
| Chrome registration | `~/Library/Application Support/Google/Chrome/NativeMessagingHosts/keebzy.json` | `~/.config/google-chrome/NativeMessagingHosts/keebzy.json` |

Linux respects absolute XDG data and config locations and Chrome’s config override. Keep the same environment for verification, upgrade and removal. To customize the install, add `--root "/absolute/path"` and use that root for upgrades.

1. Use the returned `mcp.command` and `mcp.args` in the agent’s local stdio configuration. The command is the absolute installed `keebzy` path with argument `mcp`. Use the same logged-in desktop session.
2. For Chrome, [pair the selected profile](setup.md#pair-chrome) using the returned extension directory. Pin the extension. Site grants and browser Copilot reviews live in its popup.
3. Run the installed command with `verify --json`. Reopen the client and call `list_pages` or `list_windows` for each requested route. Check the visible owner bar and the actual results. Verification of files and tools alone cannot confirm OS consent or a live browser.
4. Only the owner chooses Passenger, Copilot or Autopilot. The default is Copilot. The owner can use the installed command with `mode show` or `mode set passenger default`. Stop or Esc ends the task. Resume only after an explicit new request and observe again.

## Desktop scope

Use `list_windows` with an ordinary application in front. Only its active standard window is eligible. Use `get_window_state` before `desktop_action`. Invoke a named button or set a supported plain text field, then read again. A window screenshot is a separate request. Focus changes, expired observations, a changed mode and protected targets require a fresh observation or a refusal. Never repeat uncertain input.

**macOS** checks Accessibility for the active application and Screen Recording for capture. If denied, the owner can review the requesting process under System Settings → Privacy & Security → Accessibility or Screen & System Audio Recording. Restart the affected app after a change. Permissions may apply to the interpreter or launching app. Review that scope carefully. Do not grant access on the owner’s behalf.

**Linux** needs accessible AT-SPI controls. X11 capture requires a compatible 24-bit window. Wayland desktop control is refused, including XWayland in a detected Wayland session. Browser-only use still needs a visible owner window. Global Escape detection is unavailable on Wayland. Use Stop on the owner bar or the extension.

Copilot asks for each native action. If the target loses focus during review, the request fails and needs a new observation. Use the Chrome extension for browser windows. Password managers, browser windows and recognized system prompts are excluded. Custom-drawn controls and localized dialogs may be unrecognizable. Keep sensitive windows closed.

The Unix preview does not offer desktop key injection, clipboard writes, focus changes, batch fills or Windows controller integration. Chrome’s own page actions are separate. The preview does not detect other computer-use apps on Unix. Avoid concurrent controllers. Review [what the tests cover](verification.md#macos-and-linux).

## Upgrade or remove

Close clients and the paired Chrome profile first. From a fresh checkout run `sh scripts/setup-unix.sh upgrade`, then reload the extension and repeat the live checks. Upgrade preserves the paired profile and Stop state.

For removal, disconnect the MCP entry, remove the extension card and run the installed command with `remove`. It removes the receipt-owned install and matching registration. A registration replaced by another application is left alone. The shared Python environment remains available for other installations. After removing the last install, delete only the marked `~/.local/share/keebzy-runtime` directory if no longer needed. Review any remaining OS permissions separately.
