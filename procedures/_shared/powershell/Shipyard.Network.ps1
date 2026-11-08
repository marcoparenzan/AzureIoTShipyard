<#
.SYNOPSIS
    Contesto di rete condiviso dalle procedure Azure Network e Azure VM.
.DESCRIPTION
    Naming, piano IP e validazione sono calcolati in un solo punto, cosi' le due procedure
    risolvono gli stessi nomi e le stesse subnet. Va incluso con dot-sourcing dopo
    Shipyard.Common.ps1.
#>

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
        throw "$(if ($environment) { "L'ambiente '$environment' non ha" } else { 'Senza ambiente non esiste' }) un piano IP predefinito. Specificare i quattro CIDR VNet, services, GatewaySubnet e AzureBastionSubnet."
    }

    # Ogni nome puo' arrivare dall'applicazione (composto da ResourceNaming, modificabile dall'utente); se e' vuoto si compone qui
    # con la stessa regola <progetto>-<ruolo>-<region>, cosi' le esecuzioni da console restano valide.
    return [pscustomobject]@{
        Project=$project; Environment=$environment; Region=$region; RegionKey=$regionKey
        VNetPrefix=$vnetPrefix; ServicesPrefix=$servicesPrefix; GatewayPrefix=$gatewayPrefix; BastionPrefix=$bastionPrefix
        NetworkResourceGroup=(Get-ShipyardValue SHIPYARD_NETWORK_RESOURCE_GROUP -Default (New-ShipyardResourceName $project 'network-rg' $regionKey) -Optional)
        ComputeResourceGroup=(Get-ShipyardValue SHIPYARD_COMPUTE_RESOURCE_GROUP -Default (New-ShipyardResourceName $project 'compute-rg' $regionKey) -Optional)
        VNet=(Get-ShipyardValue SHIPYARD_VNET_NAME -Default (New-ShipyardResourceName $project 'vnet' $regionKey) -Optional)
        VpnPublicIp=(Get-ShipyardValue SHIPYARD_VPN_PUBLIC_IP_NAME -Default (New-ShipyardResourceName $project 'vpn-pip' $regionKey) -Optional)
        VpnGateway=(Get-ShipyardValue SHIPYARD_VPN_GATEWAY_NAME -Default (New-ShipyardResourceName $project 'vpn-gateway' $regionKey) -Optional)
        LocalGateway=(Get-ShipyardValue SHIPYARD_LOCAL_GATEWAY_NAME -Default (New-ShipyardResourceName $project 'local-gateway' $regionKey) -Optional)
        VpnConnection=(Get-ShipyardValue SHIPYARD_VPN_CONNECTION_NAME -Default (New-ShipyardResourceName $project 'vpn-connection' $regionKey) -Optional)
        Nic=(Get-ShipyardValue SHIPYARD_VM_NIC_NAME -Default (New-ShipyardResourceName $project 'vm-nic' $regionKey) -Optional)
        Vm=(Get-ShipyardValue SHIPYARD_VM_NAME -Default (New-ShipyardResourceName $project 'vm' $regionKey) -Optional)
        BastionPublicIp=(Get-ShipyardValue SHIPYARD_BASTION_PUBLIC_IP_NAME -Default (New-ShipyardResourceName $project 'bastion-pip' $regionKey) -Optional)
        Bastion=(Get-ShipyardValue SHIPYARD_BASTION_NAME -Default (New-ShipyardResourceName $project 'bastion' $regionKey) -Optional)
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
