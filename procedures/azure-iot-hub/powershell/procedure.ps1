<#
.SYNOPSIS
    Implementazione PowerShell di DPS e IoT Hub integrati con ADR.
.DESCRIPTION
    Tre modalita' per lo stesso Hub, ciascuna con i propri certificati:
      direct  solo Hub (step 04): i device usano un certificato self-signed (thumbprint).
      dps     Hub + DPS classico (04, 09-13): CA self-signed locale, enrollment group con attestation CA.
      adr     Hub + DPS + ADR (02-06, 15, 07): ordine DPS -> link ADR -> Hub -> link ADR -> Root/Issuing CA e policy ADR -> enrollment (CA di bootstrap).
    Il tag 'provisioning' sull'Hub registra la modalita' per lo step Device.
    Gli step 09-13 (DPS classico) NON sono stati eseguiti contro Azure: collaudare dal vivo.
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('01', '02', '03', '04', '05', '06', '07', '08', '09', '10', '11', '12', '13', '14', '15')]
    [string]$StepId
)

$env:SHIPYARD_STEP_ID = $StepId
. (Join-Path $PSScriptRoot '..\..\_shared\powershell\Shipyard.Common.ps1')

function Invoke-Step01 {
    # Prepara sessione, versione azure-iot e provider richiesti dal flusso.
    $tenantId = Get-ShipyardValue SHIPYARD_TENANT_ID
    $subscriptionId = Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID
    Initialize-AzureContext -TenantId $tenantId -SubscriptionId $subscriptionId
    Ensure-AzCliExtension -Name azure-iot -RequiredVersion 1.0.0b2 -AllowPreview
    Register-AzureProviders -Providers @('Microsoft.Devices', 'Microsoft.DeviceRegistry')
}

function Invoke-Step02 {
    # Crea DPS con identity di sistema soltanto dopo il preflight della preview.
    $region = Get-ShipyardValue SHIPYARD_REGION
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $dpsName = Get-ShipyardValue SHIPYARD_DPS_NAME
    $projectName = Get-ShipyardValue SHIPYARD_PROJECT_NAME
    $environment = Get-ShipyardEnvironmentName

    Write-ShipyardGuide -Title 'Device Provisioning Service' -Lines @(
        "DPS '$dpsName' assegna automaticamente i device a uno IoT Hub.",
        "Regola: nel flusso ADR il DPS va creato e collegato prima degli IoT Hub.",
        "DPS, namespace ADR e IoT Hub devono trovarsi nella stessa regione: $region."
    )

    Assert-AzureDeviceRegistryIotHubPreview -Region $region
    # Resource group esistente o nuovo: viene creato solo se manca.
    Initialize-ShipyardResourceGroup -Name $resourceGroup -Location $region

    $existing = Invoke-AzNative -Arguments @(
        'iot', 'dps', 'show', '--name', $dpsName, '--resource-group', $resourceGroup
    ) -Quiet
    if ($existing.ExitCode -ne 0) {
        $tags = Get-ShipyardTags $projectName $environment $region 'dps'
        Invoke-Az iot dps create --name $dpsName --resource-group $resourceGroup --location $region --system-assigned-mi --tags @tags
    }
    else { Write-Host "DPS $dpsName gia esistente." -ForegroundColor Green }
    Invoke-Az iot dps show --name $dpsName --resource-group $resourceGroup --query id -o tsv
    Write-ShipyardResource -Kind azureDps -Value $dpsName -Label $dpsName -ResourceGroup $resourceGroup -Type 'Microsoft.Devices/provisioningServices' -Location $region
}

function Invoke-Step03 {
    # Collega il resource ID completo del DPS al namespace ADR; le letture Quiet
    # impediscono ai warning preview di contaminare l'ID.
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $namespaceName = Get-ShipyardValue SHIPYARD_ADR_NAMESPACE_NAME
    # Resource group del namespace ADR; vuoto = lo stesso di DPS e IoT Hub.
    $adrResourceGroup = Get-ShipyardValue SHIPYARD_ADR_RESOURCE_GROUP -Default $resourceGroup -Optional
    $dpsName = Get-ShipyardValue SHIPYARD_DPS_NAME
    $dpsLinkName = Get-ShipyardValue SHIPYARD_DPS_LINK_NAME

    Write-ShipyardGuide -Title 'Collegamento DPS -> ADR' -Lines @(
        "Il link '$dpsLinkName' registra DPS come provisioning endpoint del namespace '$namespaceName'.",
        "La managed identity di sistema evita connection string nello script.",
        "Attenzione: il collegamento di servizi esistenti a un namespace ADR non e' reversibile."
    )

    $dps = Invoke-AzNative -Arguments @(
        'iot', 'dps', 'show', '--name', $dpsName, '--resource-group', $resourceGroup,
        '--query', 'id', '--output', 'tsv'
    ) -Quiet
    if ($dps.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($dps.Text)) { throw "DPS $dpsName non trovato." }
    $link = Invoke-AzNative -Arguments @(
        'iot', 'adr', 'ns', 'link', 'dps', 'show', '--name', $dpsLinkName, '--namespace', $namespaceName,
        '--resource-group', $adrResourceGroup
    ) -Quiet
    if ($link.ExitCode -ne 0) {
        Invoke-Az iot adr ns link dps add --name $dpsLinkName --namespace $namespaceName --resource-group $adrResourceGroup --dps-id $dps.Text.Trim() --system-assigned-mi
    }
    else { Write-Host "Link DPS $dpsLinkName gia esistente." -ForegroundColor Green }
}

function Invoke-Step04 {
    # Crea uno Hub Standard: F1 non supporta l'integrazione ADR corrente.
    $region = Get-ShipyardValue SHIPYARD_REGION
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $sku = Get-ShipyardValue SHIPYARD_IOTHUB_SKU
    $projectName = Get-ShipyardValue SHIPYARD_PROJECT_NAME
    $environment = Get-ShipyardEnvironmentName

    Write-ShipyardGuide -Title 'IoT Hub' -Lines @(
        "IoT Hub '$hubName' sara' il gateway cloud dei device.",
        "Regola: l'integrazione ADR richiede una SKU Standard; F1 non e' supportata.",
        "SKU selezionata: $sku. Regione condivisa con ADR e DPS: $region."
    )

    if ($sku -eq 'F1') { throw 'L integrazione ADR richiede uno IoT Hub Standard (S1, S2 o S3); F1 non e supportato.' }
    Initialize-ShipyardResourceGroup -Name $resourceGroup -Location $region

    $existing = Invoke-AzNative -Arguments @(
        'iot', 'hub', 'show', '--name', $hubName, '--resource-group', $resourceGroup
    ) -Quiet
    if ($existing.ExitCode -ne 0) {
        $tags = Get-ShipyardTags $projectName $environment $region 'hub'
        # Default 'direct'; gli step ADR (05) e DPS classico (10) lo sovrascrivono con la loro modalita'.
        $tags += 'provisioning=direct'
        Invoke-Az iot hub create --name $hubName --resource-group $resourceGroup --location $region --sku $sku --system-assigned-mi --tags @tags
    }
    else { Write-Host "IoT Hub $hubName gia esistente." -ForegroundColor Green }
    Invoke-Az iot hub show --name $hubName --resource-group $resourceGroup --query id -o tsv
    Write-ShipyardResource -Kind azureIotHub -Value $hubName -Label $hubName -ResourceGroup $resourceGroup -Type 'Microsoft.Devices/IotHubs' -Location $region
}

function Invoke-Step05 {
    # Registra lo Hub come endpoint messaging e lascia alla CLI le role assignment.
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $namespaceName = Get-ShipyardValue SHIPYARD_ADR_NAMESPACE_NAME
    # Resource group del namespace ADR; vuoto = lo stesso di DPS e IoT Hub.
    $adrResourceGroup = Get-ShipyardValue SHIPYARD_ADR_RESOURCE_GROUP -Default $resourceGroup -Optional
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $hubLinkName = Get-ShipyardValue SHIPYARD_HUB_LINK_NAME

    Write-ShipyardGuide -Title 'Collegamento IoT Hub -> ADR' -Lines @(
        "Il link '$hubLinkName' registra IoT Hub come messaging endpoint del namespace '$namespaceName'.",
        "Il comando prepara le autorizzazioni necessarie tramite managed identity.",
        "Attenzione: il collegamento di servizi esistenti a un namespace ADR non e' reversibile."
    )

    $hub = Invoke-AzNative -Arguments @(
        'iot', 'hub', 'show', '--name', $hubName, '--resource-group', $resourceGroup,
        '--query', 'id', '--output', 'tsv'
    ) -Quiet
    if ($hub.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($hub.Text)) { throw "IoT Hub $hubName non trovato." }
    $link = Invoke-AzNative -Arguments @(
        'iot', 'adr', 'ns', 'link', 'hub', 'show', '--name', $hubLinkName, '--namespace', $namespaceName,
        '--resource-group', $adrResourceGroup
    ) -Quiet
    if ($link.ExitCode -ne 0) {
        Invoke-Az iot adr ns link hub add --name $hubLinkName --namespace $namespaceName --resource-group $adrResourceGroup --hub-id $hub.Text.Trim() --system-assigned-mi
    }
    else { Write-Host "Link IoT Hub $hubLinkName gia esistente." -ForegroundColor Green }
    # Lo step Device legge questo tag per scegliere il flusso ADR.
    Set-ShipyardHubProvisioning -HubName $hubName -ResourceGroup $resourceGroup -Mode adr
}

function Invoke-Step06 {
    # Attende il provisioning asincrono e rende visibile lo stato dei due link.
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $namespaceName = Get-ShipyardValue SHIPYARD_ADR_NAMESPACE_NAME
    # Resource group del namespace ADR; vuoto = lo stesso di DPS e IoT Hub.
    $adrResourceGroup = Get-ShipyardValue SHIPYARD_ADR_RESOURCE_GROUP -Default $resourceGroup -Optional
    Invoke-Az iot adr ns link wait --namespace $namespaceName --resource-group $adrResourceGroup
    Invoke-Az iot adr ns link dps list --namespace $namespaceName --resource-group $adrResourceGroup -o table
    Invoke-Az iot adr ns link hub list --namespace $namespaceName --resource-group $adrResourceGroup -o table
}

function Test-EnrollmentGroupReady {
    # $true = il gruppo esiste gia' con una CA verificata (niente da creare); $false = non esiste.
    # 'create' non sovrascrive (409202). Un gruppo con certificato intermedio (--certificate-path) o con
    # chiave simmetrica rifiuta i device (401002) e non si puo' correggere: lo elimina l'utente.
    param([string]$DpsName, [string]$ResourceGroup, [string]$EnrollmentId)

    $group = Invoke-AzNative -Arguments @(
        'iot', 'dps', 'enrollment-group', 'show', '--dps-name', $DpsName, '--resource-group', $ResourceGroup,
        '--enrollment-id', $EnrollmentId, '--auth-type', 'key',
        '--query', '{type:attestation.type,signing:attestation.x509.signingCertificates.primary.info.sha1Thumbprint}', '--output', 'json'
    ) -Quiet
    if ($group.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($group.Text)) { return $false }
    $info = $group.Text | ConvertFrom-Json
    $delete = "az iot dps enrollment-group delete --dps-name $DpsName --resource-group $ResourceGroup --enrollment-id $EnrollmentId --auth-type key"
    if ([string]$info.type -notmatch 'x509') {
        throw "L'enrollment group '$EnrollmentId' esiste gia' con attestation '$($info.type)' (non X.509) e non puo' essere sovrascritto. Eliminarlo e rieseguire lo step: $delete. I device registrati con la chiave simmetrica andranno registrati di nuovo."
    }
    if (-not [string]::IsNullOrWhiteSpace([string]$info.signing)) {
        throw "L'enrollment group '$EnrollmentId' usa un certificato intermedio (thumbprint $($info.signing)): DPS rifiuta i device con 401002 Invalid certificate. Serve un gruppo con CA verificata. Eliminarlo e rieseguire lo step: $delete"
    }
    Write-Host "L'enrollment group '$EnrollmentId' esiste gia' con una CA verificata: niente da creare." -ForegroundColor Green
    return $true
}

function Invoke-Step07 {
    # L'enrollment group usa attestation X.509 (CA di bootstrap) e riferisce ICA/policy ADR
    # per l'emissione del certificato operativo richiesto tramite CSR.
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $dpsName = Get-ShipyardValue SHIPYARD_DPS_NAME
    $enrollmentId = Get-ShipyardValue SHIPYARD_DPS_ENROLLMENT_ID
    $namespaceName = Get-ShipyardValue SHIPYARD_ADR_NAMESPACE_NAME
    # Resource group del namespace ADR; vuoto = lo stesso di DPS e IoT Hub.
    $adrResourceGroup = Get-ShipyardValue SHIPYARD_ADR_RESOURCE_GROUP -Default $resourceGroup -Optional
    $issuingCaName = Get-ShipyardValue SHIPYARD_ADR_ISSUING_CA_NAME
    $policyName = Get-ShipyardValue SHIPYARD_ADR_POLICY_NAME

    Write-ShipyardGuide -Title 'Enrollment group X.509' -Lines @(
        "L'enrollment '$enrollmentId' associa i device alla gerarchia PKI ADR.",
        "Regola: adr-ca-name deve indicare la Issuing CA di tipo ICA, non la Root CA.",
        "ICA selezionata: '$issuingCaName'. Certificate policy: '$policyName'."
    )

    $policy = Invoke-AzNative -Arguments @(
        'iot', 'adr', 'ns', 'ca', 'policy', 'show', '--name', $policyName, '--ca-name', $issuingCaName,
        '--namespace', $namespaceName, '--resource-group', $adrResourceGroup, '--query', 'name', '--output', 'tsv'
    ) -Quiet
    if ($policy.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($policy.Text)) {
        $available = Invoke-AzNative -Arguments @(
            'iot', 'adr', 'ns', 'ca', 'policy', 'list', '--ca-name', $issuingCaName,
            '--namespace', $namespaceName, '--resource-group', $adrResourceGroup, '--query', '[].name', '--output', 'tsv'
        ) -Quiet
        $availableNames = if ($available.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($available.Text)) {
            ($available.Text.Trim() -split "`r?`n") -join ', '
        }
        else { 'nessuna' }
        throw "Certificate policy '$policyName' non trovata sotto la ICA '$issuingCaName'. Policy disponibili: $availableNames. Selezionare la stessa policy creata dalla procedura Azure IoT ADR."
    }

    # Attestation con certificato X.509: la CA di bootstrap locale (una per progetto) viene caricata e verificata
    # su DPS e il gruppo la referenzia con --root-ca-name. Con --certificate-path (certificato intermedio) DPS
    # rifiuta i device con 401002. '--auth-type key' riguarda solo l'accesso data-plane, non l'attestation.
    $bootstrapCa = Get-ShipyardBootstrapCa
    if ($bootstrapCa.Created) { Write-Host "Creata la CA di bootstrap: $($bootstrapCa.CertificatePath)" -ForegroundColor Green }
    else { Write-Host "Uso la CA di bootstrap esistente: $($bootstrapCa.CertificatePath)" -ForegroundColor Cyan }
    Write-Host 'Proteggere bootstrap-ca-private-key.pem: firma i certificati con cui i device si presentano a DPS.' -ForegroundColor Yellow

    if (Test-EnrollmentGroupReady -DpsName $dpsName -ResourceGroup $resourceGroup -EnrollmentId $enrollmentId) { return }

    $caName = 'shipyard-bootstrap-ca'
    Register-ShipyardDpsCaCertificate -DpsName $dpsName -ResourceGroup $resourceGroup -CertificateName $caName `
        -CaCertificatePath $bootstrapCa.CertificatePath -CaKeyPath $bootstrapCa.KeyPath
    Invoke-Az iot dps enrollment-group create --dps-name $dpsName --resource-group $resourceGroup --enrollment-id $enrollmentId --auth-type key --root-ca-name $caName --allocation-policy hashed --adr-namespace $namespaceName --adr-ca-name $issuingCaName --adr-cert-policy-name $policyName
}

function Invoke-Step08 {
    # Riepilogo finale in sola lettura utile come verifica e slide conclusiva.
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $dpsName = Get-ShipyardValue SHIPYARD_DPS_NAME
    $namespaceName = Get-ShipyardValue SHIPYARD_ADR_NAMESPACE_NAME
    # Resource group del namespace ADR; vuoto = lo stesso di DPS e IoT Hub.
    $adrResourceGroup = Get-ShipyardValue SHIPYARD_ADR_RESOURCE_GROUP -Default $resourceGroup -Optional
    $issuingCaName = Get-ShipyardValue SHIPYARD_ADR_ISSUING_CA_NAME
    $policyName = Get-ShipyardValue SHIPYARD_ADR_POLICY_NAME
    $enrollmentId = Get-ShipyardValue SHIPYARD_DPS_ENROLLMENT_ID
    Invoke-Az iot hub show -g $resourceGroup -n $hubName --query identity
    Invoke-Az iot adr ns link dps list --namespace $namespaceName --resource-group $adrResourceGroup -o table
    Invoke-Az iot adr ns link hub list --namespace $namespaceName --resource-group $adrResourceGroup -o table
    Invoke-Az iot adr ns ca policy show --name $policyName --ca-name $issuingCaName --namespace $namespaceName --resource-group $adrResourceGroup
    Invoke-Az iot dps enrollment-group show --dps-name $dpsName --resource-group $resourceGroup --enrollment-id $enrollmentId
}

function Invoke-DelegatedStep {
    # Esegue lo step di un'altra procedura nello stesso processo; le variabili SHIPYARD_* sono
    # condivise, quindi i parametri usano gli stessi nomi.
    param([Parameter(Mandatory)][string]$Procedure, [Parameter(Mandatory)][string]$Step)

    $script = Join-Path $PSScriptRoot "..\..\$Procedure\powershell\procedure.ps1"
    if (-not (Test-Path -LiteralPath $script)) { throw "Script della procedura '$Procedure' non trovato: $script" }
    & $script -StepId $Step
    $env:SHIPYARD_STEP_ID = $StepId
}

function Invoke-Step15 {
    # Root CA, Issuing CA e certificate policy nel namespace ADR: e' lo step della procedura
    # Azure IoT ADR, che resta l'unica implementazione. Idempotente: riusa CA e policy esistenti.
    # Il resource group del namespace e' opzionale qui (vuoto = quello di DPS e Hub), ma lo step ADR lo richiede.
    if ([string]::IsNullOrWhiteSpace((Get-ShipyardValue SHIPYARD_ADR_RESOURCE_GROUP -Optional))) {
        $env:SHIPYARD_ADR_RESOURCE_GROUP = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    }
    Invoke-DelegatedStep -Procedure 'azure-iot-adr' -Step '04'
}

function Invoke-Step09 {
    # DPS classico: nessun namespace ADR, quindi nessun controllo della preview ADR
    # e nessun vincolo di regione tra DPS, hub e namespace.
    $region = Get-ShipyardValue SHIPYARD_REGION
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $dpsName = Get-ShipyardValue SHIPYARD_DPS_NAME
    $projectName = Get-ShipyardValue SHIPYARD_PROJECT_NAME
    $environment = Get-ShipyardEnvironmentName

    Write-ShipyardGuide -Title 'Device Provisioning Service (classico)' -Lines @(
        "DPS '$dpsName' assegna i device a uno IoT Hub collegato con un enrollment.",
        "Questa modalita' non usa ADR: il certificato del device e' firmato dalla CA self-signed del progetto e vale sia per DPS sia per lo hub."
    )

    Initialize-ShipyardResourceGroup -Name $resourceGroup -Location $region
    $existing = Invoke-AzNative -Arguments @('iot', 'dps', 'show', '--name', $dpsName, '--resource-group', $resourceGroup) -Quiet
    if ($existing.ExitCode -ne 0) {
        $tags = Get-ShipyardTags $projectName $environment $region 'dps'
        Invoke-Az iot dps create --name $dpsName --resource-group $resourceGroup --location $region --tags @tags
    }
    else { Write-Host "DPS $dpsName gia esistente." -ForegroundColor Green }
    Invoke-Az iot dps show --name $dpsName --resource-group $resourceGroup --query id -o tsv
    Write-ShipyardResource -Kind azureDps -Value $dpsName -Label $dpsName -ResourceGroup $resourceGroup -Type 'Microsoft.Devices/provisioningServices' -Location $region
}

function Invoke-Step10 {
    # Link classico DPS -> hub. La connection string dell'hub e' un segreto: si legge in
    # memoria con -Quiet, non passa da Invoke-Az (che stampa il comando) e non viene mai scritta.
    # Non vale per un DPS collegato ad ADR: li' la lista degli hub e' in sola lettura (409313).
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $dpsName = Get-ShipyardValue SHIPYARD_DPS_NAME

    Write-ShipyardGuide -Title 'Collegamento DPS -> IoT Hub (classico)' -Lines @(
        "Il DPS '$dpsName' puo' assegnare i device allo hub '$hubName' solo dopo averlo collegato.",
        "Il link usa la connection string dell'hub (policy iothubowner): serve la local auth attiva sullo hub.",
        "La connection string resta in memoria: non appare nei log e non viene salvata."
    )

    $hostName = "$hubName.azure-devices.net"
    $linked = Invoke-AzNative -Arguments @(
        'iot', 'dps', 'linked-hub', 'list', '--dps-name', $dpsName, '--resource-group', $resourceGroup,
        '--query', "[?name=='$hostName'].name", '--output', 'tsv'
    ) -Quiet
    if ($linked.ExitCode -eq 0 -and $linked.Text.Trim() -eq $hostName) {
        Write-Host "Lo hub $hostName e' gia' collegato al DPS $dpsName." -ForegroundColor Green
    }
    else {
        $cs = Invoke-AzNative -Arguments @(
            'iot', 'hub', 'connection-string', 'show', '--hub-name', $hubName, '--resource-group', $resourceGroup,
            '--policy-name', 'iothubowner', '--key-type', 'primary', '--query', 'connectionString', '--output', 'tsv'
        ) -Quiet
        if ($cs.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($cs.Text)) {
            throw "Impossibile leggere la connection string di '$hubName' (local auth disattivata o permessi mancanti)."
        }
        $location = Invoke-AzNative -Arguments @('iot', 'hub', 'show', '--name', $hubName, '--resource-group', $resourceGroup, '--query', 'location', '--output', 'tsv') -Quiet
        Write-Host "az iot dps linked-hub create --dps-name $dpsName --resource-group $resourceGroup --connection-string <nascosta> --location $($location.Text.Trim())" -ForegroundColor DarkGray
        $created = Invoke-AzNative -Arguments @(
            'iot', 'dps', 'linked-hub', 'create', '--dps-name', $dpsName, '--resource-group', $resourceGroup,
            '--connection-string', $cs.Text.Trim(), '--location', $location.Text.Trim()
        ) -Quiet
        if ($created.ExitCode -ne 0) { throw 'Creazione del link DPS -> hub non riuscita (dettagli non mostrati per non rivelare la connection string). Rieseguire la Verifica per vedere lo stato.' }
        Write-Host 'Link DPS -> hub creato.' -ForegroundColor Green
    }
    Set-ShipyardHubProvisioning -HubName $hubName -ResourceGroup $resourceGroup -Mode dps
}

function Invoke-Step11 {
    # CA self-signed del progetto per il DPS classico (cartella distinta dalla CA di bootstrap ADR).
    $ca = Get-ShipyardClassicCa
    if ($ca.Created) { Write-Host "Creata la CA classica: $($ca.CertificatePath)" -ForegroundColor Green }
    else { Write-Host "Uso la CA classica esistente: $($ca.CertificatePath)" -ForegroundColor Cyan }
    Write-Host 'Proteggere classic-ca-private-key.pem: firma i certificati dei device e il certificato di verifica.' -ForegroundColor Yellow
}

function Invoke-Step12 {
    # Enrollment group con attestation CA (certificato self-signed del progetto).
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $dpsName = Get-ShipyardValue SHIPYARD_DPS_NAME
    $enrollmentId = Get-ShipyardValue SHIPYARD_DPS_CLASSIC_ENROLLMENT_ID -Default 'forge-fleet-classic'

    Write-ShipyardGuide -Title 'Enrollment group con CA self-signed' -Lines @(
        "L'enrollment '$enrollmentId' accetta qualsiasi device il cui certificato e' firmato dalla CA del progetto.",
        'Il CN del certificato del device deve coincidere con il registration ID.',
        "I device sono assegnati a '$hubName'."
    )

    $ca = Get-ShipyardClassicCa
    if (Test-EnrollmentGroupReady -DpsName $dpsName -ResourceGroup $resourceGroup -EnrollmentId $enrollmentId) { return }

    # CA caricata e verificata su DPS (proof of possession), come per la modalita' ADR.
    $caName = Get-ShipyardValue SHIPYARD_CLASSIC_CA_NAME -Default 'shipyard-classic-ca'
    Register-ShipyardDpsCaCertificate -DpsName $dpsName -ResourceGroup $resourceGroup -CertificateName $caName `
        -CaCertificatePath $ca.CertificatePath -CaKeyPath $ca.KeyPath
    Invoke-Az iot dps enrollment-group create --dps-name $dpsName --resource-group $resourceGroup --enrollment-id $enrollmentId --auth-type key --root-ca-name $caName --allocation-policy hashed --iot-hubs "$hubName.azure-devices.net"
}

function Invoke-Step13 {
    # Registra la CA sull'hub e completa la proof of possession. Opzionale e non verificato
    # dal vivo: serve se l'hub deve riconoscere certificati firmati da questa CA.
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $caName = Get-ShipyardValue SHIPYARD_CLASSIC_CA_NAME -Default 'shipyard-classic-ca'

    Write-ShipyardGuide -Title 'CA sullo IoT Hub (proof of possession)' -Lines @(
        "L'hub riceve il certificato della CA '$caName' e genera un codice di verifica.",
        'Si dimostra il possesso della chiave presentando un certificato con CN = codice, firmato dalla CA.',
        'Non verificato dal vivo.'
    )

    $ca = Get-ShipyardClassicCa
    $show = Invoke-AzNative -Arguments @('iot', 'hub', 'certificate', 'show', '--hub-name', $hubName, '--resource-group', $resourceGroup, '--name', $caName, '--query', 'properties.isVerified', '--output', 'tsv') -Quiet
    if ($show.ExitCode -ne 0) {
        Invoke-Az iot hub certificate create --hub-name $hubName --resource-group $resourceGroup --name $caName --path $ca.CertificatePath
    }
    elseif ($show.Text.Trim() -eq 'true') {
        Write-Host "Il certificato '$caName' e' gia' verificato sull'hub." -ForegroundColor Green
        return
    }

    $etag = (Invoke-AzNative -Arguments @('iot', 'hub', 'certificate', 'show', '--hub-name', $hubName, '--resource-group', $resourceGroup, '--name', $caName, '--query', 'etag', '--output', 'tsv') -Quiet).Text.Trim()
    $code = (Invoke-AzNative -Arguments @('iot', 'hub', 'certificate', 'generate-verification-code', '--hub-name', $hubName, '--resource-group', $resourceGroup, '--name', $caName, '--etag', $etag, '--query', 'properties.verificationCode', '--output', 'tsv') -Quiet).Text.Trim()
    if ([string]::IsNullOrWhiteSpace($code)) { throw 'Codice di verifica non ricevuto dallo hub.' }
    $verificationPath = Join-Path $ca.Directory 'verification-certificate.pem'
    New-ShipyardVerificationCertificate -CaCertificatePath $ca.CertificatePath -CaKeyPath $ca.KeyPath -VerificationCode $code -OutputPath $verificationPath
    $etag = (Invoke-AzNative -Arguments @('iot', 'hub', 'certificate', 'show', '--hub-name', $hubName, '--resource-group', $resourceGroup, '--name', $caName, '--query', 'etag', '--output', 'tsv') -Quiet).Text.Trim()
    Invoke-Az iot hub certificate verify --hub-name $hubName --resource-group $resourceGroup --name $caName --path $verificationPath --etag $etag
}

function Invoke-Step14 {
    # Verifica generale in sola lettura (qualsiasi modalita'): nessun segreto in output.
    $resourceGroup = Get-ShipyardValue SHIPYARD_IOTHUB_RESOURCE_GROUP
    $hubName = Get-ShipyardValue SHIPYARD_IOTHUB_NAME
    $dpsName = Get-ShipyardValue SHIPYARD_DPS_NAME -Optional

    Invoke-Az iot hub show --name $hubName --resource-group $resourceGroup --query '{name:name,sku:sku.name,state:properties.state,host:properties.hostName,localAuth:properties.disableLocalAuth,provisioning:tags.provisioning}'
    if ([string]::IsNullOrWhiteSpace($dpsName)) {
        Write-Host 'Nessun DPS indicato: modalita'' "solo Hub".' -ForegroundColor Cyan
        return
    }
    Invoke-Az iot dps show --name $dpsName --resource-group $resourceGroup --query '{name:name,idScope:properties.idScope,linkedHubs:properties.iotHubs[].name}'
    Invoke-Az iot dps enrollment-group list --dps-name $dpsName --resource-group $resourceGroup --auth-type key --query '[].{id:enrollmentGroupId,attestation:attestation.type}' --output table
}

switch ($StepId) {
    # Un solo file conserva la sequenza senza perdere l'esecuzione per step.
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
    '11' { Invoke-Step11 }
    '12' { Invoke-Step12 }
    '13' { Invoke-Step13 }
    '14' { Invoke-Step14 }
    '15' { Invoke-Step15 }
}
