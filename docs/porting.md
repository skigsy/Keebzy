[Keebzy](../README.md) · [Setup](setup.md) · [How it works](architecture.md) · [Reference](reference.md)

# Add a browser, operating system or client

Keebzy has a Windows x64 release and [macOS and Linux source previews](unix.md). See [verification](verification.md) for the difference between a native build, an isolated graphical test and an owner-approved session.

## Adapter boundaries

Run `keebzy plan browser --json`, `desktop` or `both` to inspect the target. Installation eligibility is separate from runtime consent and a live connection.

- [Setup](../src/setup.rs) owns the receipt, payload verification, rollback and removal. Windows registers the Chrome native host under HKCU. [Unix](../src/unix.rs) uses per-user Chrome directories, private paths and a link to the installed manifest.
- [State](../src/state.rs) guards live installs with sharing modes on Windows and shared or exclusive file locks on Unix.
- [Desktop](../src/desktop.rs) verifies the embedded helper and checks Stop, mode and cancellation during requests. Windows uses [UI Automation](../src/Desktop.cs). The [Unix companion](../src/companion.py) uses Accessibility on macOS and AT-SPI on X11. Its owner window also covers Chrome-only installs.
- [Chrome](../extension/manifest.json) keeps a stable extension ID. [The native host](../src/host.rs) authenticates local clients through the paired profile. A new browser must preserve origin pinning and independent registration cleanup.
- [Client adapters](../src/clients.rs) register an MCP command. Keep changes reversible, and verify the selected tools through a real client.

## Edge, Brave or another Chromium browser on Windows

1. Load the unchanged `extension` folder with the browser's **Load unpacked**. The extension ID matches Chrome's because of the manifest key.
2. In `mod registry`, add the browser's native messaging key alongside Chrome's. For Edge it is `HKCU\Software\Microsoft\Edge\NativeMessagingHosts`. Let the owner choose the browser at install, for example with `--browser edge`, and record the choice in the receipt.
3. Report the browser in `plan` and `verify`.
4. Run `tests/e2e/browser-windows.mjs` against that browser's executable.

## Rules every port keeps

These come from [AGENTS.md](../AGENTS.md#developing-an-adapter):

- The owner can always see which agent is working.
- Stop survives reconnects and restarts.
- Work resumes only after an explicit resume and a fresh look at the screen.
- Respect the owner’s selected mode. Copilot reviews consequential work, Autopilot acts within existing access, and Passenger never sends input.
- Nothing is sent twice after an uncertain result.
- Each adapter detects, plans, applies, verifies and removes its own changes.
