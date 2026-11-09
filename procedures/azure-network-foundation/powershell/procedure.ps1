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
param([Parameter(Mandatory)][ValidateSet('01','02','03','04','05','08','09','10')][string]$StepId)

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

if ($StepId -eq '10') {
    # Pulizia: rimuove le subnet del piano create in anticipo e mai usate. Una subnet con risorse collegate non viene toccata.
    $context = Get-NetworkContext -SkipPlan
    $subnets = (Invoke-AzNative -Arguments @('network','vnet','subnet','list','--resource-group',$context.NetworkResourceGroup,'--vnet-name',$context.VNet,'--output','json') -Quiet).Text | ConvertFrom-Json
    foreach ($subnet in @($subnets)) {
        if ($subnet.name -notin @('aks','services','GatewaySubnet','AzureBastionSubnet')) { continue }
        # StrictMode: una proprieta' assente (subnet vuota) non e' un errore.
        $used = 0
        foreach ($property in 'ipConfigurations', 'privateEndpoints', 'resourceNavigationLinks', 'serviceAssociationLinks') {
            if ($subnet.PSObject.Properties[$property] -and $subnet.$property) { $used += @($subnet.$property).Count }
        }
        if ($used -gt 0) { Write-Host "Subnet $($subnet.name): in uso ($used collegamenti), non rimossa." -ForegroundColor Yellow; continue }
        Write-Host "Rimuovo la subnet vuota $($subnet.name)." -ForegroundColor Cyan
        Invoke-Az network vnet subnet delete --resource-group $context.NetworkResourceGroup --vnet-name $context.VNet --name $subnet.name
    }
    return
}

if ($StepId -eq '08') {
    # Azure Bastion su una VNet gia' creata: niente piano e niente indirizzi da scegliere.
    # Developer: solo l'host (nessun IP pubblico e nessuna AzureBastionSubnet), si apre dal portale, una VM alla volta, nelle region che lo offrono.
    # Basic/Standard: AzureBastionSubnet (almeno /26: SHIPYARD_BASTION_PREFIX, altrimenti quella del piano /21) e IP pubblico Standard.
    $context = Get-NetworkContext -SkipPlan
    $vnetPrefix = (Invoke-AzNative -Arguments @('network','vnet','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.VNet,'--query','addressSpace.addressPrefixes[0]','--output','tsv') -Quiet).Text.Trim()
    if ([string]::IsNullOrWhiteSpace($vnetPrefix)) { throw "VNet '$($context.VNet)' non trovata nel resource group '$($context.NetworkResourceGroup)': creare prima la VNet." }
    $tags = Get-ShipyardTags $context.Project $context.Environment $context.Region 'bastion' $context.VNetCode
    $bastionSku = Get-ShipyardValue SHIPYARD_BASTION_SKU -Default 'Basic'
    if (-not (Test-AzResource @('network','bastion','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.Bastion))) {
        if ($bastionSku -eq 'Developer') {
            Invoke-Az network bastion create --resource-group $context.NetworkResourceGroup --name $context.Bastion --location $context.Region --vnet-name $context.VNet --sku Developer --tags @tags -o none
        }
        else {
            $prefix = Get-ShipyardValue SHIPYARD_BASTION_PREFIX -Optional
            if ([string]::IsNullOrWhiteSpace($prefix)) {
                if ((ConvertTo-CidrRange $vnetPrefix).Prefix -ne 21) { throw "La VNet $vnetPrefix non e' un /21 dello schema: impostare SHIPYARD_BASTION_PREFIX (almeno /26) per la AzureBastionSubnet." }
                $prefix = (Get-ShipyardBlockPlan $vnetPrefix).Bastion
            }
            if ((ConvertTo-CidrRange $prefix).Prefix -gt 26) { throw "AzureBastionSubnet ${prefix}: Azure Bastion richiede almeno un /26. Impostare SHIPYARD_BASTION_PREFIX." }
            Initialize-ShipyardSubnet $context 'AzureBastionSubnet' $prefix | Out-Null
            if (-not (Test-AzResource @('network','public-ip','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.BastionPublicIp))) {
                Invoke-Az network public-ip create --resource-group $context.NetworkResourceGroup --name $context.BastionPublicIp --location $context.Region --sku Standard --allocation-method Static --tags @tags -o none
            }
            Invoke-Az network bastion create --resource-group $context.NetworkResourceGroup --name $context.Bastion --location $context.Region --vnet-name $context.VNet --public-ip-address $context.BastionPublicIp --sku $bastionSku --tags @tags -o none
        }
    }
    else { Write-Host "Bastion $($context.Bastion) esistente: riuso." -ForegroundColor Green }
    if ($bastionSku -eq 'Developer') { Write-Host 'Bastion Developer: aprire la VM dal portale (Connect > Bastion). Una sessione alla volta, solo dal portale.' -ForegroundColor Yellow }
    return
}

$context = Get-NetworkContext
Assert-NetworkPlan $context
if ($StepId -eq '02') { Show-NetworkPlan $context; return }

$tags = Get-ShipyardTags $context.Project $context.Environment $context.Region 'vnet' $context.VNetCode
# Anche lo spazio indirizzi e' un metadato: nei tag, non solo nel nome.
if ($context.VNetPrefix) { $tags += "addressSpace=$($context.VNetPrefix)" }

if ($StepId -eq '03') {
    # Il resource group e' della VNet; le VM hanno il loro (procedura Azure VM).
    Initialize-ShipyardResourceGroup -Name $context.NetworkResourceGroup -Location $context.Region -Code $context.VNetCode
    if (-not (Test-AzResource @('network','vnet','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.VNet))) {
        Invoke-Az network vnet create --resource-group $context.NetworkResourceGroup --name $context.VNet --location $context.Region --address-prefixes $context.VNetPrefix --tags @tags -o none
    }
    # La subnet dns c'e' sempre; le altre il piano le propone (step 02) e ognuna nasce quando serve (VPN, Bastion, VM).
    if ($context.DnsPrefix) { Initialize-ShipyardSubnet $context 'dns' $context.DnsPrefix | Out-Null }
    $vnetId = (Invoke-AzNative -Arguments @('network', 'vnet', 'show', '--resource-group', $context.NetworkResourceGroup, '--name', $context.VNet, '--query', 'id', '--output', 'tsv') -Quiet).Text.Trim()
    if ($vnetId) { Write-ShipyardResource -Kind azureVirtualNetwork -Value $vnetId -Label $context.VNet -ResourceGroup $context.NetworkResourceGroup -Type 'Microsoft.Network/virtualNetworks' -Location $context.Region }
    Show-NetworkPlan $context
    return
}

if ($StepId -eq '04') {
    $sku = Get-ShipyardValue SHIPYARD_VPN_SKU -Default 'VpnGw1AZ'
    Initialize-ShipyardSubnet $context 'GatewaySubnet' $context.GatewayPrefix | Out-Null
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

# Verifica finale volutamente tollerante: mostra ciò che esiste senza pretendere
# che gli step opzionali VPN, VM e Bastion siano stati tutti selezionati.
Show-NetworkPlan $context
Invoke-Az network vnet show --resource-group $context.NetworkResourceGroup --name $context.VNet --query '{name:name,prefixes:addressSpace.addressPrefixes,provisioning:provisioningState}' -o table
foreach ($query in @(
    @('network','vnet-gateway','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.VpnGateway,'--query','{name:name,provisioning:provisioningState}','--output','table'),
    @('network','vpn-connection','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.VpnConnection,'--query','{name:name,status:connectionStatus}','--output','table'),
    @('network','bastion','show','--resource-group',$context.NetworkResourceGroup,'--name',$context.Bastion,'--query','{name:name,provisioning:provisioningState}','--output','table')
)) {
    $result = Invoke-AzNative -Arguments $query -Quiet
    if ($result.ExitCode -eq 0) { Write-Host $result.Text }
}
