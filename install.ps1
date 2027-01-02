#Requires -Version 5.1
# Download and verify the Windows x64 Keebzy binary, then place it in a local bin folder.
# Does not modify any AI app configs or browser settings; run `keebzy install` afterwards.
[CmdletBinding()]
param(
    [string]$Version = 'v0.6.0',
    [string]$Sha256 = 'b021fe039fac95dbc6936385d69afac2097fbb5f0effa288d751378845b6aac4',
    [string]$Dir = $(if ($env:KEEBZY_INSTALL_DIR) { $env:KEEBZY_INSTALL_DIR } else { Join-Path $env:LOCALAPPDATA 'Programs\Keebzy' }),
    [string]$Binary = $env:KEEBZY_BINARY
)
$ErrorActionPreference = 'Stop'
$arch = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
if ($env:OS -ne 'Windows_NT' -or $arch -ne 'AMD64') { throw 'Keebzy packaged Windows binary requires Windows x64.' }

$tmp = Join-Path ([IO.Path]::GetTempPath()) ('keebzy-dl-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmp -Force | Out-Null
try {
    $src = $Binary
    if (!$src) {
        $url = "https://github.com/skigsy/Keebzy/releases/download/$Version/keebzy.exe"
        $src = Join-Path $tmp 'keebzy.exe'
        $ProgressPreference = 'SilentlyContinue'
        Invoke-WebRequest -Uri $url -OutFile $src -UseBasicParsing -TimeoutSec 90
    }
    $src = (Resolve-Path -LiteralPath $src).ProviderPath
    if ($Sha256) {
        $actual = (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash
        if ($actual -ne $Sha256.ToUpperInvariant()) { throw "SHA-256 mismatch: expected $Sha256, got $actual" }
    }
    New-Item -ItemType Directory -Path $Dir -Force | Out-Null
    $dest = Join-Path $Dir 'keebzy.exe'
    Copy-Item -LiteralPath $src -Destination $dest -Force
    $ver = (& $dest --version 2>&1 | Select-Object -First 1)
    if ($LASTEXITCODE -ne 0) {
        $help = (& $dest --help 2>&1)
        if ("$help" -notmatch 'keebzy') { throw "Installed binary did not start: $ver" }
        $ver = "keebzy $Version"
    }
    if (!$env:KEEBZY_INSTALL_DIR) {
        $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
        $parts = @($userPath -split ';' | Where-Object { $_ })
        if ($parts -notcontains $Dir) {
            [Environment]::SetEnvironmentVariable('Path', (($parts + $Dir) -join ';'), 'User')
            $env:Path = "$Dir;$env:Path"
        }
    }
    Write-Output "Installed $dest ($ver)"
} finally {
    if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Recurse -Force }
}
