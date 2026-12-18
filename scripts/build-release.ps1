# Build a portable Windows release executable (no VC runtime DLL requirement)
# and stage it with the license, README and docs for signing/publication.
param([string]$Output = "dist")
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    $previous = $env:RUSTFLAGS
    $env:RUSTFLAGS = if ($previous) { "$previous -C target-feature=+crt-static" } else { "-C target-feature=+crt-static" }
    cargo build --release --locked --offline
    $target = if ($env:CARGO_TARGET_DIR) { $env:CARGO_TARGET_DIR } else { Join-Path (Get-Location) 'target' }
    New-Item -ItemType Directory -Force $Output | Out-Null
    Copy-Item (Join-Path $target 'release\keebzy.exe') "$Output\keebzy.exe" -Force
    Copy-Item README.md, LICENSE "$Output" -Force
    $docs = Join-Path $Output 'docs'
    New-Item -ItemType Directory -Force $docs | Out-Null
    Copy-Item 'docs\*' $docs -Recurse -Force
    Write-Host "Staged release files in $Output. Sign and publish separately."
} finally {
    $env:RUSTFLAGS = $previous
    Pop-Location
}
