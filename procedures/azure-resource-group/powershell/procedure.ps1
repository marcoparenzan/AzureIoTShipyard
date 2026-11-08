<#
.SYNOPSIS
    Implementazione PowerShell della procedura Azure Resource Group.
.DESCRIPTION
    Ogni funzione corrisponde a uno step del manifest. Il dispatcher finale
    esegue soltanto lo StepId richiesto.
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('01', '02', '03', '04', '05')]
    [string]$StepId
)

$env:SHIPYARD_STEP_ID = $StepId
. (Join-Path $PSScriptRoot '..\..\_shared\powershell\Shipyard.Common.ps1')

function Invoke-Step01 {
    Initialize-AzureContext -TenantId (Get-ShipyardValue SHIPYARD_TENANT_ID) -SubscriptionId (Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID)
}

function Invoke-Step02 {
    # Nome esplicito oppure composto <progetto>-<ruolo>-rg[-<region>]; la region vuota viene omessa.
    $projectName = Get-ShipyardValue SHIPYARD_PROJECT_NAME
    $region = Get-ShipyardValue SHIPYARD_REGION -Optional
    $role = Get-ShipyardValue SHIPYARD_RG_ROLE -Optional
    $name = Get-ShipyardValue SHIPYARD_RESOURCE_GROUP_NAME -Optional
    if ([string]::IsNullOrWhiteSpace($region)) {
        throw "Il resource group richiede una location: impostare la region del progetto o dell'operazione."
    }
    if ([string]::IsNullOrWhiteSpace($name)) {
        $roleName = if ([string]::IsNullOrWhiteSpace($role)) { 'rg' } else { "$role-rg" }
        $name = New-ShipyardResourceName -ProjectName $projectName -Role $roleName -Region (($region -replace '\s', '').ToLowerInvariant())
    }
    $environment = Get-ShipyardEnvironmentName

    Write-ShipyardGuide -Title 'Resource group' -Lines @(
        "Resource group: $name (location $region).",
        'La location del resource group e'' un metadato: le risorse contenute possono stare in altre region.',
        "Il tag managedBy=AzureIoTShipyard abilita l'eliminazione da questa applicazione."
    )

    # Idempotente: se esiste viene riusato; in entrambi i casi viene registrato nell'inventario del progetto.
    Initialize-ShipyardResourceGroup -Name $name -Location $region
}

function Invoke-Step03 {
    Invoke-Az group show --name (Get-ShipyardValue SHIPYARD_RESOURCE_GROUP_NAME)
}

function Invoke-Step04 {
    Invoke-Az group list --tag managedBy=AzureIoTShipyard --query "[].{name:name,location:location,project:tags.project,environment:tags.environment}" --output table
}

function Invoke-Step05 {
    # Guardia: elimina solo resource group creati da Shipyard.
    $name = Get-ShipyardValue SHIPYARD_RESOURCE_GROUP_NAME
    $owner = Invoke-AzNative -Arguments @('group', 'show', '--name', $name, '--query', 'tags.managedBy', '--output', 'tsv', '--only-show-errors') -Quiet
    if ($owner.ExitCode -ne 0) { throw "Resource group '$name' non trovato." }
    if ($owner.Text.Trim() -ne 'AzureIoTShipyard') {
        throw "Il resource group '$name' non ha il tag managedBy=AzureIoTShipyard: non e' stato creato da Shipyard e non viene eliminato."
    }
    Invoke-Az group delete --name $name --yes
}

switch ($StepId) {
    '01' { Invoke-Step01 }
    '02' { Invoke-Step02 }
    '03' { Invoke-Step03 }
    '04' { Invoke-Step04 }
    '05' { Invoke-Step05 }
}
