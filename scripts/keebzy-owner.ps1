# PowerShell 7 client for the managed Windows controller.
[CmdletBinding(PositionalBinding=$false)]
param(
    [Parameter(Mandatory,Position=0)][ValidateSet('show','set','plan','apply')][string]$Action,
    [Parameter(Position=1)][string]$Command,
    [string]$Signature,
    [string]$Controller
)
$ErrorActionPreference='Stop'
if (!$Controller) {
    $config=Get-Content -LiteralPath "$env:LOCALAPPDATA/Keebzy/keebzy.json" -Raw | ConvertFrom-Json
    if ($config.profile -ne 'managed' -or !$config.controller) {throw 'A managed controller is required'}
    $Controller=$config.controller
}
if ($Action -eq 'show' -and !$Command) {$Command='default -'}
if (!$Command -or ($Action -eq 'apply') -ne [bool]$Signature) {throw 'Use show [scope], set <change>, plan <change>, or apply <payload> -Signature <base64>'}
$name=(Get-Content -LiteralPath (Join-Path $Controller 'desk/pipe') -Raw).Trim()
if ($name -cnotmatch '^T3Presence-[a-fA-F0-9]{32}$') {throw 'Unexpected controller pipe'}
$request=@{op='owner_'+$Action.ToLowerInvariant();command=$Command;signature=$Signature} | ConvertTo-Json -Compress
$utf8=[Text.UTF8Encoding]::new($false,$true)
if ($utf8.GetByteCount($request) -ge 4096) {throw 'Request too large'}
$pipe=[IO.Pipes.NamedPipeClientStream]::new('.',$name,[IO.Pipes.PipeDirection]::InOut,[IO.Pipes.PipeOptions]::Asynchronous,[Security.Principal.TokenImpersonationLevel]::Identification)
try {
    $pipe.Connect(3000)
    $writer=[IO.StreamWriter]::new($pipe,$utf8)
    $writer.NewLine=[char]10
    $writer.WriteLine($request)
    $writer.Flush()
    $reader=[IO.StreamReader]::new($pipe,$utf8)
    $pending=$reader.ReadLineAsync()
    if (!$pending.Wait(5000) -or !$pending.Result) {throw 'No response. Inspect state and audit before any further change.'}
    $response=$pending.Result | ConvertFrom-Json
    if ($response.result -cne @{show='ok';set='applied';plan='preview';apply='applied'}[$Action]) {
        throw "Controller returned $($response.result). Check state before proceeding."
    }
    $pending.Result
} finally {$pipe.Dispose()}
