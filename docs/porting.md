# Make Keebzy work somewhere new

Keebzy 0.3.0 runs on 64-bit Windows with Google Chrome. Every place it touches the operating system, the browser or an AI app sits behind a small adapter. Adding Edge, a Mac, Linux or another AI app means filling in one of those adapters. The rest of Keebzy stays the same.

You don't need to read this yourself. Give your agent a sentence like this and let it work from here:

```text
Read AGENTS.md and docs/porting.md, then make Keebzy work with Microsoft Edge on this PC.
Show me the plan before you change anything, keep every safety rule, and run the tests when you're done.
```

Swap in "my Mac", "Linux", "Brave" or the name of your AI app.

> [!IMPORTANT]
> None of the ports below have been built or tested yet. They describe what changes, not something that already works. Test a new port in a separate browser profile before using it for real work.

## Start with `plan`

Run `keebzy plan browser --json`, or use `desktop` or `both` instead of `browser`. It names each missing adapter, such as `browser-registration:macos` or `desktop-driver`. While anything is missing, `install` refuses and changes nothing. A port is finished when `plan` reports the target as installable and the checks in [AGENTS.md](../AGENTS.md#checks-before-handing-off) pass.

## Where each platform piece lives

| Piece | Where | Today | What a port changes |
| --- | --- | --- | --- |
| Browser registration | `src/setup.rs`, `mod registry` | Writes the native messaging host to `HKCU\Software\Google\Chrome\NativeMessagingHosts`. Other systems return "not implemented for this OS". | Register the same host manifest wherever the target browser looks for it. Record what you wrote so `remove` can undo it. |
| Owner-only state | `src/setup.rs`, `mod acl` | Restricts the install folder with Windows permissions. Other systems refuse to install. | Give the install folder and `state` owner-only permissions, for example `0700` folders and `0600` files. |
| Capability check | `src/plan.rs` | Reports `chrome` and `windows-uia` adapters and flags anything else as missing. | Name the new adapter and stop listing it as missing once it works. |
| Install lock | `src/state.rs`, `installation_guard` | Uses Windows file-sharing modes so removal can't cut off a live session. | Keep the same guarantee with the target's file locking. |
| Self-update and cleanup | `src/setup.rs`, `schedule_replace` and `cleanup_after_exit` | Windows waits for the running copy to exit. Other systems already rename in place. | Usually nothing. |
| Other computer-use apps | `src/peer.rs` | Looks for a Windows event and the local Muse log. Other systems report that no outside controller is detected. | Optional. Add a signal if the target has one. |
| Desktop control | `src/desktop.rs` and `src/Desktop.cs` | Compiles a UI Automation helper with the .NET Framework compiler. It talks JSON over standard input and output and draws the owner bar with Stop and approvals. | Write a helper that speaks the same JSON. Use the Accessibility API on macOS or AT-SPI on Linux. |
| Browser extension | `extension/` | A Chromium Manifest V3 extension. It uses `nativeMessaging`, `tabGroups`, `scripting`, `storage` and `alarms`. The `key` in `manifest.json` gives it the same ID in any Chromium browser. | Nothing for Chromium browsers. Firefox needs its own manifest and API changes. |
| Agents overlay | `src/activity.rs`, `src/Overlay.cs`, `src/desktop.rs` | Each `keebzy mcp` process publishes name, color, route, action and title to `state/activity/`. The desktop helper shows one overlay and Stop/Resume on Windows. Browser-only installs use the tab groups and toolbar popup. | Optional for another OS: render the same activity files in a native top bar, or rely on the browser popup. Never publish URLs or typed values. |
| AI app setup | `src/clients.rs` | `connect` knows the config files of seven apps. | Add the new app's config path and format. Any MCP app can already use the manual entry in the [manual](reference.md). |

These pieces need no port: the MCP server, the loopback connection between Keebzy and the extension (it uses a random port with an HMAC handshake), the SQLite audit log and the tool definitions.

## Edge, Brave or another Chromium browser on Windows

1. Load the unchanged `extension` folder with the browser's **Load unpacked**. The extension ID matches Chrome's because of the manifest key.
2. In `mod registry`, add the browser's native messaging key alongside Chrome's. For Edge it is `HKCU\Software\Microsoft\Edge\NativeMessagingHosts`. Let the owner choose the browser at install, for example with `--browser edge`, and record the choice in the receipt.
3. Report the browser in `plan` and `verify`.
4. Run `tests/e2e/browser-windows.mjs` against that browser's executable.

## A Mac or Linux PC, browser only

1. In `mod registry`, write the host manifest JSON to the browser's folder:
   - Chrome on macOS: `~/Library/Application Support/Google/Chrome/NativeMessagingHosts/`
   - Chrome on Linux: `~/.config/google-chrome/NativeMessagingHosts/`
2. In `mod acl`, apply owner-only permissions instead of refusing.
3. Check `installation_guard` on the new system, and stop reporting `browser-registration:<os>` in `plan`.
4. Build with `cargo build --release --locked`. Bundled SQLite needs a C compiler.
5. Port the browser end-to-end test, which currently assumes Windows paths.

## Desktop control on a Mac or Linux PC

This is the larger job. The new helper has to observe windows and controls, act only on a fresh observation, and show an owner bar with a working Stop before it sends any input. It must also ask for approval the same way the Windows helper does. Keep the JSON requests that `src/desktop.rs` sends, so the Rust side stays the same.

## Rules every port keeps

These come from [AGENTS.md](../AGENTS.md#developing-an-adapter):

- The owner can always see which agent is working.
- Stop survives reconnects and restarts.
- Work resumes only after an explicit resume and a fresh look at the screen.
- Respect the owner’s selected mode. Copilot reviews consequential work, Autopilot acts within existing access, and Passenger never sends input.
- Nothing is sent twice after an uncertain result.
- Each adapter detects, plans, applies, verifies and removes its own changes.
