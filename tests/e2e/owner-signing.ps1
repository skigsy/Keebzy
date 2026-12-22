# Disposable in-memory certificate only. Never consult a store, registry or desk.
using namespace System.Security.Cryptography
using namespace System.Security.Cryptography.X509Certificates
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
    'Owner signer verified. Changed mode, changed session, expiration and extra fields rejected.'
} finally {$cert.Dispose();$key.Dispose();$verifier.Dispose()}
