#requires -Version 7.3
# Run in a disposable Windows x64 test environment. Never use a real Chrome profile.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{40}$')][string]$Commit
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$dest = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
Push-Location (Split-Path $PSScriptRoot)
try {
    function Assert-Revision {
        if ((git rev-parse HEAD) -ne $Commit -or (git status --porcelain --untracked-files=all)) {
            throw 'The checkout must stay clean and on the exact requested commit.'
        }
    }
    Assert-Revision
    if (Test-Path -LiteralPath $dest) { throw 'Output must be a new directory.' }
    if (!$IsWindows -or (rustc -vV) -notcontains 'host: x86_64-pc-windows-msvc' -or $env:CARGO_BUILD_TARGET) {
        throw 'Use native Windows x64 MSVC without a target override.'
    }
    cargo fmt --check
    cargo clippy --locked --offline --all-targets -- -D warnings
    cargo test --locked --offline
    & "$PSScriptRoot/build-release.ps1" -Output "$dest/dist"
    $manifest = (Get-FileHash "$dest/dist/manifest.json").Hash
    $version = (Get-Content "$dest/dist/manifest.json" -Raw | ConvertFrom-Json).version
    $zip = Join-Path $dest "keebzy-$version-windows-x64.zip"
    & "$PSScriptRoot/write-zip.ps1" -Directory "$dest/dist" -Archive $zip
    Expand-Archive -LiteralPath $zip -DestinationPath "$dest/unpacked"
    & "$PSScriptRoot/test-release.ps1" -Distribution "$dest/unpacked" -ExpectedManifest $manifest
    $exe = "$dest/unpacked/keebzy.exe"
    $digest = (Get-FileHash $exe).Hash
    & ./tests/terminal.ps1 -Work "$dest/terminal"
    node tests/e2e/browser-windows.mjs $exe "$dest/browser"
    $receipt = Get-Content "$dest/browser/e2e-receipt.json" -Raw | ConvertFrom-Json
    if ($receipt.failed -or !$receipt.passed.Count -or $receipt.installLeft -ne $false -or $receipt.registrationLeft -ne $false) {
        throw 'Incomplete browser check or cleanup'
    }
    Assert-Revision
    [ordered]@{
        commit = $Commit
        version = $version
        rust = rustc --version
        node = node --version
        archiveSha256 = (Get-FileHash $zip).Hash
        manifestSha256 = $manifest
        setupSha256 = $digest
        setupSignature = (Get-AuthenticodeSignature "$dest/unpacked/KeebzySetup.exe").Status.ToString()
        checks = @($receipt.passed.name)
        fixtureRemoved = $true
        interactiveDesktop = 'Not tested'
    } | ConvertTo-Json -Depth 4 | Set-Content "$dest/verification.json" -Encoding utf8NoBOM
} finally { Pop-Location }
