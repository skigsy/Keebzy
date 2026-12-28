[Keebzy](../README.md) · [Setup](setup.md) · [How it works](architecture.md) · [Reference](reference.md)

# Signing one managed owner command

Use this only if you already have an independent, trusted Windows terminal with a dedicated owner-controlled RSA certificate. Keep the private key inaccessible to agents, including agents running under your Windows account. Never send the certificate with a private key, a PIN or a password to the managed computer. A chat message, even one with a sender label, cannot sign a request.

The client and signing helper require PowerShell 7. Use a reviewed source checkout on the independent terminal. The signer is separate from the managed installation. The commands below assume you are at the repository root on that terminal.

## One-time setup

For remote recovery alone, use `ResumePublicKey`. It authorizes one signed release at a time. Ordinary mode, settings and permission commands keep their current behavior.

Use `OwnerPublicKey` only if you also want to require signatures for settings changes. With both values present, use separate certificates. Only `ResumePublicKey` can authorize a release, and only `OwnerPublicKey` can sign a settings change. If you remove the dedicated key, an existing owner key becomes eligible to authorize releases again. With neither value, signed release is unavailable.

On the independent terminal select your existing signing certificate by its known thumbprint. Use a 2048 to 8192 bit RSA key. Only the public part is exported.

```powershell
$thumbprint = Read-Host 'Owner certificate thumbprint'
$cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$thumbprint"
$public = & ./scripts/sign-owner.ps1 -Certificate $cert -ExportPublicKey
$public
[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Convert]::FromBase64String($public)))
```

An administrator on the managed computer can enroll that public value once. Use a protected machine policy key. Compare the fingerprint with the independent terminal through a trusted channel. Do not delegate enrollment or allow an agent to choose a key. The fingerprint and public key must come from the owner.

```powershell
# In an elevated, 64-bit PowerShell 7 session controlled by the administrator
$ErrorActionPreference = 'Stop'
if (![Environment]::Is64BitProcess) { throw 'Use 64-bit PowerShell' }
$bytes = [Convert]::FromBase64String((Read-Host 'Public blob'))
$expected = Read-Host 'SHA-256 from owner terminal'
if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -cne $expected -or $bytes[0] -ne 6) { throw 'Public key mismatch' }
$name = 'ResumePublicKey'  # Use OwnerPublicKey for the broader policy only
$path = 'HKLM:\SOFTWARE\Policies\Keebzy'
if (!(Test-Path -LiteralPath $path)) { New-Item -Path $path -ErrorAction Stop | Out-Null }
New-ItemProperty -LiteralPath $path -Name $name -PropertyType Binary -Value $bytes -ErrorAction Stop | Out-Null
$stored = Get-ItemPropertyValue -LiteralPath $path -Name $name
if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stored)) -cne $expected) { throw 'Check enrollment' }
```

This refuses to overwrite an existing value. Check `keebzy holds --json` on the managed computer. For dedicated recovery, `signerConfigured` must be true and `signerPolicy` must be `ResumePublicKey`. An invalid dedicated key blocks signed recovery until an administrator corrects it. Do not enroll a key on an installation where agents can change machine policy, replace the running verifier or access the signing terminal.

## One paused route

Run `keebzy holds --json` on the managed computer. Check the agent, route, cause and time. Follow [the managed release steps](reference.md#find-and-release-a-managed-pause) to preview a single row. A signature for `resume client:demo Desktop` cannot release another client, another surface or a later Stop.

On your independent terminal, enter the command you intend to authorize. Compare the exact client or thread ID and route with your own records. For a thread the form is `resume thread:<uuid> Chrome` or `resume thread:<uuid> Desktop`. Use the certificate selected above.

```powershell
$change = Read-Host 'Intended resume command'
& ./scripts/sign-owner.ps1 -Certificate $cert -ExpectedChange $change -Payload (Read-Host 'Preview payload')
```

Return only the signature. The agent can submit it through the owner client. A direct `set` cannot release a pause.

## One session

The following mode change needs the broader `OwnerPublicKey` policy and its own signing certificate.

On the managed computer, use [the owner client](reference.md#managed-owner-commands). Confirm the exact session and its inheritance. A plan does not change anything.

```powershell
$owner = './scripts/keebzy-owner.ps1'
$session = Read-Host 'Exact managed session key'
& $owner show "session $session"
$plan = & $owner plan "session $session autopilot" | ConvertFrom-Json
if (!$plan.signerConfigured) { throw 'No owner public key enrolled' }
$plan.payload
```

On the independent terminal, obtain the session ID independently from the intended conversation. Type the intended change yourself. Do not copy the expected change from the supplied plan. In the session where you selected the certificate, sign once.

```powershell
$thread = [guid]::ParseExact((Read-Host 'Intended thread UUID'), 'D')
& ./scripts/sign-owner.ps1 -Certificate $cert -ExpectedChange "session t3:$thread autopilot" -Payload (Read-Host 'Preview payload')
```

Return only the signature to the managed client. It authorizes one application of this exact change within five minutes. The verifier binds the command to this controller instance and the observed revisions. A hold, grant or active review can still block it. If the call times out, inspect the scope and local audit before doing anything else.

```powershell
& $owner apply $plan.payload -Signature (Read-Host 'Signature')
& $owner show "session $session"
```

Use a new preview and signature with `inherit` instead of `autopilot` to clear the session override. Neither command resolves an outstanding request. Stop, Resume and access decisions stay separate.

To test the signer locally, run `./tests/e2e/owner-signing.ps1`. It creates an in-memory test certificate and checks signature interoperability, scope, value and expiry. Pass `-ControllerChecks` with the test executable saved by `build-controller.ps1 -BrowserChecks` to exercise the real owner client against a disposable controller pipe. Neither test enrolls a key.
