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
    # -SkipPlan: la procedura non crea la rete (per esempio la VM) e legge gli indirizzi dalla VNet esistente.
    param([switch]$SkipPlan)
    $project = Get-ShipyardValue SHIPYARD_PROJECT_NAME
    $environment = Get-ShipyardEnvironmentName
    $region = Get-ShipyardValue SHIPYARD_REGION
    $regionKey = ($region -replace '\s', '').ToLowerInvariant()

    # Un /21 per ambiente (altro ambiente, altra VNet): famiglia 10.x / 172.16-31 / 192.168, blocco 0/8/16/24 nel terzo ottetto,
    # stesso schema di subnet in ogni blocco (Get-ShipyardBlockPlan). Quattro CIDR espliciti sostituiscono il piano.
    $vnetPrefix = Get-ShipyardValue SHIPYARD_VNET_PREFIX -Optional
    if (-not $SkipPlan -and [string]::IsNullOrWhiteSpace($vnetPrefix)) {
        $vnetPrefix = Get-ShipyardVNetPrefix -Family (Get-ShipyardValue SHIPYARD_ADDRESS_FAMILY -Default '10' -Optional) `
            -Second (Get-ShipyardValue SHIPYARD_ADDRESS_SECOND -Optional) -Block (Get-ShipyardValue SHIPYARD_ADDRESS_BLOCK -Default 'auto' -Optional) -Environment $environment
    }
    # Codice della VNet e della VM: secondo livello del progetto. Ogni VNet e ogni VM ha il suo resource group, e il codice entra nel nome
    # del resource group e delle sue risorse (<progetto><codice><ambiente><region>).
    $vnetCode = Get-ShipyardValue SHIPYARD_VNET_CODE -Optional
    $vmCode = Get-ShipyardValue SHIPYARD_VM_CODE -Optional
    $vr = if ($vnetCode) { "$vnetCode-" } else { '' }
    $mr = if ($vmCode) { "$vmCode-" } else { '' }
    $blockPlan = $null
    $servicesPrefix = $null; $gatewayPrefix = $null; $bastionPrefix = $null
    if (-not $SkipPlan) {
        $isBlock = $vnetPrefix -and (ConvertTo-CidrRange $vnetPrefix).Prefix -eq 21
        if ($isBlock) { $blockPlan = Get-ShipyardBlockPlan $vnetPrefix }
        $servicesPrefix = Get-ShipyardValue SHIPYARD_SERVICES_PREFIX -Default $(if ($blockPlan) { $blockPlan.Services }) -Optional
        $gatewayPrefix = Get-ShipyardValue SHIPYARD_GATEWAY_PREFIX -Default $(if ($blockPlan) { $blockPlan.Gateway }) -Optional
        $bastionPrefix = Get-ShipyardValue SHIPYARD_BASTION_PREFIX -Default $(if ($blockPlan) { $blockPlan.Bastion }) -Optional
        if (@($vnetPrefix, $servicesPrefix, $gatewayPrefix, $bastionPrefix) | Where-Object { [string]::IsNullOrWhiteSpace($_) }) {
            throw 'Con una VNet che non e un /21 vanno indicati i quattro CIDR: VNet, services, GatewaySubnet e AzureBastionSubnet.'
        }
    }

    # Ogni nome puo' arrivare dall'applicazione (composto da ResourceNaming, modificabile dall'utente); se e' vuoto si compone qui
    # con la stessa regola <progetto>-<ruolo>-<region>, cosi' le esecuzioni da console restano valide.
    return [pscustomobject]@{
        Project=$project; Environment=$environment; Region=$region; RegionKey=$regionKey; VNetCode=$vnetCode; VmCode=$vmCode
        VNetPrefix=$vnetPrefix; ServicesPrefix=$servicesPrefix; GatewayPrefix=$gatewayPrefix; BastionPrefix=$bastionPrefix
        AksPrefix=$(if ($blockPlan) { $blockPlan.Aks } else { '' }); DnsPrefix=$(if ($blockPlan) { $blockPlan.Dns } else { '' }); Spare=$(if ($blockPlan) { $blockPlan.Spare } else { @() })
        NetworkResourceGroup=(Get-ShipyardValue SHIPYARD_NETWORK_RESOURCE_GROUP -Default (New-ShipyardResourceName $project "$($vr)network-rg" $regionKey) -Optional)
        ComputeResourceGroup=(Get-ShipyardValue SHIPYARD_COMPUTE_RESOURCE_GROUP -Default (New-ShipyardResourceName $project "$($mr)compute-rg" $regionKey) -Optional)
        VNet=(Get-ShipyardValue SHIPYARD_VNET_NAME -Default (New-ShipyardResourceName $project "$($vr)vnet" $regionKey) -Optional)
        VpnPublicIp=(Get-ShipyardValue SHIPYARD_VPN_PUBLIC_IP_NAME -Default (New-ShipyardResourceName $project "$($vr)vpn-pip" $regionKey) -Optional)
        VpnGateway=(Get-ShipyardValue SHIPYARD_VPN_GATEWAY_NAME -Default (New-ShipyardResourceName $project "$($vr)vpn-gateway" $regionKey) -Optional)
        LocalGateway=(Get-ShipyardValue SHIPYARD_LOCAL_GATEWAY_NAME -Default (New-ShipyardResourceName $project "$($vr)local-gateway" $regionKey) -Optional)
        VpnConnection=(Get-ShipyardValue SHIPYARD_VPN_CONNECTION_NAME -Default (New-ShipyardResourceName $project "$($vr)vpn-connection" $regionKey) -Optional)
        Nic=(Get-ShipyardValue SHIPYARD_VM_NIC_NAME -Default (New-ShipyardResourceName $project "$($mr)vm-nic" $regionKey) -Optional)
        ComputerName=(Get-ShipyardValue SHIPYARD_VM_COMPUTER_NAME -Optional)
        VmPublicIp=(Get-ShipyardValue SHIPYARD_VM_PUBLIC_IP_NAME -Default (New-ShipyardResourceName $project "$($mr)vm-pip" $regionKey) -Optional)
        Vm=(Get-ShipyardValue SHIPYARD_VM_NAME -Default (New-ShipyardResourceName $project "$($mr)vm" $regionKey) -Optional)
        BastionPublicIp=(Get-ShipyardValue SHIPYARD_BASTION_PUBLIC_IP_NAME -Default (New-ShipyardResourceName $project "$($vr)bastion-pip" $regionKey) -Optional)
        Bastion=(Get-ShipyardValue SHIPYARD_BASTION_NAME -Default (New-ShipyardResourceName $project "$($vr)bastion" $regionKey) -Optional)
    }
}

function Get-ShipyardVNetPrefix {
    <#
    Indirizzo della VNet di un ambiente: <famiglia>.<secondo>.<blocco>.0/21.
      famiglia: 10 (secondo ottetto libero 0-255, default 15), 172 (secondo 16-31, default 16) oppure 192.168 (nessun secondo ottetto)
      blocco:   0, 8, 16 o 24 nel terzo ottetto (un /21 ciascuno); auto = dev 0, test 8, prod 16, stage 24 (il blocco spare)
    Il quarto ottetto e' 0 e la maschera /21 e' fissa. Altro ambiente, altra VNet: i blocchi non si sovrappongono.
    #>
    param([string]$Family = '10', [string]$Second, [string]$Block = 'auto', [string]$Environment)
    $family = if ([string]::IsNullOrWhiteSpace($Family)) { '10' } else { $Family.Trim() }
    switch ($family) {
        '10' {
            $second = if ([string]::IsNullOrWhiteSpace($Second)) { 15 } else { [int]$Second }
            if ($second -lt 0 -or $second -gt 255) { throw "Secondo ottetto non valido per 10.x: $second (ammesso 0-255)." }
            $head = "10.$second"
        }
        '172' {
            $second = if ([string]::IsNullOrWhiteSpace($Second)) { 16 } else { [int]$Second }
            if ($second -lt 16 -or $second -gt 31) { throw "Secondo ottetto non valido per 172.x: $second (ammesso 16-31, cioe 172.16.0.0/12)." }
            $head = "172.$second"
        }
        '192.168' { $head = '192.168' }
        default { throw "Famiglia di indirizzi non valida: '$Family'. Valori: 10, 172, 192.168." }
    }
    $blockText = if ([string]::IsNullOrWhiteSpace($Block)) { 'auto' } else { $Block.Trim() }
    if ($blockText -eq 'auto') {
        $blockText = switch ($Environment) { 'dev' { '0' } 'test' { '8' } 'prod' { '16' } 'stage' { '24' } default { $null } }
        if ($null -eq $blockText) { throw "$(if ($Environment) { "L'ambiente '$Environment' non ha" } else { 'Senza ambiente non esiste' }) un blocco predefinito: scegliere il blocco 0, 8, 16 o 24." }
    }
    if ($blockText -notin @('0', '8', '16', '24')) { throw "Blocco non valido: '$Block'. Valori: auto, 0, 8, 16, 24." }
    return "$head.$blockText.0/21"
}

function Format-ShipyardIp {
    param([Parameter(Mandatory)][uint64]$Value)
    return '{0}.{1}.{2}.{3}' -f (($Value -shr 24) -band 255), (($Value -shr 16) -band 255), (($Value -shr 8) -band 255), ($Value -band 255)
}

function Get-ShipyardBlockPlan {
    <#
    Schema delle subnet dentro un /21 (uguale in ogni ambiente). Offset dall'inizio del blocco:
      aks /22 +0.0 | services /24 +4.0 | dns /27 +7.160 | AzureBastionSubnet /27 +7.192 | GatewaySubnet /27 +7.224
      spare (liberi, per le VM): /24 +5.0, /25 +6.0, /25 +6.128, /26 +7.0, /26 +7.64, /27 +7.128
    Gli spare restano aperti: una subnet ci nasce solo quando serve, e solo con questi indirizzi.
    #>
    param([Parameter(Mandatory)][string]$VNetPrefix)
    $vnet = ConvertTo-CidrRange $VNetPrefix
    if ($vnet.Prefix -ne 21) { throw "Lo schema delle subnet vale per un /21: '$VNetPrefix' ha prefisso /$($vnet.Prefix)." }
    $at = { param([int]$Offset, [int]$Length) '{0}/{1}' -f (Format-ShipyardIp ($vnet.Start + $Offset)), $Length }
    $spare = foreach ($slot in @(@(5, 0, 24), @(6, 0, 25), @(6, 128, 25), @(7, 0, 26), @(7, 64, 26), @(7, 128, 27))) {
        [pscustomobject]@{ Name = ('spare-{0}.{1}/{2}' -f $slot[0], $slot[1], $slot[2]); Cidr = (& $at ($slot[0] * 256 + $slot[1]) $slot[2]) }
    }
    return [pscustomobject]@{
        VNet = $VNetPrefix
        Aks = (& $at 0 22)
        Services = (& $at 1024 24)
        Dns = (& $at (7 * 256 + 160) 27)
        Bastion = (& $at (7 * 256 + 192) 27)
        Gateway = (& $at (7 * 256 + 224) 27)
        Spare = @($spare)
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
    # -ForBastion: Azure Bastion richiede una AzureBastionSubnet /26 o maggiore; lo schema a /27 va bene per VNet e VM, non per il Bastion.
    param([Parameter(Mandatory)]$Context, [switch]$ForBastion)
    $vnet = ConvertTo-CidrRange $Context.VNetPrefix
    $subnets = @(
        [pscustomobject]@{ Name='services'; Range=(ConvertTo-CidrRange $Context.ServicesPrefix) }
        [pscustomobject]@{ Name='GatewaySubnet'; Range=(ConvertTo-CidrRange $Context.GatewayPrefix) }
        [pscustomobject]@{ Name='AzureBastionSubnet'; Range=(ConvertTo-CidrRange $Context.BastionPrefix) }
    )
    if ($Context.AksPrefix) { $subnets += [pscustomobject]@{ Name='aks'; Range=(ConvertTo-CidrRange $Context.AksPrefix) } }
    if ($Context.DnsPrefix) { $subnets += [pscustomobject]@{ Name='dns'; Range=(ConvertTo-CidrRange $Context.DnsPrefix) } }
    if ($subnets[1].Range.Prefix -gt 27) { throw 'GatewaySubnet deve essere /27 o maggiore.' }
    if ($ForBastion -and $subnets[2].Range.Prefix -gt 26) {
        throw "AzureBastionSubnet $($Context.BastionPrefix) e' piu piccola di /26, minimo richiesto da Azure Bastion. Indicare una AzureBastionSubnet /26 o maggiore (bastionPrefix) che non si sovrapponga alle altre subnet."
    }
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

function Initialize-ShipyardSubnet {
    <#
    Alloca una subnet solo quando serve: se esiste col nome (o con lo stesso indirizzo) viene riusata, altrimenti nasce con l'indirizzo del piano.
    Il piano propone, la subnet si crea al momento della decisione. Un nome di subnet non si puo' cambiare dopo la creazione.
    Restituisce l'ID ARM.
    #>
    param([Parameter(Mandatory)]$Context, [Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Prefix)
    $group = $Context.NetworkResourceGroup; $vnetName = $Context.VNet
    $list = (Invoke-AzNative -Arguments @('network','vnet','subnet','list','--resource-group',$group,'--vnet-name',$vnetName,'--query','[].{name:name,id:id,prefixes:addressPrefixes,prefix:addressPrefix}','--output','json') -Quiet).Text | ConvertFrom-Json
    $wanted = ConvertTo-CidrRange $Prefix
    foreach ($subnet in @($list)) {
        if ($subnet.name -eq $Name) { Write-Host "Subnet $Name esistente: riuso." -ForegroundColor Green; return [string]$subnet.id }
        foreach ($existing in @(@($subnet.prefixes) + @($subnet.prefix) | Where-Object { $_ })) {
            $range = ConvertTo-CidrRange $existing
            if ($existing -eq $Prefix) { Write-Host "Subnet $($subnet.name) ($Prefix) esistente: riuso." -ForegroundColor Green; return [string]$subnet.id }
            if ($wanted.Start -le $range.End -and $range.Start -le $wanted.End) { throw "Lo spazio $Prefix si sovrappone alla subnet '$($subnet.name)' ($existing): sceglierne un altro." }
        }
    }
    Write-Host "Creo la subnet $Name ($Prefix)." -ForegroundColor Cyan
    Invoke-Az network vnet subnet create --resource-group $group --vnet-name $vnetName --name $Name --address-prefixes $Prefix -o none
    return (Invoke-AzNative -Arguments @('network','vnet','subnet','show','--resource-group',$group,'--vnet-name',$vnetName,'--name',$Name,'--query','id','--output','tsv') -Quiet).Text.Trim()
}

function Resolve-ShipyardVmSubnet {
    <#
    Subnet della VM, scelta tra gli spazi del piano (Get-ShipyardBlockPlan): aks, services, dns oppure spare-<offset>/<prefisso>.
    Se la subnet esiste (per nome o con lo stesso indirizzo) viene riusata; se manca viene materializzata con l'indirizzo del piano.
    Il nome e' proposto (aks, services, dns per gli spazi con nome; il nome della VM per gli spare) e si puo' sostituire con -Name:
    un nome di subnet non si cambia dopo la creazione. Gli indirizzi vengono dalla VNet esistente, quindi vale per qualsiasi famiglia e blocco.
    #>
    param([Parameter(Mandatory)]$Context, [Parameter(Mandatory)][string]$Choice, [string]$Name)
    $group = $Context.NetworkResourceGroup; $vnetName = $Context.VNet
    $vnetPrefix = (Invoke-AzNative -Arguments @('network','vnet','show','--resource-group',$group,'--name',$vnetName,'--query','addressSpace.addressPrefixes[0]','--output','tsv') -Quiet).Text.Trim()
    if ([string]::IsNullOrWhiteSpace($vnetPrefix)) { throw "VNet '$vnetName' non trovata nel resource group '$group': creare prima la VNet con la procedura Azure Network." }
    $isBlock = (ConvertTo-CidrRange $vnetPrefix).Prefix -eq 21
    if ($Choice -in @('aks', 'services', 'dns')) {
        $subnetName = if ([string]::IsNullOrWhiteSpace($Name)) { $Choice } else { $Name.Trim() }
        if ($isBlock) {
            $plan = Get-ShipyardBlockPlan $vnetPrefix
            $prefix = switch ($Choice) { 'aks' { $plan.Aks } 'services' { $plan.Services } 'dns' { $plan.Dns } }
            return Initialize-ShipyardSubnet $Context $subnetName $prefix
        }
        $id = (Invoke-AzNative -Arguments @('network','vnet','subnet','show','--resource-group',$group,'--vnet-name',$vnetName,'--name',$subnetName,'--query','id','--output','tsv') -Quiet).Text.Trim()
        if ([string]::IsNullOrWhiteSpace($id)) { throw "La VNet $vnetPrefix non e' un /21 dello schema: la subnet '$subnetName' va creata a mano." }
        return $id
    }
    if (-not $isBlock) { throw "La VNet $vnetPrefix non e' un /21 dello schema: gli spazi spare non sono definiti." }
    $slot = @((Get-ShipyardBlockPlan $vnetPrefix).Spare | Where-Object { $_.Name -eq $Choice })
    if ($slot.Count -ne 1) { throw "Subnet '$Choice' non prevista. Valori: aks, services, dns, oppure uno spazio libero dello schema (spare-5.0/24, spare-6.0/25, spare-6.128/25, spare-7.0/26, spare-7.64/26, spare-7.128/27)." }
    $subnetName = if ([string]::IsNullOrWhiteSpace($Name)) { $Context.Vm } else { $Name.Trim() }
    return Initialize-ShipyardSubnet $Context $subnetName $slot[0].Cidr
}

function Test-AzResource {
    param([Parameter(Mandatory)][string[]]$Arguments)
    return (Invoke-AzNative -Arguments $Arguments -Quiet).ExitCode -eq 0
}

function Show-NetworkPlan {
    param([Parameter(Mandatory)]$Context, [switch]$ForVm)
    Write-Host "Piano proposto: le subnet nascono solo quando servono. Naming: <project>[<codice>]<ambiente><regione>" -ForegroundColor Cyan
    Write-Host "Project: $($Context.Project) | Ambiente/tag: $($Context.Environment) | Regione: $($Context.Region)"
    Write-Host "Resource group VNet: $($Context.NetworkResourceGroup)$(if ($Context.VNetCode) { " (codice $($Context.VNetCode))" })"
    if ($ForVm) { Write-Host "Resource group VM: $($Context.ComputeResourceGroup)$(if ($Context.VmCode) { " (codice $($Context.VmCode))" })" }
    Write-Host "VNet: $($Context.VNet)$(if ($Context.VNetPrefix) { " [$($Context.VNetPrefix)]" })"
    if ($Context.VNetPrefix) {
        if ($Context.AksPrefix) { Write-Host "  aks: $($Context.AksPrefix)" }
        Write-Host "  services: $($Context.ServicesPrefix)"
        if ($Context.DnsPrefix) { Write-Host "  dns: $($Context.DnsPrefix)" }
        Write-Host "  GatewaySubnet: $($Context.GatewayPrefix)"
        Write-Host "  AzureBastionSubnet: $($Context.BastionPrefix)"
    }
    if (@($Context.Spare).Count -gt 0) { Write-Host "  liberi (per le VM): $(@($Context.Spare | ForEach-Object { $_.Cidr }) -join ', ')" }
    if ($ForVm) { Write-Host "VM: $($Context.Vm)" }
}
