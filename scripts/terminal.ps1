using namespace System.IO.Pipes
using namespace System.Security.Principal

# Keep one local MCP connection per conversation. No endpoint file, log or network listener.
param(
    [ValidateSet('start','tools','call','stop','serve')][string]$Action,
    [ValidatePattern('^[a-f0-9]{32}$')][string]$Session,
    [string]$Tool,
    [string]$Arguments,
    [string]$Root = "$env:LOCALAPPDATA\Keebzy",
    [string]$Client = 'Terminal'
)
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
$timeout = 15 * 60 * 1000
if ($PSVersionTable.PSVersion -ge [version]'7.5') {
    $PSDefaultParameterValues = @{'ConvertFrom-Json:DateKind' = 'String'}
}
if (!$Action -or $args.Count) { throw 'Use start, tools, call or stop with named options.' }
if ($Action -eq 'start') {
    if ($Session) { throw 'Start creates a new session.' }
    $Session = [guid]::NewGuid().ToString('N')
} elseif (!$Session) { throw 'Supply the session returned by start.' }
$name = "Keebzy.Terminal.$Session"

function New-SessionPipe {
    $acl = [PipeSecurity]::new()
    $acl.SetAccessRuleProtection($true, $false)
    $network = [SecurityIdentifier]::new([WellKnownSidType]::NetworkSid, $null)
    $acl.AddAccessRule([PipeAccessRule]::new($network, 'FullControl', 'Deny'))
    $acl.AddAccessRule([PipeAccessRule]::new([WindowsIdentity]::GetCurrent().User, 'FullControl', 'Allow'))
    if ($PSVersionTable.PSEdition -eq 'Desktop') {
        return [NamedPipeServerStream]::new($name, 'InOut', 1, 'Byte', 'Asynchronous', 8192, 8192, $acl)
    }
    return [NamedPipeServerStreamAcl]::Create($name, 'InOut', 1, 'Byte', 'Asynchronous', 8192, 8192, $acl)
}

function Close-LocalServer {
    $stdin.Dispose()
    if (!$server.WaitForExit(5000)) {
        $server.Kill()
        throw 'Keebzy did not close normally. Check the last action before continuing.'
    }
    if ($server.ExitCode -ne 0) { throw 'Keebzy stopped unexpectedly. Check the last action.' }
}

# Private relay. A disconnected caller cancels the pending request and retires
# the whole conversation so a late result cannot become the next call's reply.
if ($Action -eq 'serve') {
    $pipe = New-SessionPipe
    $server = [Diagnostics.Process]::new()
    $server.StartInfo = [Diagnostics.ProcessStartInfo]::new((Join-Path $Root 'keebzy.exe'), 'mcp')
    $server.StartInfo.UseShellExecute = $false
    $server.StartInfo.CreateNoWindow = $true
    $server.StartInfo.RedirectStandardInput = $true
    $server.StartInfo.RedirectStandardOutput = $true
    $server.StartInfo.StandardOutputEncoding = $utf8
    $stdin = $null
    try {
        if (!$pipe.WaitForConnectionAsync().Wait(20000)) { return }
        [void]$server.Start()
        $stdin = [IO.StreamWriter]::new($server.StandardInput.BaseStream, $utf8)
        $stdin.AutoFlush = $true
        $first = $true
        do {
            $reader = [IO.StreamReader]::new($pipe, $utf8, $false, 8192, $true)
            $writer = [IO.StreamWriter]::new($pipe, $utf8, 8192, $true)
            $incoming = $reader.ReadLineAsync()
            if (!$incoming.Wait(10000) -or !$incoming.Result) { return }
            $request = $incoming.Result | ConvertFrom-Json
            $ending = $request.method -eq 'notifications/keebzy/session_closed'
            $lost = $reader.ReadLineAsync()
            $stdin.WriteLine($incoming.Result)
            if ($ending) {
                Close-LocalServer
                $writer.WriteLine('{"result":{"closed":true}}')
            } else {
                $reply = $server.StandardOutput.ReadLineAsync()
                $tasks = [Threading.Tasks.Task[]]@($reply, $lost)
                if ([Threading.Tasks.Task]::WaitAny($tasks, $timeout) -ne 0) {
                    $stdin.WriteLine((@{jsonrpc='2.0';method='notifications/cancelled';params=@{requestId=$request.id}} | ConvertTo-Json -Compress))
                    return
                }
                if (!$reply.Result) { return }
                if ($first) {
                    $stdin.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized"}')
                    $first = $false
                }
                $writer.WriteLine($reply.Result)
            }
            $writer.Flush()
            # Allow the caller to drain even a large screenshot before Disconnect.
            if (!$lost.Wait(10000) -or $ending) { return }
            $writer.Dispose()
            $reader.Dispose()
            $pipe.Disconnect()
        } while ($pipe.WaitForConnectionAsync().Wait($timeout))
    } finally {
        $pipe.Dispose()
        if ($stdin -and !$server.HasExited) { Close-LocalServer }
        $server.Dispose()
    }
    return
}

$request = @{jsonrpc='2.0'; id=[guid]::NewGuid().ToString('N')}
switch ($Action) {
    'start' {
        $Root = (Get-Item -LiteralPath (Join-Path $Root 'keebzy.exe')).DirectoryName
        if (!(Test-Path -LiteralPath (Join-Path $Root 'keebzy.json'))) { throw 'Set up Keebzy first.' }
        $request.method = 'initialize'
        $request.params = @{protocolVersion='2025-06-18'; capabilities=@{}; clientInfo=@{name=$Client;version='1'}}
        $shell = if ($PSVersionTable.PSEdition -eq 'Desktop') { 'powershell.exe' } else { 'pwsh.exe' }
        $options = @('-NoProfile', '-NonInteractive', '-File', ('"{0}"' -f $PSCommandPath),
            'serve', '-Session', $Session, '-Root', ('"{0}"' -f $Root))
        Start-Process -FilePath (Join-Path $PSHOME $shell) -WindowStyle Hidden -ArgumentList $options
    }
    'tools' { $request.method = 'tools/list' }
    'call' {
        if (!$Tool) { throw 'Specify -Tool and optionally -Arguments as a JSON object.' }
        $piped = $input -join [Environment]::NewLine
        if ($piped -and $PSBoundParameters.ContainsKey('Arguments')) { throw 'Supply arguments only once.' }
        if ($piped) { $Arguments = $piped }
        if (!$piped -and !$PSBoundParameters.ContainsKey('Arguments')) { $Arguments = '{}' }
        if ($Arguments -notmatch '^\s*\{') { throw 'Tool arguments must be a JSON object.' }
        $request.method = 'tools/call'
        $request.params = @{name=$Tool; arguments=($Arguments | ConvertFrom-Json); _meta=@{'keebzy.dev/session'=$Session}}
    }
    'stop' {
        $request.Remove('id')
        $request.method = 'notifications/keebzy/session_closed'
        $request.params = @{_meta=@{'keebzy.dev/session'=$Session}}
    }
}

$pipe = [NamedPipeClientStream]::new('.', $name, 'InOut', 'Asynchronous', 'Identification')
try {
    $wait = if ($Action -eq 'start') { 15000 } else { 1500 }
    try { $pipe.Connect($wait) }
    catch { throw 'Session unavailable or busy. No request sent. Check for a pending call or an expired session.' }
    $writer = [IO.StreamWriter]::new($pipe, $utf8)
    $reader = [IO.StreamReader]::new($pipe, $utf8)
    $writer.WriteLine(($request | ConvertTo-Json -Compress -Depth 64))
    $writer.Flush()
    $response = $reader.ReadLineAsync()
    if (!$response.Wait($timeout + 10000) -or !$response.Result) {
        throw 'Keebzy disconnected. Inspect the last action before continuing. Never replay uncertain input.'
    }
} finally {
    $pipe.Dispose()
}
$message = $response.Result | ConvertFrom-Json
if ($message.PSObject.Properties['error']) { throw $message.error.message }
if (($Action -ne 'stop' -and $message.id -ne $request.id) -or !$message.result) { throw 'Unexpected reply. Check the last action.' }
if ($Action -eq 'start') {
    @{session=$Session; server=$message.result.serverInfo; instructions=$message.result.instructions} | ConvertTo-Json -Compress
} else {
    $message.result | ConvertTo-Json -Compress -Depth 64
    if ($Action -eq 'call' -and $message.result.isError) { throw $message.result.content[0].text }
}
