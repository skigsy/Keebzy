# Supply the built KeebzyDesktop.exe (the same helper embedded by build.rs).
param([Parameter(Mandatory)][string]$Helper,[Parameter(Mandatory)][string]$Output,[string]$Cli,[switch]$Layers)
$ErrorActionPreference='Stop'
$target=(Get-Item -LiteralPath $Helper).FullName
$dest=(New-Item -ItemType Directory -Path $Output).FullName
$compiler=Join-Path $env:SystemRoot 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
& $compiler /nologo /target:exe /platform:x64 /reference:System.Web.Extensions.dll "/out:$dest\renders.exe" "$PSScriptRoot\StandardRenders.cs"
if($LASTEXITCODE){throw 'Could not build the render checks'}
$argsForFixture=@()
if($Cli){$argsForFixture+=((Get-Item -LiteralPath $Cli).FullName)}
if($Layers){$argsForFixture+='--layers'}
& "$dest\renders.exe" $target $dest @argsForFixture
if($LASTEXITCODE){throw 'Standard desktop checks failed'}
