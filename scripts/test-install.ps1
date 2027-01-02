[CmdletBinding()]
param([Parameter(Mandatory)][string]$Distribution,[Parameter(Mandatory)][string]$ExpectedManifest,
      [Parameter(Mandatory)][string]$Work)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$base=(Resolve-Path -LiteralPath $Distribution).ProviderPath
$test=Join-Path $PSScriptRoot test-release.ps1
$null=& $test -Distribution $base -ExpectedManifest $ExpectedManifest
if(Test-Path -LiteralPath $Work){throw 'Use a new fixture folder'}
$dir=New-Item -ItemType Directory -Path $Work
$local=Join-Path $dir.FullName 'keebzy.exe'
Copy-Item -LiteralPath "$base/keebzy.exe" -Destination $local
$manifest=Get-Content -Raw "$base/manifest.json"|ConvertFrom-Json
if((Get-FileHash $local).Hash -ne $manifest.files.'keebzy.exe'){throw 'Staged executable mismatch'}
$root=Join-Path $dir.FullName 'install'
$name='keebzy_fixture_'+[Guid]::NewGuid().ToString('N')
$reg="HKCU:\Software\Google\Chrome\NativeMessagingHosts\$name"
if(Test-Path -LiteralPath $reg){throw 'Host collision'}
try{
    $info=& $local install both --root $root --host-name $name --json |ConvertFrom-Json
    if(!$info.installed -or $info.host -ne $name){throw 'Fixture install failed'}
    $null=& $local config set blocked-sites example.invalid --root $root --json
    $null=& $local config set protected-apps fixture.exe --root $root --json
    $null=& $local upgrade --root $root --json
    $check=& $test -Distribution $base -ExpectedManifest $ExpectedManifest -Mode both -Root $root
    $settings=Get-Content -Raw "$root/keebzy.json"|ConvertFrom-Json
    if('fixture' -notin $settings.protected_apps -or 'example.invalid' -notin $settings.blocked_sites){throw 'Lost fixture settings'}
    [pscustomobject]@{version=$check.Version;manifest=$check.Manifest;executable=(Get-FileHash "$root/keebzy.exe").Hash;
        desktop=(Get-FileHash "$root/KeebzyDesktop.exe").Hash;artwork=(Get-FileHash "$root/extension/solid.png").Hash;
        extensionFiles=$check.Extension;settings='preserved'}|ConvertTo-Json -Compress
} finally {
    if(Test-Path -LiteralPath "$root/receipt.json"){$null=& $local remove --root $root --json}
    if((Test-Path $root) -or (Test-Path $reg)){throw 'Fixture residue'}
    Remove-Item -LiteralPath $local
    Write-Output 'Fixture installation, application copy and registration removed'
}
