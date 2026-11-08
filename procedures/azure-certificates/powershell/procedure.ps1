<#
.SYNOPSIS
    Implementazione PowerShell della procedura Azure Certificates.
.DESCRIPTION
    Catena a tre livelli (Root CA, Issuing CA ADR, certificato del device) e
    certificato self-signed del solo device. Gli step 01-04 delegano agli script
    delle procedure ADR e IoT Hub, che restano l'unica implementazione di CA,
    policy ed enrollment; gli step 05-06 lavorano solo sui file locali.
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('01', '02', '03', '04', '05', '06', '07', '08', '09', '10')]
    [string]$StepId
)

$env:SHIPYARD_STEP_ID = $StepId
. (Join-Path $PSScriptRoot '..\..\_shared\powershell\Shipyard.Common.ps1')

function Invoke-DelegatedStep {
    # Esegue lo step di un'altra procedura nello stesso processo. Le variabili
    # d'ambiente SHIPYARD_* sono le stesse: ogni parametro di questa procedura
    # usa il nome di variabile della procedura che possiede lo step.
    param([Parameter(Mandatory)][string]$Procedure, [Parameter(Mandatory)][string]$Step)

    $script = Join-Path $PSScriptRoot "..\..\$Procedure\powershell\procedure.ps1"
    if (-not (Test-Path -LiteralPath $script)) { throw "Script della procedura '$Procedure' non trovato: $script" }
    & $script -StepId $Step
    $env:SHIPYARD_STEP_ID = $StepId
}

function Invoke-Step01 { Invoke-DelegatedStep -Procedure 'azure-iot-adr' -Step '01' }

function Invoke-Step02 {
    # Livelli 1 e 2 della catena: Root CA, Issuing CA e certificate policy ADR.
    Write-ShipyardGuide -Title 'Catena a tre livelli' -Lines @(
        'Livello 1: Root CA ADR (vertice della trust chain).',
        'Livello 2: Issuing CA ADR, che emette i certificati dei device.',
        'Livello 3: il certificato del device, emesso da DPS dalla CSR generata sul device.'
    )
    Invoke-DelegatedStep -Procedure 'azure-iot-adr' -Step '04'
}

function Invoke-Step03 {
    # Collega la catena a DPS: l'enrollment group riferisce Issuing CA e policy.
    Invoke-DelegatedStep -Procedure 'azure-iot-hub' -Step '07'
}

function Invoke-Step04 { Invoke-DelegatedStep -Procedure 'azure-iot-adr' -Step '05' }

function Invoke-Step05 {
    # Certificato del solo device: IoT Hub ne memorizza l'impronta, chiave e certificato restano nella configuration root.
    $deviceId = Get-ShipyardValue SHIPYARD_DEVICE_ID
    $validDaysText = Get-ShipyardValue SHIPYARD_DEVICE_CERTIFICATE_VALID_DAYS -Default '365'
    $validDays = 0
    if (-not [int]::TryParse($validDaysText, [ref]$validDays)) { throw 'La validita del certificato deve essere un numero intero di giorni.' }

    $outputDirectory = Get-ShipyardCertificateDirectory -DeviceId $deviceId
    Write-Host "Genero certificato self-signed ECC P-384 per '$deviceId'..." -ForegroundColor Cyan
    $material = New-ShipyardSelfSignedCertificate -DeviceId $deviceId -OutputDirectory $outputDirectory -ValidDays $validDays
    Write-Host "Certificato: $($material.CertificatePath)" -ForegroundColor Green
    Write-Host "Thumbprint: $($material.Thumbprint)" -ForegroundColor Green
    Write-Host "Chiave privata: $($material.KeyPath)" -ForegroundColor Yellow
    Write-Host 'Proteggere la chiave privata: non va distribuita con il materiale didattico.' -ForegroundColor Yellow
    Write-ShipyardResource -Kind configurationCertificate -Value $material.CertificatePath -Label "$deviceId (self-signed)" `
        -Details "thumbprint $($material.Thumbprint) · valido $validDays giorni"
}

function Get-CertificateExpiryStatus {
    # Scaduto, in scadenza (entro 30 giorni) oppure valido: serve a pianificare la rotazione.
    param([Parameter(Mandatory)][datetime]$NotAfter)

    $days = [int][math]::Floor(($NotAfter.ToUniversalTime() - [DateTime]::UtcNow).TotalDays)
    if ($days -lt 0) { return "SCADUTO da $(-$days) giorni" }
    if ($days -le 30) { return "IN SCADENZA tra $days giorni" }
    "valido ($days giorni)"
}

function Invoke-Step06 {
    # Elenco in sola lettura dei certificati del progetto; i file con chiavi private non vengono mai letti.
    $root = Join-Path (Get-ShipyardValue AZURE_IOT_SHIPYARD_CONFIG_PATH) 'certificates'
    if (-not (Test-Path -LiteralPath $root)) { Write-Host 'Nessun certificato nel progetto.'; return }
    $rows = foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -File | Where-Object { $_.Extension -in '.cer', '.crt', '.pem' }) {
        if ((Get-Content -LiteralPath $file.FullName -Raw) -match 'PRIVATE KEY') { continue }
        try {
            $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new($file.FullName)
            try {
                [pscustomobject]@{
                    File = [IO.Path]::GetRelativePath($root, $file.FullName)
                    Subject = $certificate.Subject
                    Issuer = $certificate.Issuer
                    Thumbprint = $certificate.Thumbprint
                    NotAfter = $certificate.NotAfter.ToString('yyyy-MM-dd')
                    Status = Get-CertificateExpiryStatus -NotAfter $certificate.NotAfter
                }
            }
            finally { $certificate.Dispose() }
        }
        catch { continue }
    }
    if (-not $rows) { Write-Host 'Nessun certificato leggibile nel progetto.'; return }
    ($rows | Format-List | Out-String -Width 200).TrimEnd() | Write-Host
}

function Get-DeviceThumbprints {
    # Legge le impronte correnti; la rotazione ha senso solo per x509_thumbprint (selfSigned).
    param([Parameter(Mandatory)][string]$Hub, [Parameter(Mandatory)][string]$Group, [Parameter(Mandatory)][string]$DeviceId)

    $result = Invoke-AzNative -Arguments @('iot', 'hub', 'device-identity', 'show', '--hub-name', $Hub, '--resource-group', $Group, '--device-id', $DeviceId, '--auth-type', 'login', '--output', 'json') -Quiet
    if ($result.ExitCode -ne 0) { throw "Device '$DeviceId' non trovato nello IoT Hub '$Hub' (resource group '$Group')." }
    $device = $result.Text | ConvertFrom-Json
    if ($device.authentication.type -ne 'selfSigned') {
        throw "Il device '$DeviceId' usa l'autenticazione '$($device.authentication.type)': la rotazione per thumbprint vale solo per x509_thumbprint (selfSigned). Con x509_ca il certificato si rinnova richiedendone uno nuovo a DPS."
    }
    [pscustomobject]@{
        Primary = [string]$device.authentication.x509Thumbprint.primaryThumbprint
        Secondary = [string]$device.authentication.x509Thumbprint.secondaryThumbprint
    }
}

function Invoke-Step07 {
    # Rotazione in due tempi: qui si aggiunge il nuovo certificato come SECONDARIO e il primario resta valido,
    # cosi' il device continua a connettersi finche' non passa al nuovo certificato.
    $hub = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $group = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $deviceId = Get-ShipyardValue SHIPYARD_DEVICE_ID
    $validDays = 0
    if (-not [int]::TryParse((Get-ShipyardValue SHIPYARD_DEVICE_CERTIFICATE_VALID_DAYS -Default '365'), [ref]$validDays)) { throw 'La validita del certificato deve essere un numero intero di giorni.' }

    $current = Get-DeviceThumbprints -Hub $hub -Group $group -DeviceId $deviceId
    if ([string]::IsNullOrWhiteSpace($current.Primary)) { throw "Il device '$deviceId' non ha un thumbprint primario: nulla da ruotare." }
    if (-not [string]::IsNullOrWhiteSpace($current.Secondary)) {
        throw "Il device '$deviceId' ha gia' un certificato secondario ($($current.Secondary)). Eseguire prima «Scambia primario e secondario» o rimuovere il secondario: non viene sovrascritto."
    }

    $outputDirectory = Get-ShipyardCertificateDirectory -DeviceId $deviceId
    Write-Host "Genero il nuovo certificato self-signed ECC P-384 per '$deviceId'..." -ForegroundColor Cyan
    $material = New-ShipyardSelfSignedCertificate -DeviceId $deviceId -OutputDirectory $outputDirectory -ValidDays $validDays
    Invoke-Az iot hub device-identity update --hub-name $hub --resource-group $group --device-id $deviceId --auth-method x509_thumbprint `
        --primary-thumbprint $current.Primary --secondary-thumbprint $material.Thumbprint --auth-type login
    Write-Host "Primario invariato: $($current.Primary)" -ForegroundColor Green
    Write-Host "Nuovo secondario: $($material.Thumbprint)" -ForegroundColor Green
    Write-Host "Chiave privata del nuovo certificato: $($material.KeyPath)" -ForegroundColor Yellow
    Write-ShipyardResource -Kind configurationCertificate -Value $material.CertificatePath -Label "$deviceId (secondario)" `
        -Details "thumbprint $($material.Thumbprint) · valido $validDays giorni · secondario di $hub"
}

function Invoke-Step08 {
    # Secondo tempo: scambia primario e secondario. Il certificato precedente resta come secondario (fallback)
    # finche' non viene sostituito dalla rotazione successiva.
    $hub = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $group = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $deviceId = Get-ShipyardValue SHIPYARD_DEVICE_ID

    $current = Get-DeviceThumbprints -Hub $hub -Group $group -DeviceId $deviceId
    if ([string]::IsNullOrWhiteSpace($current.Secondary)) { throw "Il device '$deviceId' non ha un certificato secondario: eseguire prima «Ruota certificato del device»." }
    Invoke-Az iot hub device-identity update --hub-name $hub --resource-group $group --device-id $deviceId --auth-method x509_thumbprint `
        --primary-thumbprint $current.Secondary --secondary-thumbprint $current.Primary --auth-type login
    Write-Host "Nuovo primario: $($current.Secondary)" -ForegroundColor Green
    Write-Host "Secondario (precedente primario): $($current.Primary)" -ForegroundColor Green
}

function Invoke-Step09 {
    # Rinnovo del leaf x509_ca: non c'e' un thumbprint da ruotare, si chiede un nuovo certificato a DPS
    # (nuova chiave e CSR, directory per tentativo). Riusa il ramo x509_ca dello step "Crea device".
    $env:SHIPYARD_DEVICE_AUTH_METHOD = 'x509_ca'
    Write-Host "Rinnovo il certificato leaf di '$(Get-ShipyardValue SHIPYARD_DEVICE_ID)' richiedendone uno nuovo a DPS." -ForegroundColor Cyan
    Invoke-DelegatedStep -Procedure 'azure-iot-hub-device' -Step '02'
    Write-Host 'Il device deve ora usare il nuovo certificato (issued-chain.pem) e la nuova chiave; quelli precedenti restano nella loro cartella.' -ForegroundColor Yellow
}

function Invoke-Step10 {
    # Rimuove il secondario dopo una rotazione completata. Si rifiuta se non c'e' nulla da togliere.
    $hub = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $group = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $deviceId = Get-ShipyardValue SHIPYARD_DEVICE_ID

    $current = Get-DeviceThumbprints -Hub $hub -Group $group -DeviceId $deviceId
    if ([string]::IsNullOrWhiteSpace($current.Secondary)) { throw "Il device '$deviceId' non ha un certificato secondario: nulla da rimuovere." }
    if ([string]::IsNullOrWhiteSpace($current.Primary)) { throw "Il device '$deviceId' non ha un primario: rimuovere il secondario lo lascerebbe senza certificato." }
    Invoke-Az iot hub device-identity update --hub-name $hub --resource-group $group --device-id $deviceId --auth-method x509_thumbprint `
        --primary-thumbprint $current.Primary --secondary-thumbprint '""' --auth-type login   # '""' = argomento vuoto letterale per az.cmd su Windows
    Write-Host "Secondario rimosso ($($current.Secondary)). Primario invariato: $($current.Primary)" -ForegroundColor Green
}

switch ($StepId) {
    '01' { Invoke-Step01 }
    '02' { Invoke-Step02 }
    '03' { Invoke-Step03 }
    '04' { Invoke-Step04 }
    '05' { Invoke-Step05 }
    '06' { Invoke-Step06 }
    '07' { Invoke-Step07 }
    '08' { Invoke-Step08 }
    '09' { Invoke-Step09 }
    '10' { Invoke-Step10 }
}
