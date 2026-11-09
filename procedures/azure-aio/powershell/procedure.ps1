<#
.SYNOPSIS
    Installa e configura Azure IoT Operations da una VM Windows.
.DESCRIPTION
    Tutti gli step (01 accesso, 09-11 risorse di supporto, 13-16 istanza) usano az di Windows e non richiedono WSL: il resource group,
    il cluster e la risorsa Arc/AIO devono gia' esistere (procedura Azure Kubernetes).
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('01', '09', '10', '11', '13', '14', '15', '16')]
    [string]$StepId
)

$env:SHIPYARD_STEP_ID = $StepId
. (Join-Path $PSScriptRoot '..\..\_shared\powershell\Shipyard.Common.ps1')

function Get-AzTsv {
    # Lettura silenziosa con az di Windows: restituisce il valore o fallisce con il testo dell'errore.
    param([Parameter(Mandatory)][string[]]$Arguments)
    $result = Invoke-AzNative -Arguments ($Arguments + @('--output', 'tsv')) -Quiet
    if ($result.ExitCode -ne 0) { throw "Azure CLI ha restituito exit code $($result.ExitCode): $($result.Text)" }
    return $result.Text.Trim()
}

function Invoke-Step01 {
    # Operazione "risorse di supporto": az di Windows, nessun WSL. Il resource group AIO viene creato dagli step 09-11 se manca.
    Initialize-AzureContext -TenantId (Get-ShipyardValue SHIPYARD_TENANT_ID) -SubscriptionId (Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID)
    Register-AzureProviders -Providers @('Microsoft.ExtendedLocation','Microsoft.Kubernetes','Microsoft.KubernetesConfiguration','Microsoft.IoTOperations','Microsoft.DeviceRegistry','Microsoft.SecretSyncController')
    # L'estensione dipende da pacchetti (cryptography, ecc.) che non hanno wheel per il Python a 32 bit della CLI x86: pip prova a compilarli
    # da sorgente e fallisce con 'Cannot import maturin'. Meglio un messaggio chiaro prima di arrivarci.
    $azPath = (Get-Command az -ErrorAction SilentlyContinue).Source
    if ($azPath -and $azPath -like '*Program Files (x86)*' -and [Environment]::Is64BitOperatingSystem) {
        throw "Azure CLI installata e' la versione a 32 bit ($azPath): l'estensione azure-iot-ops non si installa. Sostituirla con quella a 64 bit: winget uninstall --id Microsoft.AzureCLI -e; winget install --id Microsoft.AzureCLI -e --architecture x64. Poi riaprire l'applicazione."
    }
    Invoke-Az extension add --upgrade --name azure-iot-ops --yes
}

function Invoke-Step09 {
    # Crea Key Vault; i segreti rimangono centralizzati e vengono sincronizzati.
    $name = Get-ShipyardValue SHIPYARD_AIO_KEY_VAULT
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $region = Get-ShipyardValue SHIPYARD_REGION
    # Il resource group AIO puo' essere nuovo (es. regione diversa da ADR): si crea se manca, con i tag del progetto e il codice AIO.
    Initialize-ShipyardResourceGroup -Name $group -Location $region -Code (Get-ShipyardValue SHIPYARD_AIO_CODE -Optional)
    # 'az keyvault create' fallisce se il vault esiste gia' ('already exists'): per poter ripetere lo step si controlla prima.
    $existing = Invoke-AzNative -Arguments @('keyvault', 'show', '--name', $name, '--resource-group', $group, '--query', 'id', '--output', 'tsv') -Quiet
    if ($existing.ExitCode -eq 0) {
        Write-Host "Key Vault $name esiste gia' nel resource group ${group}: nessuna azione." -ForegroundColor Green
        return
    }
    Invoke-Az keyvault create --name $name --resource-group $group --location $region
}

function Invoke-Step10 {
    # Crea l'identita' dedicata al secret sync e limita il suo ruolo al vault.
    $identity = Get-ShipyardValue SHIPYARD_AIO_SECRETS_IDENTITY
    $vault = Get-ShipyardValue SHIPYARD_AIO_KEY_VAULT
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $region = Get-ShipyardValue SHIPYARD_REGION
    # Il resource group AIO puo' essere nuovo (es. regione diversa da ADR): si crea se manca, con i tag del progetto e il codice AIO.
    Initialize-ShipyardResourceGroup -Name $group -Location $region -Code (Get-ShipyardValue SHIPYARD_AIO_CODE -Optional)
    Invoke-Az identity create --name $identity --resource-group $group --location $region
    $vaultId = Get-AzTsv @('keyvault', 'show', '-g', $group, '-n', $vault, '--query', 'id')
    $principalId = Get-AzTsv @('identity', 'show', '-g', $group, '-n', $identity, '--query', 'principalId')
    # Una managed identity appena creata non e' subito visibile in Graph: con --assignee az la cerca li' e fallisce
    # ('Cannot find user or service principal in graph database'). Object id + tipo di principal saltano la ricerca.
    Invoke-Az role assignment create --assignee-object-id $principalId --assignee-principal-type ServicePrincipal --role Contributor --scope $vaultId
}

function Invoke-Step11 {
    # Crea la managed identity applicativa assegnata successivamente ad AIO.
    $identity = Get-ShipyardValue SHIPYARD_AIO_OPS_IDENTITY
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $region = Get-ShipyardValue SHIPYARD_REGION
    # Il resource group AIO puo' essere nuovo (es. regione diversa da ADR): si crea se manca, con i tag del progetto e il codice AIO.
    Initialize-ShipyardResourceGroup -Name $group -Location $region -Code (Get-ShipyardValue SHIPYARD_AIO_CODE -Optional)
    Invoke-Az identity create --name $identity --resource-group $group --location $region
}

function Wait-ShipyardArcConnected {
    # 'az iot ops init/create' su un cluster Arc non connesso crolla con KeyError: 'connectivityStatus'. Succede quando la distribuzione
    # WSL che ospita k3s e' spenta: se c'e' l'attivita' keep-alive di Shipyard ferma la si avvia, poi si attende che Azure veda il cluster.
    param([Parameter(Mandatory)][string]$Group, [Parameter(Mandatory)][string]$Cluster, [int]$TimeoutSeconds = 300)
    $readStatus = {
        $r = Invoke-AzNative -Arguments @('resource', 'show', '-g', $Group, '-n', $Cluster, '--resource-type', 'Microsoft.Kubernetes/connectedClusters', '--query', 'properties.connectivityStatus', '--output', 'tsv') -Quiet
        if ($r.ExitCode -eq 0) { $r.Text.Trim() } else { '' }
    }
    $status = & $readStatus
    if ($status -eq 'Connected') { Write-Host "Cluster Arc $Cluster connesso." -ForegroundColor Green; return }
    Write-Host "Cluster Arc $Cluster non connesso (stato: '$status')." -ForegroundColor Yellow
    foreach ($task in @(Get-ScheduledTask -TaskName 'AzureIoTShipyard-WslKeepAlive-*' -ErrorAction SilentlyContinue)) {
        if ($task.State -ne 'Running') { Write-Host "Avvio l'attivita' $($task.TaskName) (distribuzione WSL spenta)." -ForegroundColor Cyan; Start-ScheduledTask -TaskName $task.TaskName }
    }
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 20
        $status = & $readStatus
        Write-Host "  stato Arc: '$status' - $(Get-ShipyardClusterProgress)" -ForegroundColor DarkGray
        if ($status -eq 'Connected') { Write-Host "Cluster Arc $Cluster connesso." -ForegroundColor Green; return }
    }
    throw "Il cluster Arc $Cluster non risulta connesso ad Azure dopo $TimeoutSeconds s. Verificare che la distribuzione WSL sia accesa (wsl -l -v) e che i pod in 'azure-arc' siano Running, poi rieseguire lo step."
}

function Clear-ShipyardStaleCustomLocationBinding {
    # Un deploy precedente lascia sul namespace del cluster l'annotazione customLocationId: se quella custom location non esiste piu'
    # (resource group cancellato, es. cluster ricollegato in un'altra regione) 'az iot ops create' fallisce con NamespaceInUseError.
    # Si rimuove l'annotazione solo se la custom location indicata non esiste in Azure; una custom location esistente non si tocca.
    param([string]$Namespace = 'azure-iot-operations')
    $bound = try { (& kubectl get namespace $Namespace -o 'jsonpath={.metadata.annotations.customLocationId}' 2>$null | Out-String).Trim() } catch { '' }
    if (-not $bound) { return }
    $check = Invoke-AzNative -Arguments @('resource', 'show', '--ids', $bound, '--query', 'id', '--output', 'tsv') -Quiet
    if ($check.ExitCode -eq 0) { Write-Host "Il namespace $Namespace e' associato alla custom location esistente $bound." -ForegroundColor Yellow; return }
    Write-Host "Il namespace $Namespace e' ancora associato alla custom location $bound, che non esiste piu': rimuovo l'associazione." -ForegroundColor Cyan
    & kubectl annotate namespace $Namespace 'customLocationId-' 'customLocationTenantId-' 'hostType-'
    if ($LASTEXITCODE -ne 0) { throw "Impossibile rimuovere l'annotazione customLocationId dal namespace $Namespace." }
}

function Assert-ShipyardArcClusterRegion {
    # L'estensione AIO va nella regione del cluster Arc: si controlla quella reale del cluster, non la regione del progetto.
    param([Parameter(Mandatory)][string]$Group, [Parameter(Mandatory)][string]$Cluster)
    $location = Get-AzTsv @('resource', 'show', '-g', $Group, '-n', $Cluster, '--resource-type', 'Microsoft.Kubernetes/connectedClusters', '--query', 'location')
    Assert-ShipyardAioRegion -Region $location
}

function Invoke-Step13 {
    # Inizializza le estensioni e i componenti base AIO sul cluster Arc-enabled (esistente). Serve l'accesso al cluster dal kubeconfig di Windows.
    $subscription = Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID
    $cluster = Get-ShipyardValue SHIPYARD_AIO_CLUSTER_NAME
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    # --no-progress: con l'output rediretto l'indicatore di avanzamento (rich) scrive simboli Unicode che la codepage cp1252 non sa codificare
    # e az crolla con UnicodeEncodeError a fine comando. az parte con python -I, quindi PYTHONUTF8 non ha effetto.
    Assert-ShipyardArcClusterRegion -Group $group -Cluster $cluster
    Wait-ShipyardArcConnected -Group $group -Cluster $cluster
    # --health-checks-max 0: il controllo di az legge Resource Health, che resta 'Unavailable' anche decine di minuti dopo che il cluster
    # si e' riconnesso (es. dopo una WSL spenta). Lo stato reale (connectivityStatus = Connected) lo ha appena verificato Wait-ShipyardArcConnected.
    Invoke-AzWithClusterProgress -Arguments @('iot', 'ops', 'init', '--subscription', $subscription, '-g', $group, '--cluster', $cluster, '--no-progress', '--health-checks-max', '0')
}

function Invoke-Step14 {
    # Crea istanza e broker AIO e collega il namespace ADR selezionato.
    $subscription = Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID
    $cluster = Get-ShipyardValue SHIPYARD_AIO_CLUSTER_NAME
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $registry = Get-ShipyardValue SHIPYARD_ADR_SCHEMA_REGISTRY
    $customLocation = Get-ShipyardValue SHIPYARD_AIO_CUSTOM_LOCATION
    $instance = Get-ShipyardValue SHIPYARD_AIO_INSTANCE_NAME
    $namespaceId = Get-ShipyardValue SHIPYARD_ADR_NAMESPACE_RESOURCE_ID
    # Lo schema registry e' creato dalla procedura Azure IoT ADR, nello stesso resource group del namespace ADR.
    $registryId = Get-AzTsv @('resource', 'show', '-g', (Get-ShipyardValue SHIPYARD_ADR_RESOURCE_GROUP), '-n', $registry, '--resource-type', 'Microsoft.DeviceRegistry/schemaRegistries', '--query', 'id')
    Assert-ShipyardArcClusterRegion -Group $group -Cluster $cluster
    Wait-ShipyardArcConnected -Group $group -Cluster $cluster
    # --health-checks-max 0: il controllo di az legge Resource Health, che resta 'Unavailable' anche decine di minuti dopo che il cluster
    # si e' riconnesso (es. dopo una WSL spenta). Lo stato reale (connectivityStatus = Connected) lo ha appena verificato Wait-ShipyardArcConnected.
    Clear-ShipyardStaleCustomLocationBinding
    Invoke-AzWithClusterProgress -Arguments @('iot', 'ops', 'create', '--subscription', $subscription, '-g', $group, '--cluster', $cluster, '--custom-location', $customLocation, '-n', $instance, '--sr-resource-id', $registryId, '--ns-resource-id', $namespaceId, '--broker-frontend-replicas', '1', '--broker-frontend-workers', '1', '--broker-backend-part', '1', '--broker-backend-workers', '1', '--broker-backend-rf', '2', '--broker-mem-profile', 'Low', '--feature', 'opcua.mode=Stable', '--no-progress', '--health-checks-max', '0')
}

function Invoke-Step15 {
    # Configura la sincronizzazione Key Vault -> cluster con l'identita' dedicata.
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $instance = Get-ShipyardValue SHIPYARD_AIO_INSTANCE_NAME
    $vault = Get-ShipyardValue SHIPYARD_AIO_KEY_VAULT
    $identity = Get-ShipyardValue SHIPYARD_AIO_SECRETS_IDENTITY
    $vaultId = Get-AzTsv @('keyvault', 'show', '-g', $group, '-n', $vault, '--query', 'id')
    $identityId = Get-AzTsv @('identity', 'show', '-g', $group, '-n', $identity, '--query', 'id')
    Invoke-Az iot ops secretsync enable -g $group -n $instance --kv-resource-id $vaultId --mi-user-assigned $identityId
}

function Invoke-Step16 {
    # Associa la managed identity applicativa all'istanza IoT Operations.
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $instance = Get-ShipyardValue SHIPYARD_AIO_INSTANCE_NAME
    $identity = Get-ShipyardValue SHIPYARD_AIO_OPS_IDENTITY
    $identityId = Get-AzTsv @('identity', 'show', '-g', $group, '-n', $identity, '--query', 'id')
    Invoke-Az iot ops identity assign -g $group -n $instance --mi-user-assigned $identityId
}
switch ($StepId) {
    # Il dispatcher mantiene ogni fase avviabile e ripetibile singolarmente.
    '01' { Invoke-Step01 }
    '09' { Invoke-Step09 }
    '10' { Invoke-Step10 }
    '11' { Invoke-Step11 }
    '13' { Invoke-Step13 }
    '14' { Invoke-Step14 }
    '15' { Invoke-Step15 }
    '16' { Invoke-Step16 }
}
