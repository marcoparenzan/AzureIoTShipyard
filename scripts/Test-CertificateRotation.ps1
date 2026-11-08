<#
.SYNOPSIS
    Test locale della rotazione dei certificati self-signed (Azure Certificates, step 07 e 08).
.DESCRIPTION
    Sostituisce Azure CLI con un finto `az` in una cartella temporanea (solo nel PATH del processo): restituisce JSON
    preparato e registra le chiamate. Non contatta Azure e non modifica il computer; la configuration root e' temporanea
    e viene rimossa. Verifica la logica (primario invariato, secondario mai sovrascritto, scambio, rifiuto di device non
    x509_thumbprint). Il comportamento reale della CLI va collaudato sulla VM.
#>
$ErrorActionPreference = 'Stop'
$script = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\procedures\azure-certificates\powershell\procedure.ps1'))
$work = Join-Path ([IO.Path]::GetTempPath()) ('shipyard-rotation-' + [guid]::NewGuid().ToString('N'))
$bin = Join-Path $work 'bin'; New-Item -ItemType Directory -Force $bin | Out-Null
$log = Join-Path $work 'az-calls.log'

# Fake az: returns the device JSON from FAKE_AZ_DEVICE_JSON for "device-identity show", records every call, never touches Azure.
Set-Content -Path (Join-Path $bin 'fake-az.ps1') -Value @'
$line = $args -join ' '
Add-Content -Path $env:FAKE_AZ_LOG -Value $line
if ($line -match 'device-identity show') { $env:FAKE_AZ_DEVICE_JSON; exit 0 }
if ($line -match 'device-identity update') { '{"ok":true}'; exit 0 }
exit 0
'@
Set-Content -Path (Join-Path $bin 'az.cmd') -Value '@pwsh -NoLogo -NoProfile -File "%~dp0fake-az.ps1" %*'

$env:PATH = "$bin;$env:PATH"
$env:FAKE_AZ_LOG = $log
$env:AZURE_IOT_SHIPYARD_CONFIG_PATH = Join-Path $work 'config'
$env:SHIPYARD_IOTHUB_NAME = 'hub1'; $env:SHIPYARD_IOTHUB_RESOURCE_GROUP = 'rg1'; $env:SHIPYARD_DEVICE_ID = 'dev1'
$env:SHIPYARD_DEVICE_CERTIFICATE_VALID_DAYS = '30'

function Device([string]$type, [string]$primary, [string]$secondary) {
    @{ authentication = @{ type = $type; x509Thumbprint = @{ primaryThumbprint = $primary; secondaryThumbprint = $secondary } } } | ConvertTo-Json -Compress
}
function Run([string]$step, [string]$deviceJson) {
    Remove-Item $log -ErrorAction SilentlyContinue
    $env:FAKE_AZ_DEVICE_JSON = $deviceJson
    $out = & pwsh -NoLogo -NoProfile -File $script -StepId $step 2>&1 | Out-String
    [pscustomobject]@{ Exit = $LASTEXITCODE; Out = $out; Calls = if (Test-Path $log) { @(Get-Content $log) } else { @() } }
}
$results = [ordered]@{}
$P1 = 'AAAA1111AAAA1111AAAA1111AAAA1111AAAA1111'; $P2 = 'BBBB2222BBBB2222BBBB2222BBBB2222BBBB2222'

$r = Run '07' (Device 'selfSigned' $P1 '')
$update = $r.Calls | Where-Object { $_ -match 'device-identity update' }
$newSecondary = if ($update -match '--secondary-thumbprint ([A-F0-9]{40})') { $Matches[1] } else { '' }
$results['07 add secondary: exit 0'] = ($r.Exit -eq 0)
$results['07 keeps primary unchanged'] = ($update -match "--primary-thumbprint $P1")
$results['07 new secondary is a fresh 40-hex thumbprint'] = ($newSecondary.Length -eq 40 -and $newSecondary -ne $P1)
$results['07 uses x509_thumbprint + login auth'] = ($update -match '--auth-method x509_thumbprint' -and $update -match '--auth-type login')
$results['07 registers the certificate marker'] = ($r.Out -match '__AZURE_IOT_SHIPYARD_RESOURCE__' -and $r.Out -match 'configurationCertificate')
$results['07 certificate + key written locally'] = (@(Get-ChildItem (Join-Path $work 'config\certificates\dev1') -Recurse -File).Count -ge 2)

$r = Run '07' (Device 'selfSigned' $P1 $P2)
$results['07 refuses to overwrite an existing secondary'] = ($r.Exit -ne 0 -and $r.Out -match "gia' un certificato secondario" -and -not ($r.Calls -match 'device-identity update'))

$r = Run '07' (Device 'sas' '' '')
$results['07 refuses a device that is not x509_thumbprint'] = ($r.Exit -ne 0 -and $r.Out -match 'selfSigned' -and -not ($r.Calls -match 'device-identity update'))

$r = Run '08' (Device 'selfSigned' $P1 $P2)
$update = $r.Calls | Where-Object { $_ -match 'device-identity update' }
$results['08 swaps: secondary becomes primary'] = ($r.Exit -eq 0 -and $update -match "--primary-thumbprint $P2" -and $update -match "--secondary-thumbprint $P1")

$r = Run '08' (Device 'selfSigned' $P1 '')
$results['08 refuses without a secondary'] = ($r.Exit -ne 0 -and $r.Out -match 'non ha un certificato secondario' -and -not ($r.Calls -match 'device-identity update'))

$r = Run '10' (Device 'selfSigned' $P1 $P2)
$update = $r.Calls | Where-Object { $_ -match 'device-identity update' }
$results['10 removes the secondary, keeps the primary'] = ($r.Exit -eq 0 -and $update -match "--primary-thumbprint $P1" -and $update -match '--secondary-thumbprint')

$r = Run '10' (Device 'selfSigned' $P1 '')
$results['10 refuses without a secondary'] = ($r.Exit -ne 0 -and $r.Out -match 'nulla da rimuovere' -and -not ($r.Calls -match 'device-identity update'))

# Expiry status in the certificate list (step 06): one expired, one expiring, one valid certificate.
$certRoot = Join-Path $work 'config\certificates\expiry'
New-Item -ItemType Directory -Force $certRoot | Out-Null
foreach ($case in @(@('old', -10), @('soon', 10), @('fine', 200))) {
    $key = [Security.Cryptography.RSA]::Create(2048)
    $req = [Security.Cryptography.X509Certificates.CertificateRequest]::new("CN=$($case[0])", $key, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $from = [DateTimeOffset]::UtcNow.AddDays($case[1] - 30)
    $cert = $req.CreateSelfSigned($from, $from.AddDays(30 + 0) )
    [IO.File]::WriteAllBytes((Join-Path $certRoot "$($case[0]).cer"), $cert.Export('Cert'))
}
$r = Run '06' ''
$results['06 flags expired / expiring / valid'] = ($r.Out -match 'SCADUTO' -and $r.Out -match 'IN SCADENZA' -and $r.Out -match 'valido \(')

$results.GetEnumerator() | ForEach-Object { '{0,-6} {1}' -f ($(if ($_.Value) { 'PASS' } else { 'FAIL' })), $_.Key }
"failures: $(@($results.Values | Where-Object { -not $_ }).Count)"
Remove-Item -Recurse -Force $work
