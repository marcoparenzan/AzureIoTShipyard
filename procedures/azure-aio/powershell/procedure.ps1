<#
.SYNOPSIS
    Installa e configura Azure IoT Operations da una VM Windows.
.DESCRIPTION
    Gli step 04 e 05 (login e provider in WSL) sono il preambolo di ogni operazione; il cluster
    Kubernetes e il collegamento ad Arc sono nella procedura Azure Kubernetes.
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('04', '05', '08', '09', '10', '11', '12', '13', '14', '15', '16')]
    [string]$StepId
)

$env:SHIPYARD_STEP_ID = $StepId
. (Join-Path $PSScriptRoot '..\..\_shared\powershell\Shipyard.Common.ps1')

function Invoke-Step04 { Connect-ShipyardWslAzure }

function Invoke-Step05 { Register-ShipyardWslProviders }

function Invoke-Step08 {
    # Prepara ADLS Gen2 per lo schema registry, inclusa la gerarchia namespace.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $name = Get-ShipyardValue SHIPYARD_AIO_STORAGE_ACCOUNT
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $region = Get-ShipyardValue SHIPYARD_REGION
    Invoke-WslAz -Distro $distro storage account create --name $name --resource-group $group --location $region --sku Standard_LRS --kind StorageV2 --hns true
}

function Invoke-Step09 {
    # Crea Key Vault; i segreti rimangono centralizzati e vengono sincronizzati.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $name = Get-ShipyardValue SHIPYARD_AIO_KEY_VAULT
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $region = Get-ShipyardValue SHIPYARD_REGION
    Invoke-WslAz -Distro $distro keyvault create --name $name --resource-group $group --location $region
}

function Invoke-Step10 {
    # Crea l'identità dedicata al secret sync e limita il suo ruolo al vault.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $identity = Get-ShipyardValue SHIPYARD_AIO_SECRETS_IDENTITY
    $vault = Get-ShipyardValue SHIPYARD_AIO_KEY_VAULT
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $region = Get-ShipyardValue SHIPYARD_REGION
    Invoke-WslAz -Distro $distro identity create --name $identity --resource-group $group --location $region
    $qGroup = ConvertTo-BashSingleQuoted $group; $qVault = ConvertTo-BashSingleQuoted $vault; $qIdentity = ConvertTo-BashSingleQuoted $identity
    $vaultId = Get-WslBashOutput -Distro $distro -Command "az keyvault show -g $qGroup -n $qVault --query id -o tsv"
    $principalId = Get-WslBashOutput -Distro $distro -Command "az identity show -g $qGroup -n $qIdentity --query principalId -o tsv"
    Invoke-WslAz -Distro $distro role assignment create --assignee $principalId --role Contributor --scope $vaultId
}

function Invoke-Step11 {
    # Crea la managed identity applicativa assegnata successivamente ad AIO.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $identity = Get-ShipyardValue SHIPYARD_AIO_OPS_IDENTITY
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $region = Get-ShipyardValue SHIPYARD_REGION
    Invoke-WslAz -Distro $distro identity create --name $identity --resource-group $group --location $region
}

function Invoke-Step12 {
    # Crea lo schema registry e lo collega allo storage preparato nello step 08.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $subscription = Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID
    $registry = Get-ShipyardValue SHIPYARD_AIO_SCHEMA_REGISTRY
    $storage = Get-ShipyardValue SHIPYARD_AIO_STORAGE_ACCOUNT
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $project = Get-ShipyardValue SHIPYARD_PROJECT_NAME
    Invoke-WslAz -Distro $distro extension add --upgrade --name azure-iot-ops
    $qGroup = ConvertTo-BashSingleQuoted $group; $qStorage = ConvertTo-BashSingleQuoted $storage
    $storageId = Get-WslBashOutput -Distro $distro -Command "az storage account show -g $qGroup -n $qStorage --query id -o tsv"
    Invoke-WslAz -Distro $distro iot ops schema registry create --subscription $subscription -g $group -n $registry --registry-namespace $project --sa-resource-id $storageId --sa-container schemaregistry
}

function Invoke-Step13 {
    # Inizializza le estensioni e i componenti base AIO sul cluster Arc-enabled.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $subscription = Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID
    $cluster = Get-ShipyardValue SHIPYARD_AIO_CLUSTER_NAME
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    Invoke-WslAz -Distro $distro iot ops init --subscription $subscription -g $group --cluster $cluster
}

function Invoke-Step14 {
    # Crea istanza e broker AIO e collega il namespace ADR selezionato.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $subscription = Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID
    $cluster = Get-ShipyardValue SHIPYARD_AIO_CLUSTER_NAME
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $registry = Get-ShipyardValue SHIPYARD_AIO_SCHEMA_REGISTRY
    $customLocation = Get-ShipyardValue SHIPYARD_AIO_CUSTOM_LOCATION
    $instance = Get-ShipyardValue SHIPYARD_AIO_INSTANCE_NAME
    $namespaceId = Get-ShipyardValue SHIPYARD_ADR_NAMESPACE_RESOURCE_ID
    $qGroup = ConvertTo-BashSingleQuoted $group; $qRegistry = ConvertTo-BashSingleQuoted $registry
    $registryId = Get-WslBashOutput -Distro $distro -Command "az resource show -g $qGroup -n $qRegistry --resource-type Microsoft.DeviceRegistry/schemaRegistries --query id -o tsv"
    Invoke-WslAz -Distro $distro iot ops create --subscription $subscription -g $group --cluster $cluster --custom-location $customLocation -n $instance --sr-resource-id $registryId --ns-resource-id $namespaceId --broker-frontend-replicas 1 --broker-frontend-workers 1 --broker-backend-part 1 --broker-backend-workers 1 --broker-backend-rf 2 --broker-mem-profile Low --feature opcua.mode=Stable
}

function Invoke-Step15 {
    # Configura la sincronizzazione Key Vault -> cluster con l'identità dedicata.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $instance = Get-ShipyardValue SHIPYARD_AIO_INSTANCE_NAME
    $vault = Get-ShipyardValue SHIPYARD_AIO_KEY_VAULT
    $identity = Get-ShipyardValue SHIPYARD_AIO_SECRETS_IDENTITY
    $qGroup = ConvertTo-BashSingleQuoted $group; $qVault = ConvertTo-BashSingleQuoted $vault; $qIdentity = ConvertTo-BashSingleQuoted $identity
    $vaultId = Get-WslBashOutput -Distro $distro -Command "az keyvault show -g $qGroup -n $qVault --query id -o tsv"
    $identityId = Get-WslBashOutput -Distro $distro -Command "az identity show -g $qGroup -n $qIdentity --query id -o tsv"
    Invoke-WslAz -Distro $distro iot ops secretsync enable -g $group -n $instance --kv-resource-id $vaultId --mi-user-assigned $identityId
}

function Invoke-Step16 {
    # Associa la managed identity applicativa all'istanza IoT Operations.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $instance = Get-ShipyardValue SHIPYARD_AIO_INSTANCE_NAME
    $identity = Get-ShipyardValue SHIPYARD_AIO_OPS_IDENTITY
    $qGroup = ConvertTo-BashSingleQuoted $group; $qIdentity = ConvertTo-BashSingleQuoted $identity
    $identityId = Get-WslBashOutput -Distro $distro -Command "az identity show -g $qGroup -n $qIdentity --query id -o tsv"
    Invoke-WslAz -Distro $distro iot ops identity assign -g $group -n $instance --mi-user-assigned $identityId
}

switch ($StepId) {
    # Il dispatcher mantiene ogni fase avviabile e ripetibile singolarmente.
    '04' { Invoke-Step04 }
    '05' { Invoke-Step05 }
    '08' { Invoke-Step08 }
    '09' { Invoke-Step09 }
    '10' { Invoke-Step10 }
    '11' { Invoke-Step11 }
    '12' { Invoke-Step12 }
    '13' { Invoke-Step13 }
    '14' { Invoke-Step14 }
    '15' { Invoke-Step15 }
    '16' { Invoke-Step16 }
}
