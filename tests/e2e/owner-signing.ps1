# Disposable in-memory certificate. Optional pipe fixture uses no installed desk or machine policy.
using namespace System.Security.Cryptography
using namespace System.Security.Cryptography.X509Certificates
param([string]$ControllerChecks)
$ErrorActionPreference='Stop'
$helper=Join-Path $PSScriptRoot '../../scripts/sign-owner.ps1'
$key=[RSA]::Create(2048)
$request=[CertificateRequest]::new('CN=Disposable test',$key,[HashAlgorithmName]::SHA256,[RSASignaturePadding]::Pkcs1)
$cert=$request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-1),[DateTimeOffset]::UtcNow.AddMinutes(10))
$options=[CspParameters]::new(24)
$options.Flags=[CspProviderFlags]::CreateEphemeralKey
$verifier=[RSACryptoServiceProvider]::new($options)
try {
    $blob=& $helper -Certificate $cert -ExportPublicKey
    $verifier.ImportCspBlob([Convert]::FromBase64String($blob))
    if (!$verifier.PublicOnly) {throw 'Expected public key only'}
    $change='session t3:11111111-1111-4111-8111-111111111111 autopilot'
    $payload="keebzy-owner-v1|$([guid]::NewGuid().ToString('N'))|$([guid]::NewGuid().ToString('N'))|0||$([DateTime]::UtcNow.Ticks)|$change"
    $signature=& $helper -Certificate $cert -Payload $payload -ExpectedChange $change
    if (!$verifier.VerifyData([Text.Encoding]::UTF8.GetBytes($payload),'SHA256',[Convert]::FromBase64String($signature))) {throw 'Signature rejected'}
    foreach ($invalid in @($payload.Replace('autopilot','copilot'),$payload.Replace('t3:','other:'),$payload.Replace($payload.Split('|')[5],[DateTime]::UtcNow.AddMinutes(-6).Ticks.ToString()),($payload+'|extra'))) {
        $rejected=$false
        try {$null=& $helper -Certificate $cert -Payload $invalid -ExpectedChange $change} catch {$rejected=$true}
        if (!$rejected) {throw 'Expected refusal'}
    }
    $resume='resume client:demo Desktop'
    $preview=$payload.Replace($change,$resume)
    $signature=& $helper -Certificate $cert -Payload $preview -ExpectedChange $resume
    if (!$verifier.VerifyData([Text.Encoding]::UTF8.GetBytes($preview),'SHA256',[Convert]::FromBase64String($signature))) {throw 'Resume signature rejected'}
    foreach ($other in 'resume client:demo Chrome','resume client:other Desktop') {
        $rejected=$false
        try {$null=& $helper -Certificate $cert -Payload $preview -ExpectedChange $other} catch {$rejected=$true}
        if (!$rejected) {throw 'Expected resume scope refusal'}
    }
    if ($ControllerChecks) {
        $owner=Join-Path $PSScriptRoot '../../scripts/keebzy-owner.ps1'
        $start=[Diagnostics.ProcessStartInfo]::new((Resolve-Path -LiteralPath $ControllerChecks).Path,'owner-pipe')
        $start.UseShellExecute=$false
        $start.CreateNoWindow=$true
        $start.RedirectStandardInput=$true
        $start.RedirectStandardOutput=$true
        $process=[Diagnostics.Process]::Start($start)
        $fixture=$null
        try {
            $process.StandardInput.WriteLine($blob)
            $process.StandardInput.Close()
            $line=$process.StandardOutput.ReadLineAsync()
            if (!$line.Wait(5000) -or !$line.Result) {throw 'Owner fixture failed to start'}
            $candidate=(Resolve-Path -LiteralPath $line.Result).Path
            if ((Split-Path $candidate) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -or
                (Split-Path $candidate -Leaf) -cnotmatch '^keebzy-owner-[a-f0-9]{32}$') {throw 'Unexpected fixture path'}
            $fixture=$candidate
            $null=& $owner set 'setting minimal true' -Controller $fixture
            $before=& $owner show holds -Controller $fixture | ConvertFrom-Json
            if (!$before.signerConfigured -or $before.signerPolicy -cne 'ResumePublicKey' -or $before.rows.Count -ne 2) {throw 'Unexpected paused routes'}
            $plan=& $owner plan $resume -Controller $fixture | ConvertFrom-Json
            if (!$plan.signerConfigured -or $plan.signerPolicy -cne 'ResumePublicKey') {throw 'Resume key missing'}
            $signature=& $helper -Certificate $cert -Payload $plan.payload -ExpectedChange $resume
            $null=& $owner apply $plan.payload -Signature $signature -Controller $fixture
            $after=& $owner show holds -Controller $fixture | ConvertFrom-Json
            if ($after.rows.Count -ne 1 -or $after.rows[0].client -ne 'other') {throw 'Wrong hold released'}
            try {
                $null=& $owner apply $plan.payload -Signature $signature -Controller $fixture
                throw 'Replay accepted'
            } catch {if ($_.Exception.Message -notmatch 'returned stale') {throw}}
            $general=& $owner show -Controller $fixture | ConvertFrom-Json
            if ($general.signerConfigured -or !$general.settings.minimal) {throw 'Unrelated settings locked or lost'}
            if (!$process.WaitForExit(5000) -or $process.ExitCode) {throw 'Controller readback failed'}
            $fingerprint=[Convert]::ToHexString([SHA256]::HashData([Convert]::FromBase64String($blob)))
            $applied=@(Get-Content "$fixture/desk/owner-audit.jsonl" | ForEach-Object {$_ | ConvertFrom-Json} |
                Where-Object {$_.signer -eq $fingerprint -and $_.result -eq 'applied' -and $_.command -ceq $plan.payload})
            if ($applied.Count -ne 1) {throw 'Expected exactly one signed release in audit'}
            'Owner client and pipe verified. Direct setting, two holds, signed release, readback, replay refusal and audit passed.'
        } finally {
            if (!$process.HasExited) {$process.Kill();$process.WaitForExit()}
            $process.Dispose()
            if ($fixture) {Remove-Item -LiteralPath $fixture -Recurse -Force}
        }
    }
    'Owner signer verified. Wrong client, surface, mode, session, expiry and extra fields rejected.'
} finally {$cert.Dispose();$key.Dispose();$verifier.Dispose()}
