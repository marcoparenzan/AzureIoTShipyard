<#
.SYNOPSIS
    Procedura Azure VM: NIC privata e VM (Windows o Linux) in una subnet del piano della VNet.
.DESCRIPTION
    Richiede la VNet creata con la procedura Azure Network. Nomi, piano IP e validazione
    arrivano dal contesto condiviso (Shipyard.Network.ps1), lo stesso di Azure Network.
    La password amministrativa e' letta dall'ambiente del processo e non viene mai stampata.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('01','06','07','08','09')][string]$StepId)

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

# La VM non crea la rete: gli indirizzi vengono dalla VNet esistente, non da un piano ricalcolato.
$context = Get-NetworkContext -SkipPlan

$tags = Get-ShipyardTags $context.Project $context.Environment $context.Region 'vm' $context.VmCode
# La VNet e la subnet a cui la VM e' collegata sono metadati: nei tag, non solo nei parametri.
$tags += "vnet=$($context.VNet)"
$tags += "subnet=$(Get-ShipyardValue SHIPYARD_VM_SUBNET -Default 'services' -Optional)"

if ($StepId -eq '06') {
    # aks, services, dns o uno spare-*: se la subnet manca, qui si materializza con l'indirizzo del piano e il nome proposto.
    $subnetId = Resolve-ShipyardVmSubnet $context (Get-ShipyardValue SHIPYARD_VM_SUBNET -Default 'services' -Optional) -Name (Get-ShipyardValue SHIPYARD_VM_SUBNET_NAME -Optional)
    # Ogni VM ha il suo resource group (codice VM nel nome e nel tag code); la VNet resta nel resource group della VNet.
    Initialize-ShipyardResourceGroup -Name $context.ComputeResourceGroup -Location $context.Region -Code $context.VmCode
    if (-not (Test-AzResource @('network','nic','show','--resource-group',$context.ComputeResourceGroup,'--name',$context.Nic))) {
        Invoke-Az network nic create --resource-group $context.ComputeResourceGroup --name $context.Nic --location $context.Region --subnet $subnetId --tags @tags -o none
    }
    return
}

if ($StepId -eq '07') {
    # Nome della VM (risorsa Azure, fino a 64 caratteri) e nome computer (corto): il nome computer di Windows e' limitato a 15 caratteri.
    # Vuoto = come la VM. Da console impostare SHIPYARD_VM_COMPUTER_NAME se il nome della VM e' piu' lungo.
    $computerName = if ([string]::IsNullOrWhiteSpace($context.ComputerName)) { $context.Vm } else { $context.ComputerName.Trim() }
    if ((Get-ShipyardValue SHIPYARD_VM_IMAGE) -match 'Windows' -and $computerName.Length -gt 15) {
        throw "Il nome computer '$computerName' e' di $($computerName.Length) caratteri: il limite per Windows e' 15. Impostare un nome computer piu' corto (parametro 'Nome computer' / SHIPYARD_VM_COMPUTER_NAME)."
    }
    $password = Get-ShipyardValue SHIPYARD_VM_ADMIN_PASSWORD
    if (-not (Test-AzResource @('vm','show','--resource-group',$context.ComputeResourceGroup,'--name',$context.Vm))) {
        # Come per la VPN, l'esecuzione silenziosa impedisce di esporre il segreto.
        $arguments = @('vm','create','--resource-group',$context.ComputeResourceGroup,'--name',$context.Vm,'--location',$context.Region,'--nics',$context.Nic,'--computer-name',$computerName,'--image',(Get-ShipyardValue SHIPYARD_VM_IMAGE),'--size',(Get-ShipyardValue SHIPYARD_VM_SIZE),'--admin-username',(Get-ShipyardValue SHIPYARD_VM_ADMIN_USERNAME),'--admin-password',$password,'--authentication-type','password','--tags') + $tags + @('--output','none')
        $result = Invoke-AzNative -Arguments $arguments -Quiet
        if ($result.ExitCode -ne 0) { throw 'Creazione VM non riuscita; la password non e stata stampata.' }
    }
    Invoke-Az vm show --resource-group $context.ComputeResourceGroup --name $context.Vm --show-details --query '{name:name,powerState:powerState,privateIps:privateIps,publicIps:publicIps}' -o table
    return
}

if ($StepId -eq '08') {
    # IP pubblico per una VM gia' creata: IP Standard statico, collegato alla configurazione IP della NIC. Idempotente.
    if (-not (Test-AzResource @('network','nic','show','--resource-group',$context.ComputeResourceGroup,'--name',$context.Nic))) {
        throw "NIC '$($context.Nic)' non trovata nel resource group '$($context.ComputeResourceGroup)': creare prima la VM."
    }
    $pipTags = Get-ShipyardTags $context.Project $context.Environment $context.Region 'pip' $context.VmCode
    if (-not (Test-AzResource @('network','public-ip','show','--resource-group',$context.ComputeResourceGroup,'--name',$context.VmPublicIp))) {
        Invoke-Az network public-ip create --resource-group $context.ComputeResourceGroup --name $context.VmPublicIp --location $context.Region --sku Standard --allocation-method Static --tags @pipTags -o none
    }
    $ipConfig = (Invoke-AzNative -Arguments @('network','nic','show','--resource-group',$context.ComputeResourceGroup,'--name',$context.Nic,'--query','ipConfigurations[0].name','--output','tsv') -Quiet).Text.Trim()
    $attached = (Invoke-AzNative -Arguments @('network','nic','show','--resource-group',$context.ComputeResourceGroup,'--name',$context.Nic,'--query','ipConfigurations[0].publicIPAddress.id','--output','tsv') -Quiet).Text.Trim()
    if ([string]::IsNullOrWhiteSpace($attached)) {
        Invoke-Az network nic ip-config update --resource-group $context.ComputeResourceGroup --nic-name $context.Nic --name $ipConfig --public-ip-address $context.VmPublicIp -o none
    }
    elseif ($attached.Split('/')[-1] -ne $context.VmPublicIp) {
        throw "La NIC ha gia' un altro IP pubblico ($($attached.Split('/')[-1])): scollegarlo prima o usare quel nome."
    }
    else { Write-Host "L'IP pubblico $($context.VmPublicIp) e' gia' collegato alla NIC." -ForegroundColor Green }
    Invoke-Az network public-ip show --resource-group $context.ComputeResourceGroup --name $context.VmPublicIp --query '{name:name,ip:ipAddress,sku:sku.name,allocation:publicIPAllocationMethod}' -o table
    Write-Host 'Un IP Standard e chiuso finche un gruppo di sicurezza di rete (NSG) non apre la porta: per RDP/SSH aggiungere una regola limitata al proprio indirizzo, non aperta a Internet.' -ForegroundColor Yellow
    return
}

# Verifica in sola lettura della rete e della VM (le risorse VPN e Bastion sono nella verifica di Azure Network).
Show-NetworkPlan $context -ForVm
Invoke-Az network vnet show --resource-group $context.NetworkResourceGroup --name $context.VNet --query '{name:name,prefixes:addressSpace.addressPrefixes,provisioning:provisioningState}' -o table
$result = Invoke-AzNative -Arguments @('vm','show','--resource-group',$context.ComputeResourceGroup,'--name',$context.Vm,'--show-details','--query','{name:name,powerState:powerState,privateIps:privateIps}','--output','table') -Quiet
if ($result.ExitCode -eq 0) { Write-Host $result.Text } else { Write-Host "VM $($context.Vm) non trovata (eseguire prima l'operazione di creazione)." }