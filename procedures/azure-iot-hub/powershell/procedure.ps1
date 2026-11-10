<#
.SYNOPSIS
    Implementazione PowerShell di DPS e IoT Hub integrati con ADR.
.DESCRIPTION
    Gli step rispettano l'ordine DPS -> link ADR -> Hub -> link ADR -> enrollment.
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('01', '02', '03', '04', '05', '06', '07', '08')]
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

    # Attestation con certificato X.509: DPS valida il certificato di bootstrap del
    # device contro la CA di bootstrap locale (creata una sola volta per progetto).
    # '--auth-type key' qui riguarda solo l'accesso data-plane del comando, non l'attestation.
    $bootstrapCa = Get-ShipyardBootstrapCa
    if ($bootstrapCa.Created) { Write-Host "Creata la CA di bootstrap: $($bootstrapCa.CertificatePath)" -ForegroundColor Green }
    else { Write-Host "Uso la CA di bootstrap esistente: $($bootstrapCa.CertificatePath)" -ForegroundColor Cyan }
    Write-Host 'Proteggere bootstrap-ca-private-key.pem: firma i certificati con cui i device si presentano a DPS.' -ForegroundColor Yellow

    # 'create' non sovrascrive (409202): un gruppo esistente si riconosce dal tipo di attestation.
    # Con attestation X.509 lo step e' gia' soddisfatto; con la chiave simmetrica va eliminato dall'utente.
    $existingGroup = Invoke-AzNative -Arguments @(
        'iot', 'dps', 'enrollment-group', 'show', '--dps-name', $dpsName, '--resource-group', $resourceGroup,
        '--enrollment-id', $enrollmentId, '--auth-type', 'key', '--query', 'attestation.type', '--output', 'tsv'
    ) -Quiet
    if ($existingGroup.ExitCode -eq 0 -and -not [string]::IsNullOrWhiteSpace($existingGroup.Text)) {
        $attestationType = $existingGroup.Text.Trim()
        if ($attestationType -match 'x509') {
            Write-Host "L'enrollment group '$enrollmentId' esiste gia' con attestation X.509: niente da creare." -ForegroundColor Green
            return
        }
        throw "L'enrollment group '$enrollmentId' esiste gia' con attestation '$attestationType' (non X.509) e non puo' essere sovrascritto. Eliminarlo e rieseguire lo step: az iot dps enrollment-group delete --dps-name $dpsName --resource-group $resourceGroup --enrollment-id $enrollmentId --auth-type key. I device registrati con la chiave simmetrica andranno registrati di nuovo."
    }

    Invoke-Az iot dps enrollment-group create --dps-name $dpsName --resource-group $resourceGroup --enrollment-id $enrollmentId --auth-type key --certificate-path $bootstrapCa.CertificatePath --allocation-policy hashed --adr-namespace $namespaceName --adr-ca-name $issuingCaName --adr-cert-policy-name $policyName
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
}
