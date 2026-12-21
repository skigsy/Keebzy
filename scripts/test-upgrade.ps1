# Run against two independently built executables, never an owner's installation.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Previous,[Parameter(Mandatory)][string]$Candidate,
      [Parameter(Mandatory)][string]$Work)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
$Previous=(Resolve-Path -LiteralPath $Previous).Path
$Candidate=(Resolve-Path -LiteralPath $Candidate).Path
if(Test-Path -LiteralPath $Work){throw 'Use a new fixture folder'}
$dir=New-Item -ItemType Directory -Path $Work
$root=Join-Path $dir.FullName 'install'
$hostName='keebzy_test_'+[Guid]::NewGuid().ToString('N')
$registry="HKCU:\Software\Google\Chrome\NativeMessagingHosts\$hostName"
if(Test-Path -LiteralPath $registry){throw 'Unexpected host collision'}
function Invoke-CheckedInstall([string]$Exe,[string[]]$Arguments){
    $json=& $Exe @Arguments --root $root --json
    if($LASTEXITCODE){throw "Failed $($Arguments[0])"}
    $json | ConvertFrom-Json
}
function Get-InstallFingerprint {
    $files=@('keebzy.exe','KeebzyDesktop.exe','keebzy.json','receipt.json','host.json','state/control.json','state/pairing.json')
    $files+=Get-ChildItem "$root/extension" -File | ForEach-Object { "extension/$($_.Name)" }
    ($files|Sort-Object|ForEach-Object { "$_=$((Get-FileHash -LiteralPath (Join-Path $root $_)).Hash)" }) -join ','
}
function Assert-Preserved {
    if((Get-Content -Raw "$root/state/control.json") -cne $stop -or (Get-Content -Raw "$root/state/pairing.json") -cne $pair){throw 'Owner state changed'}
    if((Get-Item -LiteralPath $registry).GetValue('') -ne "$root\host.json"){throw 'Registration changed'}
}
$stop='{"state":"stopped","changed_ms":4242,"by":"popup"}'
$pair='{"profile":"'+'a'*64+'","paired_ms":123}'
try{
    $null=Invoke-CheckedInstall $Previous @('install','both','--host-name',$hostName)
    [IO.File]::WriteAllText("$root/state/control.json",$stop)
    [IO.File]::WriteAllText("$root/state/pairing.json",$pair)
    $before=Get-InstallFingerprint
    # Allow staging, then fail late on replacement. Earlier files must roll back.
    $lock=[IO.File]::Open("$root/receipt.json",'Open','Read','ReadWrite')
    try {
        $failure=& $Candidate upgrade --root $root --json 2>&1
        if(!$LASTEXITCODE -or "$failure" -notmatch 'Upgrade failed' -or "$failure" -match 'incomplete'){throw "Unexpected failure stage $failure"}
    } finally {$lock.Dispose()}
    if((Get-InstallFingerprint) -cne $before){throw 'Incomplete rollback'}
    Assert-Preserved
    $upgrade=Invoke-CheckedInstall $Candidate @('upgrade')
    if(!$upgrade.upgraded -or (Get-FileHash "$root/keebzy.exe").Hash -ne (Get-FileHash $Candidate).Hash){throw 'Wrong executable'}
    Assert-Preserved
    $check=Invoke-CheckedInstall "$root/keebzy.exe" @('verify')
    if(!$check.ok){throw 'Installed candidate failed checks'}
    Write-Output "Verified late failure rollback, upgrade to $($upgrade.version), installed executable, Stop and pairing preservation"
} finally {
    if(Test-Path "$root/receipt.json"){
        $removed=Invoke-CheckedInstall $Candidate @('remove')
        if(!$removed.removed){throw 'Removal failed'}
    }
    if((Test-Path $root) -or (Test-Path $registry)){throw 'Fixture residue'}
}
