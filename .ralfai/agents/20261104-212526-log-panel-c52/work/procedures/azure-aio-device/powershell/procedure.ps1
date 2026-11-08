<#
.SYNOPSIS
    Gestisce device namespaced ed endpoint inbound di Azure IoT Operations.
.DESCRIPTION
    La procedura usa Azure CLI e mantiene login, letture e mutazioni in step
    distinti per rendere evidente il ciclo di vita del device durante una demo.
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('00', '01', '02', '03', '04', '05', '06', '07')]
    [string]$StepId
)

$env:SHIPYARD_STEP_ID = $StepId
. (Join-Path $PSScriptRoot '..\..\_shared\powershell\Shipyard.Common.ps1')

function Invoke-Step00 {
    # Stabilisce tenant e subscription prima di qualsiasi operazione namespaced.
    $tenantId = Get-ShipyardValue SHIPYARD_TENANT_ID
    $subscriptionId = Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID
    Initialize-AzureContext -TenantId $tenantId -SubscriptionId $subscriptionId
}

function Invoke-Step01 {
    # Elenca i device ADR/AIO disponibili nel namespace selezionato.
    $resourceGroup = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $instanceName = Get-ShipyardValue SHIPYARD_AIO_INSTANCE_NAME
    Invoke-Az iot ops ns device query --instance $instanceName --resource-group $resourceGroup -o table
}

function Invoke-Step02 {
    # Crea il device e lo associa all'istanza IoT Operations richiesta.
    $resourceGroup = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $instanceName = Get-ShipyardValue SHIPYARD_AIO_INSTANCE_NAME
    $deviceName = Get-ShipyardValue SHIPYARD_AIO_DEVICE_NAME
    $manufacturer = Get-ShipyardValue SHIPYARD_AIO_DEVICE_MANUFACTURER -Optional
    $model = Get-ShipyardValue SHIPYARD_AIO_DEVICE_MODEL -Optional
    $arguments = @('iot','ops','ns','device','create','--name',$deviceName,'--instance',$instanceName,'--resource-group',$resourceGroup)
    if ($manufacturer) { $arguments += @('--manufacturer', $manufacturer) }
    if ($model) { $arguments += @('--model', $model) }
    Invoke-Az @arguments
}

function Invoke-Step03 {
    # Mostra configurazione ed endpoint correnti per una verifica non mutante.
    $resourceGroup = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $instanceName = Get-ShipyardValue SHIPYARD_AIO_INSTANCE_NAME
    $deviceName = Get-ShipyardValue SHIPYARD_AIO_DEVICE_NAME
    Invoke-Az iot ops ns device show --name $deviceName --instance $instanceName --resource-group $resourceGroup
    Invoke-Az iot ops ns device endpoint list --device $deviceName --instance $instanceName --resource-group $resourceGroup
}

function Invoke-Step04 {
    # Aggiunge l'endpoint OPC UA inbound usando i parametri dichiarati nel manifest.
    $resourceGroup = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $instanceName = Get-ShipyardValue SHIPYARD_AIO_INSTANCE_NAME
    $deviceName = Get-ShipyardValue SHIPYARD_AIO_DEVICE_NAME
    $endpointName = Get-ShipyardValue SHIPYARD_AIO_ENDPOINT_NAME
    $address = Get-ShipyardValue SHIPYARD_AIO_ENDPOINT_ADDRESS
    Invoke-Az iot ops ns device endpoint inbound add opcua --device $deviceName --instance $instanceName --resource-group $resourceGroup --name $endpointName --endpoint-address $address
}

function Invoke-Step05 {
    # Riabilita il device senza ricrearlo.
    $resourceGroup = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $instanceName = Get-ShipyardValue SHIPYARD_AIO_INSTANCE_NAME
    $deviceName = Get-ShipyardValue SHIPYARD_AIO_DEVICE_NAME
    Invoke-Az iot ops ns device update --name $deviceName --instance $instanceName --resource-group $resourceGroup --disabled false
}

function Invoke-Step06 {
    # Disabilita il device conservandone configurazione ed endpoint.
    $resourceGroup = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $instanceName = Get-ShipyardValue SHIPYARD_AIO_INSTANCE_NAME
    $deviceName = Get-ShipyardValue SHIPYARD_AIO_DEVICE_NAME
    Invoke-Az iot ops ns device update --name $deviceName --instance $instanceName --resource-group $resourceGroup --disabled true
}

function Invoke-Step07 {
    # Rimuove definitivamente il device; lo step è distruttivo nel manifest.
    $resourceGroup = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $instanceName = Get-ShipyardValue SHIPYARD_AIO_INSTANCE_NAME
    $deviceName = Get-ShipyardValue SHIPYARD_AIO_DEVICE_NAME
    Invoke-Az iot ops ns device delete --name $deviceName --instance $instanceName --resource-group $resourceGroup --yes
}

switch ($StepId) {
    # Dispatcher della procedura consolidata.
    '00' { Invoke-Step00 }
    '01' { Invoke-Step01 }
    '02' { Invoke-Step02 }
    '03' { Invoke-Step03 }
    '04' { Invoke-Step04 }
    '05' { Invoke-Step05 }
    '06' { Invoke-Step06 }
    '07' { Invoke-Step07 }
}
