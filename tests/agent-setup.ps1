#Requires -Version 5.1
# Run with the official keebzy.exe in a new work directory. Uses no Chrome profile.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Package, [Parameter(Mandatory)][string]$Work)
$ErrorActionPreference = 'Stop'
$Package = (Resolve-Path -LiteralPath $Package).ProviderPath
$script = Join-Path $PSScriptRoot '../scripts/agent-setup.ps1'
if (Test-Path -LiteralPath $Work) { throw 'Use a fresh test directory.' }
$fixture = (New-Item -ItemType Directory -Path $Work).FullName
$install = Join-Path $fixture 'Keebzy test'
$envBefore = $env:USERPROFILE, $env:APPDATA, $env:LOCALAPPDATA
function Invoke-SetupTest {
    $response = & $script -Root $install -Package $Package @args
    return ($response | ConvertFrom-Json)
}
function Assert-SetupFailure([scriptblock]$Action, [string]$Pattern) {
    try { & $Action } catch {
        if ($_.Exception.Message -match $Pattern) { return }
        throw
    }
    throw "Expected refusal matching $Pattern."
}
try {
    $env:USERPROFILE = $fixture
    $env:APPDATA = Join-Path $fixture 'Roaming'
    $env:LOCALAPPDATA = Join-Path $fixture 'Local'
    $clients = @{
        'claude-code' = '.claude.json'
        'claude-desktop' = 'Roaming/Claude/claude_desktop_config.json'
        cursor = 'Roaming/Cursor/User/mcp.json'
        windsurf = '.codeium/windsurf/mcp_config.json'
        cline = 'Roaming/Code/User/globalStorage/saoudrizwan.claude-dev/settings/cline_mcp_settings.json'
        vscode = 'Roaming/Code/User/mcp.json'
        codex = '.codex/config.toml'
    }
    if ((Invoke-SetupTest).status -ne 'choose_scope') { throw 'Missing scope was assumed.' }
    Assert-SetupFailure { Invoke-SetupTest -Apply } 'Mode'
    Assert-SetupFailure { & $script -Root $install -Package $PSCommandPath -Mode desktop -Apply } 'SHA-256'
    foreach ($scope in 'browser','desktop','both') {
        $preview = Invoke-SetupTest -Mode $scope
        if ($preview.status -ne 'plan' -or $preview.mode -ne $scope -or (Test-Path -LiteralPath $install)) {
            throw "Unexpected change during $scope plan."
        }
    }
    $result = Invoke-SetupTest -Mode desktop -Apply
    if ($result.status -ne 'check_session' -or !$result.installedNow -or $result.mode -ne 'desktop') {
        throw 'Desktop setup did not request a real session check.'
    }
    $config = Join-Path $install 'keebzy.json'
    $baseline = (Get-FileHash -LiteralPath $config).Hash
    $repeat = & $script -Root $install -Mode desktop -Apply | ConvertFrom-Json
    if ($repeat.installedNow -or $repeat.status -ne 'check_session') { throw 'Expected reuse.' }
    Assert-SetupFailure { Invoke-SetupTest -Mode both -Apply } 'scope'
    foreach ($id in $clients.Keys) {
        $path = Join-Path $fixture $clients[$id]
        $null = [IO.Directory]::CreateDirectory((Split-Path -Parent $path))
        $original = if ($id -eq 'codex') { 'existing = true' } else { '{"existing":true}' }
        [IO.File]::WriteAllText($path, $original)
        $before = Invoke-SetupTest -Mode desktop -Client $id
        if ([IO.File]::ReadAllText($path) -ne $original) { throw "$id changed without Apply." }
        $first = Invoke-SetupTest -Mode desktop -Apply -Client $id
        if ($first.registration -ne 'added' -or [IO.File]::ReadAllText("$path.keebzy.bak") -ne $original) {
            throw "Missing $id backup."
        }
        $saved = [IO.File]::ReadAllText($path)
        if ($id -eq 'codex') {
            if (!$saved.Contains('[mcp_servers.keebzy]') -or !$saved.Contains($original)) { throw $id }
        } else {
            $parsed = $saved | ConvertFrom-Json
            $key = if ($id -eq 'vscode') { 'servers' } else { 'mcpServers' }
            if (!$parsed.existing -or $parsed.$key.keebzy.command -ne $result.command -or
                $parsed.$key.keebzy.args[0] -ne 'mcp') { throw $id }
        }
        $second = Invoke-SetupTest -Mode desktop -Apply -Client $id
        if ($second.registration -ne 'preserved' -or [IO.File]::ReadAllText($path) -ne $saved -or
            [IO.File]::ReadAllText("$path.keebzy.bak") -ne $original) { throw "Repeated edit for $id." }
    }
    $hold = Join-Path $install 'state/control.json'
    [IO.File]::WriteAllText($hold, '{"state":"stopped","changed_ms":1}')
    if ((Invoke-SetupTest -Apply -Mode desktop).status -ne 'stopped' -or
        ([IO.File]::ReadAllText($hold) | ConvertFrom-Json).state -ne 'stopped' -or
        (Get-FileHash -LiteralPath $config).Hash -ne $baseline) { throw 'Existing state changed.' }
    "Verified SHA-256 refusal, three plans, desktop setup and reuse, seven client adapters, Stop and scope preservation."
} finally {
    $env:USERPROFILE, $env:APPDATA, $env:LOCALAPPDATA = $envBefore
    if (Test-Path -LiteralPath "$install/receipt.json") {
        $null = & $Package remove --root $install --json
        if ($LASTEXITCODE -or (Test-Path -LiteralPath $install)) { throw 'Fixture cleanup failed.' }
    }
}
