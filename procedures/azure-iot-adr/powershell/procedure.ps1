<#
.SYNOPSIS
    Implementazione PowerShell della procedura Azure IoT ADR.
.DESCRIPTION
    Ogni funzione corrisponde a uno step del manifest. Il dispatcher finale
    esegue soltanto lo StepId richiesto dalla console o dall'utente.
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('01', '02', '03', '04', '05', '06', '07')]
    [string]$StepId
)

$env:SHIPYARD_STEP_ID = $StepId
. (Join-Path $PSScriptRoot '..\..\_shared\powershell\Shipyard.Common.ps1')

function Invoke-Step01 {
    # Stabilisce il contesto, fissa la versione preview della CLI e registra ADR.
    $tenantId = Get-ShipyardValue SHIPYARD_TENANT_ID
    $subscriptionId = Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID
    Initialize-AzureContext -TenantId $tenantId -SubscriptionId $subscriptionId
    Ensure-AzCliExtension -Name azure-iot -RequiredVersion 1.0.0b2 -AllowPreview
    Register-AzureProviders -Providers @('Microsoft.DeviceRegistry')
}

function Invoke-Step02 {
    # La creazione del resource group è idempotente e applica i tag didattici.
    $subscriptionId = Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID
    $region = Get-ShipyardValue SHIPYARD_REGION
    $projectName = Get-ShipyardValue SHIPYARD_PROJECT_NAME
    $environment = Get-ShipyardEnvironmentName
    $resourceGroup = Get-ShipyardValue SHIPYARD_ADR_RESOURCE_GROUP

    Write-ShipyardGuide -Title 'Resource group' -Lines @(
        "Raggruppa nello stesso resource group le risorse della demo: $resourceGroup.",
        "La location del resource group e' metadato; le singole risorse useranno la regione $region.",
        "Il tag projectName=$projectName aiuta ricerca, cost management e pulizia del laboratorio."
    )

    # Seleziona il resource group esistente oppure lo crea se manca; lo registra nell'inventario del progetto.
    Initialize-ShipyardResourceGroup -Name $resourceGroup -Location $region
}

function Invoke-Step03 {
    # Usa ARM REST per controllare esplicitamente API version, content type e
    # managed identity, evitando differenze fra release dell'estensione.
    $subscriptionId = Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID
    $region = Get-ShipyardValue SHIPYARD_REGION
    $resourceGroup = Get-ShipyardValue SHIPYARD_ADR_RESOURCE_GROUP
    $namespaceName = Get-ShipyardValue SHIPYARD_ADR_NAMESPACE_NAME
    $tagTable = ConvertTo-ShipyardTagTable (Get-ShipyardTags (Get-ShipyardValue SHIPYARD_PROJECT_NAME) (Get-ShipyardEnvironmentName) $region 'adr')

    Write-ShipyardGuide -Title 'Namespace Azure Device Registry' -Lines @(
        "Il namespace '$namespaceName' e' il confine logico e di sicurezza per device e asset.",
        "La managed identity di sistema consente al namespace di accedere ai servizi collegati senza credenziali salvate.",
        "Regola: namespace, DPS e IoT Hub del flusso preview devono usare la stessa regione ($region)."
    )

    Ensure-AzCliExtension -Name azure-iot -RequiredVersion 1.0.0b2 -AllowPreview
    Assert-AzureDeviceRegistryIotHubPreview -Region $region
    $escapedGroup = [uri]::EscapeDataString($resourceGroup)
    $escapedNamespace = [uri]::EscapeDataString($namespaceName)
    $namespaceUrl = "https://management.azure.com/subscriptions/$subscriptionId/resourceGroups/$escapedGroup/providers/Microsoft.DeviceRegistry/namespaces/$escapedNamespace`?api-version=2026-11-01"
    $existing = Invoke-AzNative -Arguments @('rest', '--method', 'get', '--url', $namespaceUrl) -Quiet
    if ($existing.ExitCode -ne 0) {
        $body = @{
            location = $region
            tags = $tagTable
            identity = @{ type = 'SystemAssigned' }
            properties = @{ outboundIdentity = @{ type = 'SystemAssigned' } }
        } | ConvertTo-Json -Depth 10 -Compress
        $bodyFile = Join-Path ([IO.Path]::GetTempPath()) ("azure-iot-shipyard-namespace-$([guid]::NewGuid().ToString('N')).json")
        try {
            [IO.File]::WriteAllText($bodyFile, $body, [Text.UTF8Encoding]::new($false))
            Invoke-Az rest --method put --url $namespaceUrl --headers 'Content-Type=application/json' --body "@$bodyFile"
        }
        finally {
            if ([IO.File]::Exists($bodyFile)) { [IO.File]::Delete($bodyFile) }
        }
    }
    else {
        Write-Host "Namespace $namespaceName gia esistente: nessuna sostituzione." -ForegroundColor Green
    }
    $state = $null
    for ($attempt = 1; $attempt -le 30; $attempt++) {
        $status = Invoke-AzNative -Arguments @(
            'rest', '--method', 'get', '--url', $namespaceUrl,
            '--query', 'properties.provisioningState', '--output', 'tsv'
        ) -Quiet
        if ($status.ExitCode -eq 0) { $state = $status.Text.Trim() }
        if ($state -eq 'Succeeded') { break }
        if ($state -eq 'Failed') { throw "Provisioning del namespace $namespaceName fallito." }
        Write-Host "Provisioning namespace: $state (tentativo $attempt/30)..." -ForegroundColor DarkGray
        Start-Sleep -Seconds 10
    }
    if ($state -ne 'Succeeded') { throw "Timeout durante il provisioning del namespace $namespaceName (stato: $state)." }
    $namespaceId = (Invoke-AzNative -Arguments @('rest', '--method', 'get', '--url', $namespaceUrl, '--query', 'id', '--output', 'tsv') -Quiet).Text.Trim()
    Write-Host $namespaceId
    Write-ShipyardResource -Kind azureAdrNamespace -Value $namespaceName -Label $namespaceName -ResourceGroup $resourceGroup -Type 'Microsoft.DeviceRegistry/namespaces' -Location $region
    Write-ShipyardResource -Kind azureAdrNamespaceId -Value $namespaceId -Label $namespaceName -ResourceGroup $resourceGroup -Type 'Microsoft.DeviceRegistry/namespaces' -Location $region
}

function Invoke-Step04 {
    # Costruisce una PKI a due livelli e valida i tipi esistenti prima di
    # riutilizzare risorse, evitando rotazioni accidentali durante una demo.
    $region = Get-ShipyardValue SHIPYARD_REGION
    $resourceGroup = Get-ShipyardValue SHIPYARD_ADR_RESOURCE_GROUP
    $namespaceName = Get-ShipyardValue SHIPYARD_ADR_NAMESPACE_NAME
    $rootCaName = Get-ShipyardValue SHIPYARD_ADR_ROOT_CA_NAME
    $issuingCaName = Get-ShipyardValue SHIPYARD_ADR_ISSUING_CA_NAME
    $policyName = Get-ShipyardValue SHIPYARD_ADR_POLICY_NAME
    $validityDays = Get-ShipyardValue SHIPYARD_ADR_CERT_VALIDITY_DAYS

    Write-ShipyardGuide -Title 'Gerarchia PKI ADR' -Lines @(
        "Root CA: '$rootCaName' (tipo Root, vertice della catena di trust).",
        "Issuing CA: '$issuingCaName' (tipo ICA, emette i certificati dei device).",
        "Regola: Root CA e Issuing CA devono avere nomi diversi.",
        "Convenzione consigliata: <ca> per la Root e <ca>-ica per la Issuing CA.",
        "La policy '$policyName' usera' la ICA e rilascera' certificati validi $validityDays giorni."
    )

    if ([string]::Equals($rootCaName, $issuingCaName, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Root CA e Issuing CA devono avere nomi distinti. Usare, per esempio, '$rootCaName-ica' come issuingCaName."
    }

    $root = Invoke-AzNative -Arguments @(
        'iot', 'adr', 'ns', 'ca', 'show', '--name', $rootCaName, '--namespace', $namespaceName,
        '--resource-group', $resourceGroup, '--query', 'properties.certificateAuthorityType', '--output', 'tsv', '--only-show-errors'
    ) -Quiet
    if ($root.ExitCode -ne 0) {
        Invoke-Az iot adr ns ca create --name $rootCaName --namespace $namespaceName --resource-group $resourceGroup --location $region --type Root
    }
    elseif ($root.Text.Trim() -ne 'Root') {
        throw "La CA '$rootCaName' esiste ma ha tipo '$($root.Text.Trim())'; per rootCaName e' richiesto il tipo Root."
    }
    else { Write-Host "Root CA $rootCaName gia esistente e verificata." -ForegroundColor Green }

    $issuing = Invoke-AzNative -Arguments @(
        'iot', 'adr', 'ns', 'ca', 'show', '--name', $issuingCaName, '--namespace', $namespaceName,
        '--resource-group', $resourceGroup, '--query', 'properties.certificateAuthorityType', '--output', 'tsv', '--only-show-errors'
    ) -Quiet
    if ($issuing.ExitCode -ne 0) {
        Invoke-Az iot adr ns ca create --name $issuingCaName --namespace $namespaceName --resource-group $resourceGroup --location $region --type ICA --issuer-type Microsoft --issuer-ca-name $rootCaName
    }
    elseif ($issuing.Text.Trim() -ne 'ICA') {
        throw "La CA '$issuingCaName' esiste ma ha tipo '$($issuing.Text.Trim())'; per issuingCaName e' richiesto il tipo ICA."
    }
    else { Write-Host "Issuing CA $issuingCaName gia esistente e verificata." -ForegroundColor Green }

    $policy = Invoke-AzNative -Arguments @(
        'iot', 'adr', 'ns', 'ca', 'policy', 'show', '--name', $policyName, '--ca-name', $issuingCaName,
        '--namespace', $namespaceName, '--resource-group', $resourceGroup
    ) -Quiet
    if ($policy.ExitCode -ne 0) {
        Invoke-Az iot adr ns ca policy create --name $policyName --ca-name $issuingCaName --namespace $namespaceName --resource-group $resourceGroup --location $region --validity-days $validityDays
    }
    else { Write-Host "Certificate policy $policyName gia esistente." -ForegroundColor Green }
}

function Invoke-Step05 {
    # Verifica finale in sola lettura di namespace, CA e certificate policy.
    $subscriptionId = Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID
    $resourceGroup = Get-ShipyardValue SHIPYARD_ADR_RESOURCE_GROUP
    $namespaceName = Get-ShipyardValue SHIPYARD_ADR_NAMESPACE_NAME
    $rootCaName = Get-ShipyardValue SHIPYARD_ADR_ROOT_CA_NAME
    $issuingCaName = Get-ShipyardValue SHIPYARD_ADR_ISSUING_CA_NAME
    $policyName = Get-ShipyardValue SHIPYARD_ADR_POLICY_NAME
    $escapedGroup = [uri]::EscapeDataString($resourceGroup)
    $escapedNamespace = [uri]::EscapeDataString($namespaceName)
    $namespaceUrl = "https://management.azure.com/subscriptions/$subscriptionId/resourceGroups/$escapedGroup/providers/Microsoft.DeviceRegistry/namespaces/$escapedNamespace`?api-version=2026-11-01"
    Invoke-Az rest --method get --url $namespaceUrl
    Invoke-Az iot adr ns ca show --name $rootCaName --namespace $namespaceName --resource-group $resourceGroup
    Invoke-Az iot adr ns ca show --name $issuingCaName --namespace $namespaceName --resource-group $resourceGroup
    Invoke-Az iot adr ns ca policy show --name $policyName --ca-name $issuingCaName --namespace $namespaceName --resource-group $resourceGroup
}

function Set-ShipyardAdrResourceTags {
    # Tag del progetto (project/module/environment/region) aggiunti a una risorsa ADR, anche gia' esistente: la deduzione dai tag
    # dell'app (es. l'operazione AIO, anche in un'altra regione) trova le risorse solo dal tag project. Incrementale: altri tag restano.
    param([Parameter(Mandatory)][string]$Id, [Parameter(Mandatory)][string]$Module, [Parameter(Mandatory)][string]$Region)
    $tags = Get-ShipyardTags (Get-ShipyardValue SHIPYARD_PROJECT_NAME) (Get-ShipyardEnvironmentName) $Region $Module
    $result = Invoke-AzNative -Arguments (@('resource', 'tag', '--ids', $Id, '--is-incremental', '--output', 'none', '--tags') + $tags) -Quiet
    if ($result.ExitCode -ne 0) { throw "Impossibile applicare i tag a ${Id}: $($result.Text)" }
    Write-Host "Tag del progetto applicati: $($tags -join ' ')" -ForegroundColor Green
}

function Invoke-Step06 {
    # Storage ADLS Gen2 (hierarchical namespace) per lo schema registry, nello stesso resource group del namespace ADR.
    $name = Get-ShipyardValue SHIPYARD_ADR_STORAGE_ACCOUNT
    $resourceGroup = Get-ShipyardValue SHIPYARD_ADR_RESOURCE_GROUP
    $region = Get-ShipyardValue SHIPYARD_REGION
    $existing = Invoke-AzNative -Arguments @('storage', 'account', 'show', '--name', $name, '--resource-group', $resourceGroup, '--query', 'id', '--output', 'tsv') -Quiet
    if ($existing.ExitCode -eq 0) {
        Write-Host "Storage account $name esiste gia' nel resource group ${resourceGroup}." -ForegroundColor Green
    }
    else { Invoke-Az storage account create --name $name --resource-group $resourceGroup --location $region --sku Standard_LRS --kind StorageV2 --hns true }
    $id = (Invoke-AzNative -Arguments @('storage', 'account', 'show', '--name', $name, '--resource-group', $resourceGroup, '--query', 'id', '--output', 'tsv') -Quiet).Text.Trim()
    Set-ShipyardAdrResourceTags -Id $id -Module 'st' -Region $region
}

function Invoke-Step07 {
    # Schema registry nel resource group ADR, collegato allo storage dello step 06. Il comando sta nell'estensione azure-iot-ops.
    $subscriptionId = Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID
    $resourceGroup = Get-ShipyardValue SHIPYARD_ADR_RESOURCE_GROUP
    $registry = Get-ShipyardValue SHIPYARD_ADR_SCHEMA_REGISTRY
    $storage = Get-ShipyardValue SHIPYARD_ADR_STORAGE_ACCOUNT
    $project = Get-ShipyardValue SHIPYARD_PROJECT_NAME

    # L'estensione dipende da pacchetti senza wheel per il Python a 32 bit della CLI x86: meglio un messaggio chiaro prima di arrivarci.
    $azPath = (Get-Command az -ErrorAction SilentlyContinue).Source
    if ($azPath -and $azPath -like '*Program Files (x86)*' -and [Environment]::Is64BitOperatingSystem) {
        throw "Azure CLI installata e' la versione a 32 bit ($azPath): l'estensione azure-iot-ops non si installa. Sostituirla con quella a 64 bit: winget uninstall --id Microsoft.AzureCLI -e; winget install --id Microsoft.AzureCLI -e --architecture x64. Poi riaprire l'applicazione."
    }
    Invoke-Az extension add --upgrade --name azure-iot-ops --yes

    $existing = Invoke-AzNative -Arguments @('resource', 'show', '-g', $resourceGroup, '-n', $registry, '--resource-type', 'Microsoft.DeviceRegistry/schemaRegistries', '--query', 'id', '--output', 'tsv') -Quiet
    if ($existing.ExitCode -eq 0) {
        Write-Host "Schema registry $registry esiste gia' nel resource group ${resourceGroup}: aggiorno solo i tag." -ForegroundColor Green
        Set-ShipyardAdrResourceTags -Id $existing.Text.Trim() -Module 'sr' -Region (Get-ShipyardValue SHIPYARD_REGION)
        Write-ShipyardResource -Kind azureAdrSchemaRegistry -Value $registry -Label $registry -ResourceGroup $resourceGroup -Type 'Microsoft.DeviceRegistry/schemaRegistries' -Location (Get-ShipyardValue SHIPYARD_REGION)
        return
    }
    $storageId = (Invoke-AzNative -Arguments @('storage', 'account', 'show', '-g', $resourceGroup, '-n', $storage, '--query', 'id', '--output', 'tsv') -Quiet).Text.Trim()
    if ([string]::IsNullOrWhiteSpace($storageId)) { throw "Storage account $storage non trovato nel resource group ${resourceGroup}: eseguire prima lo step 06." }
    Invoke-Az iot ops schema registry create --subscription $subscriptionId -g $resourceGroup -n $registry --registry-namespace $project --sa-resource-id $storageId --sa-container schemaregistry
    $registryId = (Invoke-AzNative -Arguments @('resource', 'show', '-g', $resourceGroup, '-n', $registry, '--resource-type', 'Microsoft.DeviceRegistry/schemaRegistries', '--query', 'id', '--output', 'tsv') -Quiet).Text.Trim()
    Set-ShipyardAdrResourceTags -Id $registryId -Module 'sr' -Region (Get-ShipyardValue SHIPYARD_REGION)
    Write-ShipyardResource -Kind azureAdrSchemaRegistry -Value $registry -Label $registry -ResourceGroup $resourceGroup -Type 'Microsoft.DeviceRegistry/schemaRegistries' -Location (Get-ShipyardValue SHIPYARD_REGION)
}

switch ($StepId) {
    # Dispatcher esplicito: ValidateSet impedisce step non dichiarati.
    '01' { Invoke-Step01 }
    '02' { Invoke-Step02 }
    '03' { Invoke-Step03 }
    '04' { Invoke-Step04 }
    '05' { Invoke-Step05 }
    '06' { Invoke-Step06 }
    '07' { Invoke-Step07 }
}
