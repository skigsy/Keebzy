# Run only on the owner's independent Windows terminal, never on the agent host.
# The certificate stays local. Only the public blob and signatures leave it.
using namespace System.Security.Cryptography
using namespace System.Security.Cryptography.X509Certificates
[CmdletBinding(DefaultParameterSetName='Sign',PositionalBinding=$false)]
param(
    [Parameter(Mandatory)][X509Certificate2]$Certificate,
    [Parameter(Mandatory,ParameterSetName='Export')][switch]$ExportPublicKey,
    [Parameter(Mandatory,ParameterSetName='Sign')][string]$Payload,
    [Parameter(Mandatory,ParameterSetName='Sign')][string]$ExpectedChange
)
$ErrorActionPreference='Stop'
$publicKey=[RSACertificateExtensions]::GetRSAPublicKey($Certificate)
try {
    if (!$publicKey -or $publicKey.KeySize -lt 2048 -or $publicKey.KeySize -gt 8192) {throw 'Use an RSA certificate with a 2048 to 8192 bit key.'}
    if ($ExportPublicKey) {
        $options=[CspParameters]::new(24)
        $options.Flags=[CspProviderFlags]::CreateEphemeralKey
        $provider=[RSACryptoServiceProvider]::new($options)
        try {
            $provider.ImportParameters($publicKey.ExportParameters($false))
            [Convert]::ToBase64String($provider.ExportCspBlob($false))
        } finally {$provider.Dispose()}
        return
    }
    $fields=$Payload.Split('|')
    if ($fields.Count -ne 7 -or $fields[0] -cne 'keebzy-owner-v1' -or
        $fields[1] -cnotmatch '\A[0-9a-f]{32}\z' -or $fields[2] -cnotmatch '\A[0-9a-f]{32}\z' -or
        $fields[3] -cnotmatch '\A[0-9]{1,19}\z' -or $fields[4] -cnotmatch '\A(?:[0-9a-f]{32})?\z' -or
        $fields[5] -cnotmatch '\A[0-9]{18}\z' -or $fields[6] -cnotmatch '\A[!-~]+ [!-~]+ [!-~]+\z' -or
        ![string]::Equals($fields[6],$ExpectedChange,[StringComparison]::Ordinal)) {throw 'Unexpected payload or change.'}
    $age=[DateTime]::UtcNow.Ticks-[long]$fields[5]
    if ($age -lt 0 -or $age -gt [TimeSpan]::FromMinutes(5).Ticks) {throw 'Expired or future preview.'}
    $privateKey=[RSACertificateExtensions]::GetRSAPrivateKey($Certificate)
    try {
        if (!$privateKey) {throw 'This terminal needs access to the owner signing key.'}
        $bytes=[Text.Encoding]::UTF8.GetBytes($Payload)
        $signature=$privateKey.SignData($bytes,[HashAlgorithmName]::SHA256,[RSASignaturePadding]::Pkcs1)
        [Convert]::ToBase64String($signature)
    } finally {if ($privateKey) {$privateKey.Dispose()}}
} finally {if ($publicKey) {$publicKey.Dispose()}}
