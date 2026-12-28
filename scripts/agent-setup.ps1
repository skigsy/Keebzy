#Requires -Version 5.1
# An agent runs this from a trusted checkout after confirming the requested scope.
[CmdletBinding()]
param(
    [ValidateSet('browser','desktop','both')][string]$Mode,
    [switch]$Apply,
    [ValidateSet('claude-code','claude-desktop','cursor','windsurf','cline','vscode','codex')]
    [string]$Client,
    [string]$Root = (Join-Path $env:LOCALAPPDATA 'Keebzy'),
    [string]$Package
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$release = 'https://github.com/skigsy/Keebzy/releases/download/v0.5.17/keebzy.exe'
$digest = 'b3ae97c9de9d1e609156a752aa2403ba8be6311b940e49d186879c02f70c8e34'

function Invoke-Keebzy([string]$Program, [string[]]$Arguments) {
    $json = & $Program @Arguments --json
    if ($LASTEXITCODE) {
        $failed = $json | ConvertFrom-Json
        $names = @($failed.checks | Where-Object { !$_.ok } | ForEach-Object { $_.name })
        throw "Keebzy $($Arguments[0]) failed. Check the reported errors. $($names -join ', ')"
    }
    return ($json | ConvertFrom-Json)
}

function Get-KeebzySetup {
    $arch = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
    if ($env:OS -ne 'Windows_NT' -or $arch -ne 'AMD64') { throw 'Keebzy requires Windows x64.' }
    $folder = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Root)
    $exe = Join-Path $folder 'keebzy.exe'
    $config = Join-Path $folder 'keebzy.json'
    $existing = (Test-Path -LiteralPath $folder) -and (Get-ChildItem -LiteralPath $folder -Force | Select-Object -First 1)
    $result = [ordered]@{
        root = $folder
        command = $exe
        mode = $Mode.ToLowerInvariant()
        client = $Client.ToLowerInvariant()
        registration = 'unchanged'
        installedNow = $false
    }
    if ($existing) {
        if (!(Test-Path -LiteralPath $config -PathType Leaf) -or !(Test-Path -LiteralPath $exe -PathType Leaf)) {
            throw "The folder is occupied or incomplete. Check $folder before continuing."
        }
        $found = (Get-Content -LiteralPath $config -Encoding UTF8 -Raw | ConvertFrom-Json).mode
        if ($found -notin 'browser','desktop','both' -or ($Mode -and $Mode -ne $found)) {
            throw "Installed scope '$found' differs from the request. Keep the current installation and check access."
        }
        $result.mode = $found
        if ((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $digest) {
            $result.status = 'verify_existing'
            $result.next = 'Different local build. Verify its origin and use its own checks. No upgrade or registration attempted.'
            return $result
        }
    } elseif (!$Mode) {
        if ($Apply) { throw 'A new installation requires an approved -Mode browser, desktop or both.' }
        $result.status = 'choose_scope'
        $result.next = 'Confirm browser, desktop or both. Preview that scope with -Mode.'
        return $result
    } else {
        $source = $Package
        if (!$source) {
            $source = Join-Path $downloadFolder 'keebzy.exe'
            $null = New-Item -ItemType Directory -Path $downloadFolder
            $ProgressPreference = 'SilentlyContinue'
            Invoke-WebRequest -Uri $release -OutFile $source -UseBasicParsing -TimeoutSec 90
        }
        $source = (Resolve-Path -LiteralPath $source).ProviderPath
        if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne $digest) {
            throw 'Keebzy SHA-256 mismatch. The package was not launched.'
        }
        $result.plan = Invoke-Keebzy $source @('plan', $result.mode)
        if (!$result.plan.installable) {
            throw "Missing adapters: $($result.plan.missing -join ', '). Nothing installed."
        }
        if (!$Apply) {
            $result.status = 'plan'
            $result.next = 'Use -Apply only with permission for this scope. The Windows preview is unsigned.'
            return $result
        }
        $user = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
        if ($user.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -or
            ($Mode -ne 'browser' -and ![Environment]::UserInteractive)) {
            throw 'Use a non-elevated interactive Windows session.'
        }
        $install = Invoke-Keebzy $source @('install', $result.mode, '--root', $folder)
        if (!$install.installed -or (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -ne $digest) {
            throw 'Check the installed files before proceeding.'
        }
        $result.installedNow = $true
    }

    $verified = Invoke-Keebzy $exe @('verify', '--root', $folder)
    if (!$verified.ok) { throw 'Keebzy verification failed. Run doctor before proceeding.' }
    $result.control = $verified.status.control
    $result.mcp = $verified.mcp
    if ($result.control -eq 'stopped') {
        $result.status = 'stopped'
        $result.next = 'Leave Stop in place. Wait for an explicit request to resume.'
        return $result
    }
    if ($Apply -and $Client) {
        $entry = (Invoke-Keebzy $exe @('clients')).clients | Where-Object { $_.name -eq $Client }
        if (!$entry.path) { throw 'Could not locate the selected client configuration.' }
        if ($entry.configured) {
            $result.registration = 'preserved'
        } else {
            $connection = Invoke-Keebzy $exe @('connect', $result.client, '--root', $folder)
            if (!$connection.verified) { throw 'Client registration was not verified.' }
            $result.registration = 'added'
            $result.backup = $connection.backup
        }
    }
    if ($result.mode -ne 'desktop') {
        $result.extension = Join-Path $folder 'extension'
        if (!$verified.status.paired -or !$verified.status.browser_connected) {
            $result.status = 'connect_browser'
            $result.next = 'Open the paired profile, or load the extension in the chosen Chrome profile. Confirm site access and verify again.'
            return $result
        }
    }
    $result.status = 'check_session'
    $result.next = 'Call the requested tools here before reporting success. The client may need a reconnect. Preserve existing access and holds.'
    return $result
}

# Rust emits UTF-8 even when the Windows console uses a legacy code page.
$encoding = [Console]::OutputEncoding
$downloadFolder = Join-Path ([IO.Path]::GetTempPath()) ('keebzy-' + [Guid]::NewGuid().ToString('N'))
try {
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
    Get-KeebzySetup | ConvertTo-Json -Depth 7
} finally {
    [Console]::OutputEncoding = $encoding
    if (Test-Path -LiteralPath $downloadFolder) {
        $file = Join-Path $downloadFolder 'keebzy.exe'
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
        [IO.Directory]::Delete($downloadFolder)
    }
}
