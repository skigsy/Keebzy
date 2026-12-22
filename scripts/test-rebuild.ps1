#requires -Version 7.3
# Rebuild the same commit in a new source root and target directory.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Trial)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$trialRoot = (Resolve-Path -LiteralPath $Trial).ProviderPath
$receipt = Get-Content -LiteralPath "$trialRoot/verification.json" -Raw | ConvertFrom-Json
$previous = $env:CARGO_TARGET_DIR
Push-Location (Split-Path $PSScriptRoot)
try {
    if ((git rev-parse HEAD) -ne $receipt.commit -or (git status --porcelain --untracked-files=all)) {
        throw 'Rebuild requires the clean revision from the verification receipt.'
    }
    $dest = (New-Item -ItemType Directory -Path "$trialRoot/rebuild").FullName
    git -c core.autocrlf=false archive --format=zip --output="$dest/source.zip" HEAD
    Expand-Archive -LiteralPath "$dest/source.zip" -DestinationPath "$dest/source"
    $env:CARGO_TARGET_DIR = "$dest/build"
    & "$dest/source/scripts/build-release.ps1" -Output "$dest/dist"
    & "$dest/source/scripts/test-release.ps1" -Distribution "$dest/dist" -ExpectedManifest $receipt.manifestSha256
    & "$dest/source/scripts/write-zip.ps1" -Directory "$dest/dist" -Archive "$dest/rebuilt.zip"
    $hash = (Get-FileHash -LiteralPath "$dest/rebuilt.zip").Hash
    if ($hash -ne $receipt.archiveSha256) { throw 'Archive bytes differ from the first build.' }
    $receipt | Add-Member -NotePropertyName rebuildSha256 -NotePropertyValue $hash -PassThru |
        ConvertTo-Json -Depth 4 | Set-Content "$trialRoot/verification.json" -Encoding utf8NoBOM
    Write-Host "Independent output matches SHA-256 $hash"
} finally {
    $env:CARGO_TARGET_DIR = $previous
    Pop-Location
}
