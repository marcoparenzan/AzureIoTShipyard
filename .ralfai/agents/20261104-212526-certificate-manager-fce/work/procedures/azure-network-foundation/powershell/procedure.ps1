<#
.SYNOPSIS
    Procedura guidata Azure Network & VM di Azure IoT Shipyard.
.DESCRIPTION
    Reimplementa in un unico file commentato i notebook VNet/VPN/VM recuperati.
    Ogni step e idempotente per nome: una risorsa gia esistente viene riusata.
    Password e pre-shared key sono lette dall'ambiente del processo e non
    vengono mai stampate o persistite dalla procedura.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('01','02','03','04','05','06','07','08','09')][string]$StepId)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '..\..\_shared\powershell\Shipyard.Common.ps1')

function Get-NetworkContext {
    # Centralizza naming e piano IP, così tutti gli step calcolano gli stessi valori.
    $project = Get-ShipyardValue SHIPYARD_PROJECT_NAME
    $environment = Get-ShipyardEnvironmentName
    $region = Get-ShipyardValue SHIPYARD_REGION
    $regionKey = ($region -replace '\s', '').ToLowerInvariant()

    # Il piano storico assegna /21 distinti a dev, test e prod. Stage e custom
    # non erano presenti nel workbook e richiedono quindi CIDR espliciti.
    $plans = @{
        dev  = @{ VNet='10.15.0.0/21';  Services='10.15.4.0/24';  Gateway='10.15.6.224/27';  Bastion='10.15.7.192/26' }
        test = @{ VNet='10.15.8.0/21';  Services='10.15.12.0/24'; Gateway='10.15.14.224/27'; Bastion='10.15.15.192/26' }
        prod = @{ VNet='10.15.16.0/21'; Services='10.15.20.0/24'; Gateway='10.15.22.224/27'; Bastion='10.15.23.192/26' }
    }
    $profile = if ($plans.ContainsKey($environment)) { $plans[$environment] } else { $null }
    $defaultVnet = if ($null -ne $profile) { $profile.VNet } else { $null }
    $defaultServices = if ($null -ne $profile) { $profile.Services } else { $null }
    $defaultGateway = if ($null -ne $profile) { $profile.Gateway } else { $null }
    $defaultBastion = if ($null -ne $profile) { $profile.Bastion } else { $null }

    $vnetPrefix = Get-ShipyardValue SHIPYARD_VNET_PREFIX -Default $defaultVnet -Optional
    $servicesPrefix = Get-ShipyardValue SHIPYARD_SERVICES_PREFIX -Default $defaultServices -Optional
    $gatewayPrefix = Get-ShipyardValue SHIPYARD_GATEWAY_PREFIX -Default $defaultGateway -Optional
    $bastionPrefix = Get-ShipyardValue SHIPYARD_BASTION_PREFIX -Default $defaultBastion -Optional
    if (@($vnetPrefix, $servicesPrefix, $gatewayPrefix, $bastionPrefix) | Where-Object { [string]::IsNullOrWhiteSpace($_) }) {
        throw "L'ambiente '$environment' non ha un piano IP predefinito. Specificare i quattro CIDR VNet, services, GatewaySubnet e AzureBastionSubnet."
    }

    return [pscustomobject]@{
        Project=$project; Environment=$environment; Region=$region; RegionKey=$regionKey
        VNetPrefix=$vnetPrefix; ServicesPrefix=$servicesPrefix; GatewayPrefix=$gatewayPrefix; BastionPrefix=$bastionPrefix
        NetworkResourceGroup=(New-ShipyardResourceName $project 'network-rg' $regionKey)
        ComputeResourceGroup=(New-ShipyardResourceName $project 'compute-rg' $regionKey)
        VNet=(New-ShipyardResourceName $project 'vnet' $regionKey)
        VpnPublicIp=(New-ShipyardResourceName $project 'vpn-pip' $regionKey)
        VpnGateway=(New-ShipyardResourceName $project 'vpn-gateway' $regionKey)
        LocalGateway=(New-ShipyardResourceName $project 'local-gateway' $regionKey)
        VpnConnection=(New-ShipyardResourceName $project 'vpn-connection' $regionKey)
        Nic=(New-ShipyardResourceName $project 'vm-nic' $regionKey)
        Vm=(New-ShipyardResourceName $project 'vm' $regionKey)
        BastionPublicIp=(New-ShipyardResourceName $project 'bastion-pip' $regionKey)
        Bastion=(New-ShipyardResourceName $project 'bastion' $regionKey)
    }
}

function ConvertTo-CidrRange {
    # Converte un CIDR IPv4 in intervallo numerico per controlli locali e veloci.
    param([Parameter(Mandatory)][string]$Cidr)
    if ($Cidr -notmatch '^(?<ip>\d{1,3}(?:\.\d{1,3}){3})/(?<prefix>\d{1,2})$') { throw "CIDR non valido: '$Cidr'." }
    $prefix = [int]$Matches.prefix
    if ($prefix -lt 0 -or $prefix -gt 32) { throw "Prefisso CIDR non valido: '$Cidr'." }
    $bytes = [Net.IPAddress]::Parse($Matches.ip).GetAddressBytes()
    [Array]::Reverse($bytes)
    $ip = [uint64][BitConverter]::ToUInt32($bytes, 0)
    $size = [uint64][Math]::Pow(2, 32 - $prefix)
    $start = [uint64]([Math]::Floor($ip / $size) * $size)
    if ($ip -ne $start) { throw "Il CIDR '$Cidr' non parte dal network address corretto." }
    return [pscustomobject]@{ Text=$Cidr; Prefix=$prefix; Start=$start; End=($start + $size - 1) }
}

function Assert-NetworkPlan {
    param([Parameter(Mandatory)]$Context)
    $vnet = ConvertTo-CidrRange $Context.VNetPrefix
    $subnets = @(
        [pscustomobject]@{ Name='services'; Range=(ConvertTo-CidrRange $Context.ServicesPrefix) }
        [pscustomobject]@{ Name='GatewaySubnet'; Range=(ConvertTo-CidrRange $Context.GatewayPrefix) }
        [pscustomobject]@{ Name='AzureBastionSubnet'; Range=(ConvertTo-CidrRange $Context.BastionPrefix) }
    )
    if ($subnets[1].Range.Prefix -gt 27) { throw 'GatewaySubnet deve essere /27 o maggiore.' }
    if ($subnets[2].Range.Prefix -gt 26) { throw 'AzureBastionSubnet deve essere /26 o maggiore.' }
    foreach ($subnet in $subnets) {
        if ($subnet.Range.Start -lt $vnet.Start -or $subnet.Range.End -gt $vnet.End) {
            throw "La subnet $($subnet.Name) ($($subnet.Range.Text)) non e contenuta nella VNet $($vnet.Text)."
        }
    }
    for ($left = 0; $left -lt $subnets.Count; $left++) {
        for ($right = $left + 1; $right -lt $subnets.Count; $right++) {
            if ($subnets[$left].Range.Start -le $subnets[$right].Range.End -and $subnets[$right].Range.Start -le $subnets[$left].Range.End) {
                throw "Le subnet $($subnets[$left].Name) e $($subnets[$right].Name) si sovrappongono."
            }
        }
    }
}

function Test-AzResource {
    param([Parameter(Mandatory)][string[]]$Arguments)
    return (Invoke-AzNative -Arguments $Arguments -Quiet).ExitCode -eq 0
}

function Show-NetworkPlan {
    param([Parameter(Mandatory)]$Context)
    Write-Host "Naming: <project>-<ruolo>-<regione>" -ForegroundColor Cyan
    Write-Host "Project: $($Context.Project) | Ambiente/tag: $($Context.Environment) | Regione: $($Context.Region)"
    Write-Host "Resource group rete: $($Context.NetworkResourceGroup)"
    Write-Host "Resource group compute: $($Context.ComputeResourceGroup)"
    Write-Host "VNet: $($Context.VNet) [$($Context.VNetPrefix)]"
    Write-Host "  services: $($Context.ServicesPrefix)"
    Write-Host "  GatewaySubnet: $($Context.GatewayPrefix)"
    Write-Host "  AzureBastionSubnet: $($Context.BastionPrefix)"
    Write-Host "VPN: $($Context.VpnGateway) | VM: $($Context.Vm) | Bastion: $($Context.Bastion)"
}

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
        if (-not (Test-AzResource @('group','show','--name',$group))) {
            Invoke-Az group create --name $group --location $context.Region --tags @tags -o none
        }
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

if ($StepId -eq '06') {
    $subnetId = (Invoke-AzNative -Arguments @('network','vnet','subnet','show','--resource-group',$context.NetworkResourceGroup,'--vnet-name',$context.VNet,'--name','services','--query','id','--output','tsv') -Quiet).Text.Trim()
    if ([string]::IsNullOrWhiteSpace($subnetId)) { throw 'Subnet services non trovata: eseguire prima lo step 03.' }
    if (-not (Test-AzResource @('network','nic','show','--resource-group',$context.ComputeResourceGroup,'--name',$context.Nic))) {
        Invoke-Az network nic create --resource-group $context.ComputeResourceGroup --name $context.Nic --location $context.Region --subnet $subnetId --tags @tags -o none
    }
    return
}

if ($StepId -eq '07') {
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
