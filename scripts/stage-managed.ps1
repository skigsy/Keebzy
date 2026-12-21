# Materialize a separate, inactive controller slot from a verified distribution.
# Local policy and process enrollment are inputs, never distributed defaults.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Distribution,
      [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedManifest,
      [Parameter(Mandatory)][string]$Destination,
      [Parameter(Mandatory)][string]$Sources,
      [string]$Driver)
$ErrorActionPreference='Stop'
$base=(Resolve-Path -LiteralPath $Distribution).ProviderPath
$null=& "$PSScriptRoot/test-release.ps1" -Distribution $base -ExpectedManifest $ExpectedManifest
$sourceFile=(Resolve-Path -LiteralPath $Sources).ProviderPath
$sourceDigest=(Get-FileHash -LiteralPath $sourceFile).Hash
$m=Get-Content -LiteralPath "$base/manifest.json" -Raw|ConvertFrom-Json -AsHashtable
if($Driver){
    $Driver=(Resolve-Path -LiteralPath $Driver).ProviderPath
    if((Get-FileHash -LiteralPath $Driver).Hash -ne '343d6e7667e2851e3c914c43bbdc9589220c9369e686665595c49f868e185042'){
        throw 'Driver version or platform mismatch'
    }
}
if(Test-Path -LiteralPath $Destination){throw 'Use an empty new slot. Never overwrite the current controller.'}
$slot=(New-Item -ItemType Directory -Path $Destination).FullName
$pins=[ordered]@{}
foreach($key in $m.files.Keys|Where-Object {$_ -like 'managed/*'}){
    $name=Split-Path $key -Leaf
    Copy-Item -LiteralPath "$base/$key" -Destination "$slot/$name"
    $pins[$name]=$m.files[$key]
}
Copy-Item -LiteralPath $sourceFile -Destination "$slot/sources.json"
$pins['sources.json']=$sourceDigest
foreach($key in $pins.Keys){
    if((Get-FileHash -LiteralPath "$slot/$key").Hash -ne $pins[$key]){throw "Controller copy mismatch $key"}
}
$check=Start-Process -FilePath "$slot/T3PresenceOverlay.exe" -ArgumentList 'validate-sources' -WindowStyle Hidden -Wait -PassThru
if($check.ExitCode -ne 0){throw 'Invalid local source catalog. Slot remains inactive.'}
$state=(New-Item -ItemType Directory -Path "$slot/desk").FullName
$policy=[ordered]@{controller=$slot;state=$state;pins=$pins;release=$ExpectedManifest}
if($Driver){$policy.driver=$Driver;$policy.version='0.73.7'}
$policy|ConvertTo-Json -Depth 5|Set-Content -LiteralPath "$slot/profile.json" -Encoding utf8NoBOM
# Deliberately omit a pipe. An inactive slot cannot replace a running controller,
# discard a user's Stop file, or enroll a fresh connection on its own.
[pscustomobject]@{Slot=$slot;Files=$pins.Count-1;Manifest=$ExpectedManifest;SourceDigest=$sourceDigest;Active=$false}
