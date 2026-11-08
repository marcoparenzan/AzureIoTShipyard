<#
.SYNOPSIS
    Backend PowerShell per i selettori Azure della console Shipyard.
.DESCRIPTION
    Usa Az.Accounts e ARM REST per restituire JSON delimitato da un prefisso.
    L'output informativo (incluso il device-code) rimane visibile all'utente.
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('EnsureLogin', 'Tenants', 'Subscriptions', 'SetSubscription', 'Locations', 'ResourceGroups', 'Resources', 'Subnets', 'Tagged')]
    [string]$Operation,
    [string]$TenantId,
    [string]$SubscriptionId,
    [string]$ResourceType,
    [string]$VnetId,
    [string]$Project
)

$ErrorActionPreference = 'Stop'
$WarningPreference = 'Continue'

# Validate before loading modules or starting any authentication process.
if ($Operation -eq 'Subnets') {
    $subscriptionGuid = [guid]::Empty
    if (-not [guid]::TryParseExact($SubscriptionId, 'D', [ref]$subscriptionGuid)) {
        throw 'SubscriptionId deve essere un GUID.'
    }
    $segments = $VnetId.Split('/')
    if ($segments.Length -ne 9 -or $segments[0] -ne '' -or $segments[1] -ine 'subscriptions' -or
        $segments[2] -ine $SubscriptionId -or $segments[3] -ine 'resourceGroups' -or
        $segments[5] -ine 'providers' -or $segments[6] -ine 'Microsoft.Network' -or
        $segments[7] -ine 'virtualNetworks' -or
        $segments[4] -notmatch '\A[A-Za-z0-9_.()-]+\z' -or $segments[4] -in @('.', '..') -or
        $segments[8] -notmatch '\A[A-Za-z0-9_.()-]+\z' -or $segments[8] -in @('.', '..')) {
        throw 'VnetId deve essere un ARM ID virtualNetwork della subscription selezionata.'
    }
}

if ($Operation -eq 'Tagged' -and $Project -notmatch '\A[A-Za-z0-9 _.()-]+\z') {
    throw 'Project non valido per la ricerca per tag.'
}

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

function Resolve-ShipyardArmUri {
    param([Parameter(Mandatory)][string]$Link)
    # Never send the ARM credentials to a nextLink-controlled host.
    if ($Link -match '[\\\x00-\x20]' -or $Link.StartsWith('//')) { throw 'ARM nextLink non valido.' }
    $uri = $null
    if ($Link.StartsWith('/')) { $Link = 'https://management.azure.com' + $Link }
    if (-not [uri]::TryCreate($Link, [UriKind]::Absolute, [ref]$uri) -or
        $uri.Scheme -ne 'https' -or $uri.Host -ine 'management.azure.com' -or
        $uri.Port -ne 443 -or $uri.UserInfo -or $uri.Fragment) {
        throw 'ARM nextLink deve rimanere su https://management.azure.com.'
    }
    return $uri
}

function Invoke-ShipyardArmGet {
    param([Parameter(Mandatory)][string]$Path)
    $records = [System.Collections.Generic.List[object]]::new()
    $visited = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $link = $Path
    while ($link) {
        $uri = Resolve-ShipyardArmUri -Link $link
        if (-not $visited.Add($uri.AbsoluteUri) -or $visited.Count -gt 10000) { throw 'ARM pagination loop/limit.' }
        $response = Invoke-AzRestMethod -Method GET -Uri $uri.AbsoluteUri -ErrorAction Stop
        if (-not $response.StatusCode -or [int]$response.StatusCode -lt 200 -or [int]$response.StatusCode -ge 300) {
            throw "ARM GET fallito: HTTP $($response.StatusCode)."
        }
        if (-not $response.Content) { throw 'ARM collection content mancante.' }
        $document = $response.Content | ConvertFrom-Json -Depth 100 -ErrorAction Stop
        if (-not $document -or -not $document.PSObject.Properties['value'] -or $document.value -isnot [array]) {
            throw 'ARM collection value non valida.'
        }
        foreach ($record in $document.value) { $records.Add($record) }
        $link = $null
        if ($document.PSObject.Properties['nextLink'] -and $null -ne $document.nextLink) {
            if ($document.nextLink -isnot [string]) { throw 'ARM nextLink non valido.' }
            $link = $document.nextLink
        }
    }
    # Emit nothing until every page succeeds: no incomplete selector results.
    return $records.ToArray()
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
    'Subnets' {
        Set-AzContext -SubscriptionId $SubscriptionId -TenantId $TenantId | Out-Null
        $subnets = @(Invoke-ShipyardArmGet -Path "$VnetId/subnets?api-version=2024-05-01")
        foreach ($subnet in $subnets) {
            $prefix = "$VnetId/subnets/"
            if (-not $subnet.id -or -not $subnet.id.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
                throw 'Subnet ARM ID non valido nella risposta Azure.'
            }
            $name = $subnet.id.Substring($prefix.Length)
            if ($name -notmatch '\A[A-Za-z0-9_.()-]+\z' -or $name -in @('.', '..')) { throw 'Subnet ARM ID non valido.' }
        }
        $subnets | Select-Object name, id, @{
            Name = 'addressPrefix'; Expression = {
                if ($_.properties.addressPrefix) { $_.properties.addressPrefix }
                else { $_.properties.addressPrefixes -join ', ' }
            }
        }
    }
    'Tagged' {
        # Risorse e resource group del progetto, trovati dal tag project (convenzione Get-ShipyardTags): module/environment/region servono a scegliere fra piu' candidati.
        if (-not $SubscriptionId) { throw 'SubscriptionId obbligatorio.' }
        Set-AzContext -SubscriptionId $SubscriptionId -TenantId $TenantId | Out-Null
        $filter = [uri]::EscapeDataString("tagName eq 'project' and tagValue eq '$Project'")
        $groups = @(Invoke-ShipyardArmGet -Path "/subscriptions/$SubscriptionId/resourcegroups?api-version=2021-04-01&`$filter=$filter")
        $items = @(Invoke-ShipyardArmGet -Path "/subscriptions/$SubscriptionId/resources?api-version=2021-04-01&`$filter=$filter")
        function Get-TagValue($item, $name) {
            if ($item.PSObject.Properties['tags'] -and $item.tags -and $item.tags.PSObject.Properties[$name]) { [string]$item.tags.$name } else { '' }
        }
        foreach ($item in @($groups) + @($items)) {
            [pscustomobject]@{
                name = $item.name
                type = if ($item.PSObject.Properties['type'] -and $item.type) { $item.type } else { 'Microsoft.Resources/resourceGroups' }
                location = $item.location
                id = $item.id
                module = Get-TagValue $item 'module'
                environment = Get-TagValue $item 'environment'
                region = Get-TagValue $item 'region'
            }
        }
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
