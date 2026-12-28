# Build the optional managed controller from the portable source only.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Output,[string]$BrowserChecks,[string]$RenderChecks)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$base=Split-Path $PSScriptRoot -Parent
$native=Join-Path $base 'integrations/controller'
$js=Join-Path $base 'integrations/cua'
if(Test-Path -LiteralPath $Output){throw 'Controller destination exists'}
$dest=(New-Item -ItemType Directory -Path $Output).FullName
$csc=Join-Path $env:SystemRoot 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$shared=@('PresenceOverlay','ControlState','OwnerCommands','OwnerVerification','ControlDesk','DeskStyle','DesktopFrame','Sources','DeskProjection','Delivery','Crew','Roster') |
    ForEach-Object {Join-Path $native "$_.cs"}
$shared+=(Join-Path $base "src/Protection.cs")
$shared+=(Join-Path $base "src/Fonts.cs")
foreach($unit in 'ModePolicy','Drift','Reviews'){
    $file=Join-Path $base "src/$unit.cs"
    $shared+=$file
}
$res=@("/resource:$native/defaults.json,sources.json","/resource:$base/extension/solid.png,orb.png",
    "/resource:$base/extension/idle.png,orb-idle.png","/resource:$base/extension/paused.png,orb-paused.png",
    "/resource:$base/assets/fonts/Inter-Regular.ttf,Inter-Regular.ttf","/resource:$base/assets/fonts/Inter-SemiBold.ttf,Inter-SemiBold.ttf",
    "/resource:$base/extension/review.png,orb-review.png","/resource:$base/extension/keebzy-wordmark.png,wordmark.png")
$flags=@('/nologo','/codepage:65001','/optimize+','/target:winexe','/platform:x64','/define:PRODUCTION',
    '/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll','/reference:System.Management.dll')
$kits=Get-ItemPropertyValue -Path 'HKLM:/SOFTWARE/Microsoft/Windows Kits/Installed Roots' -Name KitsRoot10
$meta=Get-ChildItem "$kits/UnionMetadata" -Directory | Where-Object Name -Match '^10\.0\.\d+\.0$' |
    Sort-Object {[version]$_.Name} -Descending | Select-Object -First 1
if (!$meta) {throw 'Windows 10 or newer SDK metadata required'}
if ($env:KEEBZY_RELEASE_CSC) {
    $csc = $env:KEEBZY_RELEASE_CSC
    $flags += '/deterministic+'
}
$flags+=@('/r:System.Runtime.dll','/r:System.Runtime.WindowsRuntime.dll',"/r:$($meta.FullName)/Windows.winmd")
& $csc @flags @res "/out:$dest/T3PresenceOverlay.exe" @shared
if($LASTEXITCODE){throw 'Controller build failed'}
& $csc @flags @res /main:CuaPointer "/out:$dest/T3CuaDesktop.exe" @shared (Join-Path $native 'CuaPointer.cs')
if($LASTEXITCODE){throw 'Renderer build failed'}
& $csc @flags /target:exe "/out:$dest/KeebzyMode.exe" (Join-Path $native ModeClient.cs) (Join-Path $native OwnerVerification.cs) (Join-Path $base src/ModePolicy.cs)
if($LASTEXITCODE){throw 'Mode client build failed'}
$checks=Join-Path ([IO.Path]::GetTempPath()) ('keebzy-checks-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $checks | Out-Null
try{
    & $csc @flags @res /main:ControllerChecks /target:exe "/out:$checks/checks.exe" @shared (Join-Path $base 'tests/e2e/ControllerChecks.cs')
    if($LASTEXITCODE){throw 'Controller tests failed to compile'}
    if($BrowserChecks){Copy-Item -LiteralPath "$checks/checks.exe" -Destination $BrowserChecks -ErrorAction Stop}
    & "$checks/checks.exe"
    if($LASTEXITCODE){throw 'Controller safety checks failed'}
    if($RenderChecks){
        $render=(New-Item -ItemType Directory -Path $RenderChecks).FullName
        New-Item -ItemType Directory "$checks/ui" | Out-Null
        & $csc @flags @res /main:ManagedRenders /target:exe "/out:$checks/ui/renders.exe" @shared (Join-Path $base 'tests/e2e/ManagedRenders.cs')
        if($LASTEXITCODE){throw 'Controller rendering checks failed to compile'}
        & "$checks/ui/renders.exe" $render
        if($LASTEXITCODE){throw 'Controller rendering checks failed'}
    }
    node --test "$base/tests/e2e/task-lifecycle.mjs" "$base/tests/e2e/verified.test.mjs"
    if($LASTEXITCODE){throw 'Task lifecycle or verified action tests failed'}
    node "$base/tests/e2e/adapter.mjs" $checks $js "$native/defaults.json"
    if($LASTEXITCODE){throw 'Adapter tests failed'}
} finally {
    if((Resolve-Path -LiteralPath $checks).ProviderPath -ne $checks){throw 'Invalid checks directory'}
    Remove-Item -LiteralPath $checks -Force -Recurse
}
foreach($name in 'driver','desk','handoff','profile','verified','route','cua-pointer'){
    node --check "$js/$name.mjs"
    if($LASTEXITCODE){throw 'Adapter syntax error'}
    Copy-Item -LiteralPath "$js/$name.mjs" -Destination $dest
}
