# Guided setup and adaptation

Read [README.md](README.md), [the manual](docs/reference.md) and [the architecture decision](docs/adr/0001-architecture.md). Chrome, Windows desktop and combined installs are available when their prerequisites pass. To add another browser, operating system or AI app, follow [docs/porting.md](docs/porting.md).

## Helping an owner set up

1. Work from a checkout of this repository. Identify the OS, architecture, browser and agent client. Check for Windows x64, Rust with the MSVC toolchain, Visual Studio Build Tools with Desktop development with C++ and a Windows SDK (needed to link SQLite), Chrome 116+ for browser routes and the .NET Framework 4.x compiler for desktop routes. Do not install prerequisites silently: if something is missing, report exactly what is missing and what the owner needs to install, then stop. For desktop or both, also make sure the owner is in an interactive, non-elevated desktop session.
2. Build a release executable: prefer `.\scripts\build-release.ps1` (it stages a statically linked `dist\keebzy.exe`) or run `cargo build --release --locked` (then use `target\release\keebzy.exe`). Ask which scope the owner wants if they haven't said; ask for the browser profile only for a browser route. Never take a default as consent.
3. Run the built executable with `plan <mode> --json`. Explain what it would change. If `installable` is false, report `missing` and stop. Never fall back to wider permissions or register a tool that cannot run.
4. Run the built executable with `install <mode>` only for the agreed scope. For browser routes, walk the owner through `chrome://extensions`, Developer mode, **Load unpacked** with the printed `extension` folder, and pinning (or help them directly if you have computer-use access to the browser). Chrome does not permit silent unpacked installation; wait until the popup says **Connected to this profile**. Desktop routes show the native owner bar and require approval for writes.
5. Add the printed MCP entry to the owner's client only with their permission, using the client's own supported method — prefer `keebzy clients` and `keebzy connect <client>` (add `--allow` for `claude-code` only if the owner wants its tools pre-allowed), which backs up and verifies the file. Tell the owner their client may need a reconnect or restart before Keebzy tools appear. If the agent installing Keebzy is itself the client, do not claim it works inside the current session until it can call the tools.
6. Run `keebzy verify` (or `keebzy doctor` if anything fails) and show the result. A successful install check can still say **Browser connected: no** until the paired Chrome profile is open; walk the owner through that instead of reporting success.
7. Explain Stop, Esc, Enable new work, approvals/lease, removal and upgrade in plain words.

## Developing an adapter

- Keep client registration, browser integration and native input separate. Each adapter must detect, plan, apply, verify and remove its own changes, record them in the receipt, and be removable on its own.
- A client adapter verifies by launching the registered command and requiring the exact tool list for the selected routes.
- A browser adapter binds to one paired profile, pins the extension origin and publishes the rendezvous file only for that profile.
- A desktop adapter must bind input to an observed window, report denied access by name and ship a native owner surface with a working Stop before any real input.
- An unsupported target names the missing capability in `plan`.
- Every route keeps the core rules: visible attribution, a Stop that survives reconnects, explicit resume followed by fresh observation, owner approval for sensitive actions, and no repeated write after an uncertain result.

## Checks before handing off

Run `cargo fmt --check`, `cargo clippy --offline --locked` and `cargo test --offline --locked`. For browser changes, also run `tests/e2e/browser-windows.mjs` into an empty folder and confirm its receipt shows no registration or install left behind. For desktop or route changes, also run the browser suite with `both` and run `tests/e2e/desktop-windows.mjs` on an interactive Windows desktop using a `--features test-harness` build for its isolated action client. Never approve live input during unattended tests. Keep machine paths, profiles, logs, captures and credentials out of Git.
