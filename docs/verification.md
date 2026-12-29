[Keebzy](../README.md) · [Setup](setup.md) · [How it works](architecture.md) · [Reference](reference.md)

# Windows verification

The Windows workflow checks the exact checkout for each run. It uploads a JSON receipt with the commit, tool versions, SHA-256 digests, Windows setup signature status and browser test names. No installer, profile, host ID, screenshots or desktop logs are uploaded. The job compares the complete unsigned ZIP from two builds with different source and target directories on the same runner. Compare a downloaded release with the digests for that release.

## Repeat on Windows x64

Use a fresh checkout and a disposable test account with Visual Studio Build Tools including the Roslyn compiler component, the MSVC Rust toolchain, Windows SDK, .NET Framework compiler, Node 24 and PowerShell 7.3 or newer. The browser test temporarily registers a uniquely named native messaging host for that account. It uses throwaway Chromium profiles and synthetic pages. Site permission checks precede the pre-granted fixture.

```powershell
cargo fetch --locked
$tools = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
npm install --prefix $tools --ignore-scripts playwright@1.62.1
$env:PLAYWRIGHT_MODULE = "$tools/node_modules/playwright"
node "$env:PLAYWRIGHT_MODULE/cli.js" install --no-shell chromium
./scripts/check-candidate.ps1 -Output "$tools/trial" -Commit (git rev-parse HEAD)
./scripts/test-rebuild.ps1 -Trial "$tools/trial"
Get-Content "$tools/trial/verification.json"
```

The check builds from the lockfile offline, tests the controller, verifies an unpacked ZIP against the original manifest and exercises its browser executable. Two clients contend for a tab. The test checks the original URL again after the second client uses a separate tab. It also covers stale controls, Stop, observation after resume and removal.

## Agent connections

In PowerShell 7 from the checkout, use a new temporary directory for each test. The setup test requires the [pinned 0.5.20 Windows runtime](https://github.com/skigsy/Keebzy/releases/download/v0.5.20/keebzy.exe) as `$package`. The script verifies its digest before installation.

```powershell
$work = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
.\tests\agent-setup.ps1 -Work "$work\setup" -Package $package
.\tests\terminal.ps1 -Work "$work\terminal"
```

The setup test uses temporary client settings. It checks reuse, backups, scope and Stop. The terminal test uses an isolated protocol fixture. The browser suite also starts a terminal session and uses one tab across separate shell processes. Run the combined suite to check the return from a Windows read.

## Reproducing the unsigned package

Release builds use Roslyn deterministic mode for the embedded desktop helper and managed executables. The Rust linker uses `/Brepro`. Git enforces LF for text inputs, and ZIP entries have a fixed order and timestamp. Use a new checkout after changing line-ending rules. Old working copies can retain converted files even when Git reports a clean tree.

The first pass validates the extracted files and exercises the browser. The second pass exports the same Git revision, recompiles into an empty target and checks both the manifest and ZIP against the first receipt. Match the Rust, MSVC, Roslyn, SDK, PowerShell and .NET versions when comparing separate machines. Signing changes the bytes. Retain the unsigned build receipt separately.

## Before distributing a release

Keep the interactive desktop trial separate. Record the Windows build, exact commit, installer digest, test date, mode, expected outcome and actual result. Use a clean, non-elevated account and follow [the manual](reference.md) for installation, Chrome pairing and site permissions. Check a denied site, concurrent clients, a stopped action through a mode change, fresh observation after resume and clean removal. Run the desktop test harness only on an isolated interactive desktop. Record any skipped checks.

For signed builds, sign before finalizing the manifest. Recheck all executable signatures and inventory, then repeat verification on the exact final download. Publish digests tied to those bytes. A passing build receipt alone says nothing about the identity of an older installer.
