# Stage only the artifact Cargo actually produced. Never reuse an old distribution.
[CmdletBinding()]
param([string]$Output = 'dist')
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
Push-Location (Split-Path $PSScriptRoot -Parent)
$previous=$env:CARGO_ENCODED_RUSTFLAGS
$previousCompiler=$env:KEEBZY_RELEASE_CSC
try {
    # The Framework compiler writes fresh module IDs on every invocation.
    $vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio/Installer/vswhere.exe'
    if (!(Test-Path -LiteralPath $vswhere)) { throw 'Visual Studio Installer with vswhere is required for releases.' }
    $compiler = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.Roslyn.Compiler -find 'MSBuild\Current\Bin\Roslyn\csc.exe'
    if ($LASTEXITCODE -or !$compiler -or !(Test-Path -LiteralPath $compiler)) {
        throw 'Install the Visual Studio Roslyn compiler component before building a release.'
    }
    $env:KEEBZY_RELEASE_CSC = $compiler
    Write-Host "Roslyn $(& $compiler /version)"

    if ((Test-Path -LiteralPath $Output) -and (Get-ChildItem -Force -LiteralPath $Output)) { throw 'Choose a fresh output directory.' }
    # Preserve flags and paths containing spaces. Rust embeds panic locations from dependencies.
    $flags = if ($previous) { $previous.Split([char]31) } elseif ($env:RUSTFLAGS) { $env:RUSTFLAGS -split '\s+' }
    $cargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $HOME '.cargo' }
    $roots = @((Get-Location).ProviderPath, [IO.Path]::GetFullPath($cargoHome))
    $target = (cargo metadata --locked --offline --no-deps --format-version 1 | ConvertFrom-Json).target_directory
    $roots += $target
    $flags = @($flags | Where-Object { $_ }) + @('-C','target-feature=+crt-static','-C','link-arg=/Brepro',
        "--remap-path-prefix=$target=/target",
        "--remap-path-prefix=$($roots[0])=/source","--remap-path-prefix=$($roots[1])=/cargo")
    $env:CARGO_ENCODED_RUSTFLAGS = $flags -join [char]31
    $artifacts = cargo build --release --locked --offline --message-format=json-render-diagnostics |
        ForEach-Object { $_ | ConvertFrom-Json } |
        Where-Object { $_.reason -eq 'compiler-artifact' -and $_.target.name -eq 'keebzy' -and $_.executable }
    if ($LASTEXITCODE -or @($artifacts).Count -ne 1 -or $artifacts.features -contains 'test-harness') { throw 'Cannot verify release artifact.' }
    $payload = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($artifacts.executable))
    foreach ($path in $roots) {
        if ($payload.Contains($path,[StringComparison]::OrdinalIgnoreCase)) { throw 'Local build path in release executable' }
    }
    $manifest = Get-Content extension/manifest.json -Raw | ConvertFrom-Json
    $pkg = (cargo metadata --locked --offline --no-deps --format-version 1 | ConvertFrom-Json).packages | Where-Object name -eq 'keebzy'
    if ($pkg.version -ne $manifest.version) { throw 'Extension version drift' }
    if ((Get-FileHash extension/solid.png).Hash -ne (Get-FileHash docs/media/keebzy-orb.png).Hash) { throw 'Website icon drift' }
    if ((Get-FileHash extension/keebzy-wordmark.svg).Hash -ne (Get-FileHash docs/media/logo.svg).Hash) { throw 'Wordmark drift' }
    if ((Get-Content -Raw README.md) -notmatch [regex]::Escape($pkg.version) -or (Get-Content -Raw docs/reference.md) -notmatch [regex]::Escape($pkg.version)) {throw 'Manual version drift'}
    $docs = Join-Path $Output 'docs'
    New-Item -ItemType Directory -Force $docs | Out-Null
    Copy-Item -LiteralPath $artifacts.executable -Destination "$Output/keebzy.exe"
    Copy-Item -LiteralPath "$Output/keebzy.exe" -Destination "$Output/KeebzySetup.exe"
    Copy-Item AGENTS.md, LICENSE, scripts/stage-managed.ps1, scripts/test-release.ps1, scripts/keebzy-owner.ps1 -Destination $Output
    # Keep the guides and agent entry points usable offline without bundling either film.
    foreach ($folder in 'scripts','docs/media','docs/adr','assets/fonts') {
        New-Item -ItemType Directory -Path (Join-Path $Output $folder) | Out-Null
    }
    Copy-Item scripts/agent-setup.ps1,scripts/terminal.ps1 -Destination "$Output/scripts"
    Copy-Item docs/*.md -Destination $docs
    Copy-Item docs/adr/0001-architecture.md -Destination "$docs/adr"
    Copy-Item docs/media/keebzy-wordmark.png,docs/media/connections.png,docs/media/desk.png,docs/media/agent-colors.png -Destination "$docs/media"
    Copy-Item assets/fonts/OFL.txt -Destination "$Output/assets/fonts"
    $readme = Get-Content README.md -Raw
    $readme = $readme -replace '(?s)<a href="([^"]+/keebzy\.mp4)">.*?</a>', '[Keebzy film]($1)'
    Set-Content -LiteralPath (Join-Path $Output 'README.md') -Value $readme -NoNewline -Encoding utf8NoBOM
    Copy-Item assets/fonts/OFL.txt -Destination "$Output/Inter-OFL.txt"
    $dest = (Resolve-Path -LiteralPath $Output).ProviderPath
    & "$PSScriptRoot/build-controller.ps1" -Output (Join-Path $dest 'managed')
    Move-Item -LiteralPath "$dest/managed/KeebzyMode.exe" -Destination "$dest/KeebzyMode.exe"
    $files = [ordered]@{}
    Get-ChildItem $dest -File -Recurse | Sort-Object FullName | ForEach-Object {
        $files[[IO.Path]::GetRelativePath($dest,$_.FullName).Replace('\','/')] = (Get-FileHash -LiteralPath $_.FullName).Hash
    }
    $browser = [ordered]@{}
    Get-ChildItem extension -File | Sort-Object Name | ForEach-Object {
        $browser[$_.Name] = (Get-FileHash -LiteralPath $_.FullName).Hash
    }
    [ordered]@{ version=$pkg.version; agentSetup=1; files=$files; extension=$browser; cargoLock=(Get-FileHash Cargo.lock).Hash } |
        ConvertTo-Json -Depth 5 | Set-Content "$Output/manifest.json" -Encoding utf8NoBOM
    & "$PSScriptRoot/test-release.ps1" -Distribution $dest
    Write-Host "Staged release files in $dest"
} finally {
    $env:CARGO_ENCODED_RUSTFLAGS=$previous
    $env:KEEBZY_RELEASE_CSC=$previousCompiler
    Pop-Location
}
