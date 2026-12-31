# Check the reviewed payload, then optionally compare a local installation.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Distribution,[string]$Root,[string]$ExpectedManifest,
      [ValidateSet('browser','desktop','both')][string]$Mode,[switch]$RequireConnected)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$base=(Resolve-Path -LiteralPath $Distribution).ProviderPath
$file=Join-Path $base 'manifest.json'
$digest=(Get-FileHash -LiteralPath $file).Hash
if($ExpectedManifest -and $digest -ne $ExpectedManifest){throw 'Distribution manifest differs from the approved digest'}
$m=Get-Content -Raw -LiteralPath $file|ConvertFrom-Json -AsHashtable
function Assert-ReleaseFile([string]$Folder,[string]$Name,[string]$Expected) {
    if($Name -notmatch '^[a-zA-Z0-9_.-]+(/[a-zA-Z0-9_.-]+)*$' -or $Name.Split('/') -contains '..'){throw 'Invalid relative file'}
    $path=Join-Path $Folder $Name
    if((Get-FileHash -LiteralPath $path).Hash -ne $Expected){throw "Shared file mismatch $Name"}
}
$required=@('KeebzyMode.exe','keebzy-owner.ps1','stage-managed.ps1','test-release.ps1','keebzy.exe','KeebzySetup.exe','LICENSE','README.md','docs/reference.md','docs/porting.md','docs/trials.md','Inter-OFL.txt',
    'managed/T3PresenceOverlay.exe','managed/T3CuaDesktop.exe','managed/cua-pointer.mjs','managed/desk.mjs','managed/driver.mjs',
    'managed/handoff.mjs','managed/profile.mjs','managed/route.mjs','managed/verified.mjs')
if ($m.ContainsKey('agentSetup')) {
    if ($m.agentSetup -notin 1,2) { throw 'Unknown agent setup layout' }
    if ($m.agentSetup -eq 2) { $required += 'docs/unix.md' }
    $required += @('AGENTS.md','scripts/agent-setup.ps1','scripts/terminal.ps1','assets/fonts/OFL.txt',
        'docs/setup.md','docs/architecture.md','docs/verification.md','docs/owner-signing.md','docs/adr/0001-architecture.md',
        'docs/media/keebzy-wordmark.png','docs/media/connections.png','docs/media/desk.png','docs/media/agent-colors.png')
}
$extension=@('approve.html','approve.js','idle.png','inter-OFL.txt','inter.woff2','keebzy-wordmark.png','keebzy-wordmark.svg','manifest.json','owner.css','paused.png','popup.html','popup.js','review.png','solid.png','worker.js')
if((Compare-Object -CaseSensitive $required @($m.files.Keys)) -or (Compare-Object -CaseSensitive $extension @($m.extension.Keys))){
    throw 'Incomplete or unexpected release inventory'
}
foreach($hash in @($m.cargoLock)+@($m.files.Values)+@($m.extension.Values)){
    if($hash -notmatch '^[A-F0-9]{64}$'){throw 'Invalid release digest'}
}
foreach($name in $m.files.Keys){Assert-ReleaseFile $base $name $m.files[$name]}
if(!$m.files['keebzy.exe'] -or $m.files['keebzy.exe'] -ne $m.files['KeebzySetup.exe'] -or !$m.extension['worker.js'] -or !$m.extension['solid.png']){throw 'Missing shared payload'}
$seen=@(Get-ChildItem -File -Force -LiteralPath $base -Recurse |ForEach-Object {[IO.Path]::GetRelativePath($base,$_.FullName).Replace('\','/')})
if(Compare-Object (@($m.files.Keys)+'manifest.json') $seen){throw 'Unexpected distribution contents'}
if($Root){
    if(!$ExpectedManifest -or !$Mode){throw 'Installed checks require the approved manifest digest and host mode'}
    Assert-ReleaseFile $Root 'keebzy.exe' $m.files['keebzy.exe']
    $settings=Get-Content -Raw -LiteralPath (Join-Path $Root 'keebzy.json')|ConvertFrom-Json
    if($settings.mode -ne $Mode){throw 'Host mode drift'}
    if($Mode -ne 'desktop'){
        $ext=Join-Path $Root 'extension'
        foreach($name in $m.extension.Keys){Assert-ReleaseFile $ext $name $m.extension[$name]}
        $chrome=Get-Content -Raw -LiteralPath (Join-Path $ext 'manifest.json')|ConvertFrom-Json
        if((Compare-Object @('nativeMessaging','tabGroups','scripting','storage','alarms','debugger') @($chrome.permissions)) -or
           ($chrome.optional_host_permissions -join ',') -ne '<all_urls>' -or $chrome.host_permissions -or $chrome.optional_permissions){throw 'Extension permission drift'}
        $actual=@(Get-ChildItem -LiteralPath $ext -File -Force |ForEach-Object Name)
        if(Compare-Object (@($m.extension.Keys)+'config.json') $actual){throw 'Unexpected extension contents'}
    }
    $verified=& (Join-Path $Root 'keebzy.exe') verify --root $Root --json |ConvertFrom-Json
    if($LASTEXITCODE -or !$verified.ok){throw 'Installed helper, settings, MCP or registration check failed'}
    if($RequireConnected -and $Mode -ne 'desktop' -and (!$verified.status.browser_connected -or $verified.status.extension_version -ne $m.version)){throw 'No matching running extension'}
} elseif($RequireConnected -or $Mode){throw 'Root required for installed checks'}
[pscustomobject]@{Version=$m.version;Manifest=$digest;Files=$m.files.Count;Extension=$m.extension.Count;Installed=[bool]$Root}
