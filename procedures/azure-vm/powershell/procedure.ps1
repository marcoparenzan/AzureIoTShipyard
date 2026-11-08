<#
.SYNOPSIS
    Procedura Azure VM: NIC privata e VM Windows nella subnet services della VNet.
.DESCRIPTION
    Richiede la VNet creata con la procedura Azure Network. Nomi, piano IP e validazione
    arrivano dal contesto condiviso (Shipyard.Network.ps1), lo stesso di Azure Network.
    La password amministrativa e' letta dall'ambiente del processo e non viene mai stampata.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('01','06','07','09')][string]$StepId)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\..\_shared\powershell\Shipyard.Common.ps1')
. (Join-Path $PSScriptRoot '..\..\_shared\powershell\Shipyard.Network.ps1')

Show-ShipyardCurrentStepGuide -CallerScriptPath $PSCommandPath

if ($StepId -eq '01') {
    Initialize-AzureContext -TenantId (Get-ShipyardValue SHIPYARD_TENANT_ID) -SubscriptionId (Get-ShipyardValue SHIPYARD_SUBSCRIPTION_ID)
    Register-AzureProviders -Providers @('Microsoft.Network', 'Microsoft.Compute')
    return
}

$context = Get-NetworkContext
Assert-NetworkPlan $context

$tags = @("project=$($context.Project)", "environment=$($context.Environment)", 'managedBy=AzureIoTShipyard')

if ($StepId -eq '06') {
    $subnetId = (Invoke-AzNative -Arguments @('network','vnet','subnet','show','--resource-group',$context.NetworkResourceGroup,'--vnet-name',$context.VNet,'--name','services','--query','id','--output','tsv') -Quiet).Text.Trim()
    if ([string]::IsNullOrWhiteSpace($subnetId)) { throw 'Subnet services non trovata: eseguire prima lo step 03.' }
    if (-not (Test-AzResource @('network','nic','show','--resource-group',$context.ComputeResourceGroup,'--name',$context.Nic))) {
        Invoke-Az network nic create --resource-group $context.ComputeResourceGroup --name $context.Nic --location $context.Region --subnet $subnetId --tags @tags -o none
    }
    return
}

if ($StepId -eq '07') {
    # Il nome della VM e' anche il nome computer Windows: massimo 15 caratteri. Il nome composto di default
    # (<progetto>-vm-<region>) di solito li supera: l'applicazione propone un nome valido, da console va impostato SHIPYARD_VM_NAME.
    if ($context.Vm.Length -gt 15) {
        throw "Il nome della VM '$($context.Vm)' e' di $($context.Vm.Length) caratteri: il limite per una VM Windows e' 15. Impostare un nome piu' corto (parametro 'Nome VM Windows' / SHIPYARD_VM_NAME)."
    }
    $password = Get-ShipyardValue SHIPYARD_VM_ADMIN_PASSWORD
    if (-not (Test-AzResource @('vm','show','--resource-group',$context.ComputeResourceGroup,'--name',$context.Vm))) {
        # Come per la VPN, l'esecuzione silenziosa impedisce di esporre il segreto.
        $arguments = @('vm','create','--resource-group',$context.ComputeResourceGroup,'--name',$context.Vm,'--location',$context.Region,'--nics',$context.Nic,'--image',(Get-ShipyardValue SHIPYARD_VM_IMAGE),'--size',(Get-ShipyardValue SHIPYARD_VM_SIZE),'--admin-username',(Get-ShipyardValue SHIPYARD_VM_ADMIN_USERNAME),'--admin-password',$password,'--authentication-type','password','--tags') + $tags + @('--output','none')
        $result = Invoke-AzNative -Arguments $arguments -Quiet
        if ($result.ExitCode -ne 0) { throw 'Creazione VM non riuscita; la password non e stata stampata.' }
    }
    Invoke-Az vm show --resource-group $context.ComputeResourceGroup --name $context.Vm --show-details --query '{name:name,powerState:powerState,privateIps:privateIps,publicIps:publicIps}' -o table
    return
}

# Verifica in sola lettura della rete e della VM (le risorse VPN e Bastion sono nella verifica di Azure Network).
Show-NetworkPlan $context
Invoke-Az network vnet show --resource-group $context.NetworkResourceGroup --name $context.VNet --query '{name:name,prefixes:addressSpace.addressPrefixes,provisioning:provisioningState}' -o table
$result = Invoke-AzNative -Arguments @('vm','show','--resource-group',$context.ComputeResourceGroup,'--name',$context.Vm,'--show-details','--query','{name:name,powerState:powerState,privateIps:privateIps}','--output','table') -Quiet
if ($result.ExitCode -eq 0) { Write-Host $result.Text } else { Write-Host "VM $($context.Vm) non trovata (eseguire prima l'operazione di creazione)." }