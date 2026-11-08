<#
.SYNOPSIS
    Procedura guidata Azure Network di Azure IoT Shipyard (VNet, VPN, Bastion). La VM e' in azure-vm.
.DESCRIPTION
    Reimplementa i notebook VNet/VPN recuperati; il contesto di rete e' in Shipyard.Network.ps1.
    Ogni step e idempotente per nome: una risorsa gia esistente viene riusata.
    Password e pre-shared key sono lette dall'ambiente del processo e non
    vengono mai stampate o persistite dalla procedura.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('01','02','03','04','05','08','09')][string]$StepId)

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
if ($StepId -eq '02') { Show-NetworkPlan $context; return }

$tags = @("project=$($context.Project)", "environment=$($context.Environment)", 'managedBy=AzureIoTShipyard')

if ($StepId -eq '03') {
    foreach ($group in @($context.NetworkResourceGroup, $context.ComputeResourceGroup)) {
        Initialize-ShipyardResourceGroup -Name $group -Location $context.Region
    }
    if (-not (Test-AzResource @('network','vnet','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.VNet))) {
        Invoke-Az network vnet create --resource-group $context.NetworkResourceGroup --name $context.VNet --location $context.Region --address-prefixes $context.VNetPrefix --tags @tags -o none
    }
    $subnets = @(
        @{ Name='services'; Prefix=$context.ServicesPrefix },
        @{ Name='GatewaySubnet'; Prefix=$context.GatewayPrefix },
        @{ Name='AzureBastionSubnet'; Prefix=$context.BastionPrefix }
    )
    foreach ($subnet in $subnets) {
        if (-not (Test-AzResource @('network','vnet','subnet','show','--resource-group',$context.NetworkResourceGroup,'--vnet-name',$context.VNet,'--name',$subnet.Name))) {
            Invoke-Az network vnet subnet create --resource-group $context.NetworkResourceGroup --vnet-name $context.VNet --name $subnet.Name --address-prefixes $subnet.Prefix -o none
        }
    }
    $vnetId = (Invoke-AzNative -Arguments @('network', 'vnet', 'show', '--resource-group', $context.NetworkResourceGroup, '--name', $context.VNet, '--query', 'id', '--output', 'tsv') -Quiet).Text.Trim()
    if ($vnetId) { Write-ShipyardResource -Kind azureVirtualNetwork -Value $vnetId -Label $context.VNet -ResourceGroup $context.NetworkResourceGroup -Type 'Microsoft.Network/virtualNetworks' -Location $context.Region }
    Show-NetworkPlan $context
    return
}

if ($StepId -eq '04') {
    $sku = Get-ShipyardValue SHIPYARD_VPN_SKU -Default 'VpnGw1AZ'
    if (-not (Test-AzResource @('network','public-ip','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.VpnPublicIp))) {
        Invoke-Az network public-ip create --resource-group $context.NetworkResourceGroup --name $context.VpnPublicIp --location $context.Region --sku Standard --allocation-method Static --tags @tags -o none
    }
    if (-not (Test-AzResource @('network','vnet-gateway','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.VpnGateway))) {
        Invoke-Az network vnet-gateway create --resource-group $context.NetworkResourceGroup --name $context.VpnGateway --location $context.Region --vnet $context.VNet --public-ip-addresses $context.VpnPublicIp --gateway-type Vpn --vpn-type RouteBased --sku $sku --tags @tags -o none
    }
    Invoke-Az network public-ip show --resource-group $context.NetworkResourceGroup --name $context.VpnPublicIp --query '{name:name,ip:ipAddress,provisioning:provisioningState}' -o table
    return
}

if ($StepId -eq '05') {
    $remoteIp = Get-ShipyardValue SHIPYARD_REMOTE_GATEWAY_IP
    $remotePrefixes = @((Get-ShipyardValue SHIPYARD_REMOTE_PREFIXES).Split(',', [StringSplitOptions]::RemoveEmptyEntries) | ForEach-Object Trim)
    $sharedKey = Get-ShipyardValue SHIPYARD_VPN_SHARED_KEY
    if (-not (Test-AzResource @('network','local-gateway','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.LocalGateway))) {
        Invoke-Az network local-gateway create --resource-group $context.NetworkResourceGroup --name $context.LocalGateway --location $context.Region --gateway-ip-address $remoteIp --local-address-prefixes @remotePrefixes --tags @tags -o none
    }
    if (-not (Test-AzResource @('network','vpn-connection','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.VpnConnection))) {
        # Il wrapper verboso non viene usato qui: stamperebbe la pre-shared key.
        $arguments = @('network','vpn-connection','create','--resource-group',$context.NetworkResourceGroup,'--name',$context.VpnConnection,'--location',$context.Region,'--vnet-gateway1',$context.VpnGateway,'--local-gateway2',$context.LocalGateway,'--shared-key',$sharedKey,'--tags') + $tags + @('--output','none')
        $result = Invoke-AzNative -Arguments $arguments -Quiet
        if ($result.ExitCode -ne 0) { throw 'Creazione connessione VPN non riuscita; il segreto non e stato stampato.' }
    }
    Invoke-Az network vpn-connection show --resource-group $context.NetworkResourceGroup --name $context.VpnConnection --query '{name:name,status:connectionStatus,provisioning:provisioningState}' -o table
    return
}

if ($StepId -eq '08') {
    if (-not (Test-AzResource @('network','public-ip','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.BastionPublicIp))) {
        Invoke-Az network public-ip create --resource-group $context.NetworkResourceGroup --name $context.BastionPublicIp --location $context.Region --sku Standard --allocation-method Static --tags @tags -o none
    }
    if (-not (Test-AzResource @('network','bastion','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.Bastion))) {
        Invoke-Az network bastion create --resource-group $context.NetworkResourceGroup --name $context.Bastion --location $context.Region --vnet-name $context.VNet --public-ip-address $context.BastionPublicIp --sku (Get-ShipyardValue SHIPYARD_BASTION_SKU -Default 'Basic') --tags @tags -o none
    }
    return
}

# Verifica finale volutamente tollerante: mostra ciò che esiste senza pretendere
# che gli step opzionali VPN, VM e Bastion siano stati tutti selezionati.
Show-NetworkPlan $context
Invoke-Az network vnet show --resource-group $context.NetworkResourceGroup --name $context.VNet --query '{name:name,prefixes:addressSpace.addressPrefixes,provisioning:provisioningState}' -o table
foreach ($query in @(
    @('network','vnet-gateway','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.VpnGateway,'--query','{name:name,provisioning:provisioningState}','--output','table'),
    @('network','vpn-connection','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.VpnConnection,'--query','{name:name,status:connectionStatus}','--output','table'),
    @('vm','show','--resource-group',$context.ComputeResourceGroup,'--name',$context.Vm,'--show-details','--query','{name:name,powerState:powerState,privateIps:privateIps}','--output','table'),
    @('network','bastion','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.Bastion,'--query','{name:name,provisioning:provisioningState}','--output','table')
)) {
    $result = Invoke-AzNative -Arguments $query -Quiet
    if ($result.ExitCode -eq 0) { Write-Host $result.Text }
}
