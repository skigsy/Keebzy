# Protocol fixture only. Does not touch a Keebzy installation or send any input.
param([Parameter(Mandatory)][string]$Work)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $Work) { throw 'Choose a new test directory.' }
$dir = (New-Item -ItemType Directory -Path $Work).FullName
$terminal = Join-Path $PSScriptRoot '..\scripts\terminal.ps1'
Set-Content -LiteralPath "$dir\keebzy.json" -Value '{}'
@'
using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using ObjectMap = System.Collections.Generic.Dictionary<string,object>;
class Fixture {
    static int Main(string[] args) {
        if (args.Length != 1 || args[0] != "mcp") return 1;
        var json = new JavaScriptSerializer();
        Console.InputEncoding = Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        var id = Guid.NewGuid().ToString();
        bool ready = false;
        int count = 0;
        string line;
        while ((line = Console.ReadLine()) != null) {
            var req = json.Deserialize<ObjectMap>(line);
            var method = (string)req["method"];
            if (method == "notifications/initialized") { ready = true; continue; }
            if (method == "tools/call" || method == "notifications/keebzy/session_closed") {
                var meta = (ObjectMap)((ObjectMap)req["params"])["_meta"];
                if (((string)meta["keebzy.dev/session"]).Length != 32) return 5;
            }
            if (method == "notifications/keebzy/session_closed") {
                System.IO.File.WriteAllText(AppDomain.CurrentDomain.BaseDirectory + id, count.ToString());
                return 0;
            }
            object result;
            if (method == "initialize") result = new { serverInfo = new { name = "keebzy", version = id }, instructions = "Fixture only" };
            else if (!ready) return 2;
            else if (method == "tools/list") result = new { tools = new[]{ new { name = "echo" } } };
            else if (method == "tools/call") {
                var p = (ObjectMap)req["params"];
                if ((string)p["name"] == "hold") {
                    var next = json.Deserialize<ObjectMap>(Console.ReadLine());
                    if ((string)next["method"] != "notifications/cancelled" ||
                        (string)((ObjectMap)next["params"])["requestId"] != (string)req["id"]) return 6;
                    System.IO.File.WriteAllText(AppDomain.CurrentDomain.BaseDirectory + id, "cancelled");
                    return 0;
                }
                bool error = (string)p["name"] != "echo";
                var value = new { session = id, count = ++count, received = p["arguments"] };
                result = new { isError = error, content = new[]{ new { type="text", text = error ? "stopped" : json.Serialize(value) } } };
            } else return 3;
            Console.WriteLine(json.Serialize(new { jsonrpc = "2.0", id = req["id"], result = result }));
        }
        return 4;
    }
}
'@ | Set-Content -LiteralPath "$dir\fixture.cs" -Encoding ASCII
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /r:System.Web.Extensions.dll "/out:$dir\keebzy.exe" "$dir\fixture.cs"
if ($LASTEXITCODE) { throw 'Could not compile terminal fixture.' }

$start = & $terminal start -Root $dir -Client 'Fixture' | ConvertFrom-Json
$s = $start.session
try {
    if (!$s -or $start.instructions -ne 'Fixture only') { throw 'Missing session instructions' }
    $list = & $terminal tools -Session $s | ConvertFrom-Json
    if ($list.tools[0].name -ne 'echo') { throw 'Missing tool' }
    $text = [string][char]0x2605 + ' line' + [Environment]::NewLine + ('x' * 90000)
    $payload = @{text=$text;fields=@(1,2);empty=@{}} | ConvertTo-Json
    $reply = $payload | & $terminal call -Session $s -Tool echo | ConvertFrom-Json
    $first = $reply.content[0].text | ConvertFrom-Json
    if ($first.session -ne $start.server.version -or $first.received.text -cne $text -or
        $first.received.fields.Count -ne 2 -or $first.count -ne 1) { throw 'Corrupt first call' }
    try {
        & $terminal call -Session $s -Tool denied | Out-Null
        throw 'Tool error ignored'
    } catch { if ($_.Exception.Message -ne 'stopped') { throw } }
    try {
        & $terminal call -Session $s -Tool echo -Arguments '[]' | Out-Null
        throw 'Malformed input accepted'
    } catch { if ($_.Exception.Message -notlike '*JSON object*') { throw } }
    $reply = & $terminal call -Session $s -Tool echo -Arguments '{"ok":true}' | ConvertFrom-Json
    $last = $reply.content[0].text | ConvertFrom-Json
    if ($last.session -ne $first.session -or !$last.received.ok -or $last.count -ne 3) { throw 'Session lost or request repeated' }
} finally {
    $closed = & $terminal stop -Session $s | ConvertFrom-Json
}
if (!$closed.closed -or (Get-Content -LiteralPath "$dir\$($start.server.version)") -ne '3') { throw 'Incomplete close' }
try {
    & $terminal tools -Session $s | Out-Null
    throw 'Closed session accepted'
} catch { if ($_.Exception.Message -notlike '*unavailable*') { throw } }
# Drop the requesting connection while an action is pending. No further call
# should inherit this conversation or accidentally receive the delayed reply.
$start = & $terminal start -Root $dir -Client 'Fixture' | ConvertFrom-Json
$pipe = [IO.Pipes.NamedPipeClientStream]::new('.', "Keebzy.Terminal.$($start.session)", 'InOut')
try {
    $pipe.Connect(3000)
    $writer = [IO.StreamWriter]::new($pipe)
    $request = @{jsonrpc='2.0';id='hold';method='tools/call';params=@{name='hold';_meta=@{'keebzy.dev/session'=$start.session}}}
    $writer.WriteLine(($request | ConvertTo-Json -Depth 5 -Compress))
    $writer.Flush()
} finally { $pipe.Dispose() }
$file = Join-Path $dir $start.server.version
for ($i=0; $i -lt 100 -and !(Test-Path -LiteralPath $file); $i++) { Start-Sleep -Milliseconds 50 }
if ((Get-Content -LiteralPath $file) -ne 'cancelled') { throw 'Lost caller was not cancelled.' }
'Session continuity, JSON, error propagation, request count, cancellation and cleanup verified.'
