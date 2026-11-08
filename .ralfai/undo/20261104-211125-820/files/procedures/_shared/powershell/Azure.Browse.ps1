<#
.SYNOPSIS
    Backend PowerShell per i selettori Azure della console Shipyard.
.DESCRIPTION
    Usa Az.Accounts e ARM REST per restituire JSON delimitato da un prefisso.
    L'output informativo (incluso il device-code) rimane visibile all'utente.
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('EnsureLogin', 'Tenants', 'Subscriptions', 'SetSubscription', 'Locations', 'ResourceGroups', 'Resources')]
    [string]$Operation,
    [string]$TenantId,
    [string]$SubscriptionId,
    [string]$ResourceType
)

$ErrorActionPreference = 'Stop'
$WarningPreference = 'Continue'

if (-not (Get-Module -ListAvailable -Name Az.Accounts)) {
    throw "Modulo Az.Accounts non installato. Eseguire: Install-Module Az.Accounts -Scope CurrentUser"
}
Import-Module Az.Accounts -ErrorAction Stop

# Az.Accounts 4.x/12.x introduced an interactive tenant/subscription picker in
# Connect-AzAccount. Shipyard owns that selection and this script is launched
# as a child process, so the Az picker must never read from the console. Keep
# the change local to this PowerShell process and leave the user's Az settings
# untouched.
Update-AzConfig -LoginExperienceV2 Off -Scope Process -Confirm:$false | Out-Null

function Connect-ShipyardAzure {
    # Valida anche il token ARM: un contesto presente ma scaduto non è sufficiente.
    param([string]$RequestedTenantId)
    $context = Get-AzContext -ErrorAction SilentlyContinue
    $requiresLogin = -not $context -or ($RequestedTenantId -and $context.Tenant.Id -ne $RequestedTenantId)
    if (-not $requiresLogin) {
        try {
            Get-AzAccessToken -ResourceUrl 'https://management.azure.com/' -AsSecureString -ErrorAction Stop | Out-Null
        }
        catch {
            $requiresLogin = $true
        }
    }
    if ($requiresLogin) {
        Clear-AzContext -Scope Process -Force -ErrorAction SilentlyContinue
        $parameters = @{}
        if ($RequestedTenantId) { $parameters.Tenant = $RequestedTenantId }
        Write-Information 'Autenticazione Azure tramite device-code...' -InformationAction Continue
        Connect-AzAccount @parameters -UseDeviceAuthentication -ErrorAction Stop | Out-Null
        $context = Get-AzContext
    }
    return $context
}

function Invoke-ShipyardArmGet {
    # Riduce le risposte ARM alla collection value usata dai selettori.
    param([Parameter(Mandatory)][string]$Path)
    $response = Invoke-AzRestMethod -Method GET -Path $Path
    if (-not $response.Content) { return @() }
    return ($response.Content | ConvertFrom-Json -Depth 30).value
}

$result = switch ($Operation) {
    # Ogni ramo restituisce oggetti semplici e stabili; la UI decide come
    # presentarli e quale proprietà usare come valore effettivo.
    'EnsureLogin' {
        $context = Connect-ShipyardAzure
        [pscustomobject]@{
            tenantId = $context.Tenant.Id
            subscriptionId = $context.Subscription.Id
            subscriptionName = $context.Subscription.Name
            accountName = $context.Account.Id
        }
    }
    'Tenants' {
        Connect-ShipyardAzure | Out-Null
        Invoke-ShipyardArmGet -Path '/tenants?api-version=2022-12-01' |
            Select-Object tenantId, displayName, defaultDomain
    }
    'Subscriptions' {
        if (-not $TenantId) { throw 'TenantId obbligatorio per elencare le subscription.' }
        Connect-ShipyardAzure -RequestedTenantId $TenantId | Out-Null
        Get-AzSubscription -TenantId $TenantId | Select-Object @{
            Name = 'id'; Expression = { $_.Id }
        }, @{
            Name = 'name'; Expression = { $_.Name }
        }, @{
            Name = 'state'; Expression = { [string]$_.State }
        }, @{
            Name = 'tenantId'; Expression = { $_.TenantId }
        }
    }
    'SetSubscription' {
        if (-not $SubscriptionId) { throw 'SubscriptionId obbligatorio.' }
        Set-AzContext -SubscriptionId $SubscriptionId -TenantId $TenantId | Out-Null
        $context = Get-AzContext
        [pscustomobject]@{ id = $context.Subscription.Id; name = $context.Subscription.Name }
    }
    'Locations' {
        if (-not $SubscriptionId) { throw 'SubscriptionId obbligatorio.' }
        Set-AzContext -SubscriptionId $SubscriptionId -TenantId $TenantId | Out-Null
        Invoke-ShipyardArmGet -Path "/subscriptions/$SubscriptionId/locations?api-version=2022-12-01" |
            Select-Object name, displayName, regionalDisplayName
    }
    'ResourceGroups' {
        if (-not $SubscriptionId) { throw 'SubscriptionId obbligatorio.' }
        Set-AzContext -SubscriptionId $SubscriptionId -TenantId $TenantId | Out-Null
        Invoke-ShipyardArmGet -Path "/subscriptions/$SubscriptionId/resourcegroups?api-version=2021-04-01" |
            Select-Object name, location, id
    }
    'Resources' {
        if (-not $SubscriptionId) { throw 'SubscriptionId obbligatorio.' }
        Set-AzContext -SubscriptionId $SubscriptionId -TenantId $TenantId | Out-Null
        $path = "/subscriptions/$SubscriptionId/resources?api-version=2021-04-01"
        if ($ResourceType) {
            $filter = [uri]::EscapeDataString("resourceType eq '$ResourceType'")
            $path += "&`$filter=$filter"
        }
        Invoke-ShipyardArmGet -Path $path |
            Select-Object name, type, location, id
    }
}

$json = ConvertTo-Json -InputObject @($result) -Depth 30 -Compress
Write-Output "__AZURE_IOT_SHIPYARD_JSON__$json"
