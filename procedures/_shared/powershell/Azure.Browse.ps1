<#
.SYNOPSIS
    Backend PowerShell per i selettori Azure della console Shipyard.
.DESCRIPTION
    Usa Az.Accounts e ARM REST per restituire JSON delimitato da un prefisso.
    L'output informativo (incluso il device-code) rimane visibile all'utente.
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('EnsureLogin', 'Tenants', 'Subscriptions', 'SetSubscription', 'Locations', 'ResourceGroups', 'Resources', 'Subnets', 'Tagged', 'VmSizes', 'VmImages')]
    [string]$Operation,
    [string]$TenantId,
    [string]$SubscriptionId,
    [string]$ResourceType,
    [string]$VnetId,
    [string]$Project,
    [string]$Region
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

function Get-ShipyardRegion {
    # "UK South" / "uksouth" -> "uksouth"; solo lettere minuscole e cifre.
    param([string]$Value)
    $region = ($Value -replace '\s', '').ToLowerInvariant()
    if ($region -notmatch '\A[a-z0-9]{2,40}\z') { throw 'Region obbligatoria e valida (per esempio uksouth).' }
    return $region
}

function Invoke-ShipyardArmGetArray {
    # Gli elenchi di immagini Marketplace sono un array JSON senza il wrapper "value".
    param([Parameter(Mandatory)][string]$Path)
    $uri = Resolve-ShipyardArmUri -Link $Path
    $response = Invoke-AzRestMethod -Method GET -Uri $uri.AbsoluteUri -ErrorAction Stop
    if (-not $response.StatusCode -or [int]$response.StatusCode -lt 200 -or [int]$response.StatusCode -ge 300) { throw "ARM GET fallito: HTTP $($response.StatusCode)." }
    if (-not $response.Content) { return @() }
    return @($response.Content | ConvertFrom-Json -Depth 20)
}

function Get-ShipyardVmPrices {
    # Prezzi pay-as-you-go orari dall'API pubblica Azure Retail Prices (nessuna autenticazione, nessun dato del progetto inviato).
    # Restituisce @{ '<armSkuName>' = @{ Linux = <min>; Windows = <min> } } in EUR; vuoto se l'API non risponde.
    param([Parameter(Mandatory)][string]$Region)
    $prices = @{}
    try {
        $filter = "serviceName eq 'Virtual Machines' and armRegionName eq '$Region' and priceType eq 'Consumption'"
        $uri = "https://prices.azure.com/api/retail/prices?currencyCode='EUR'&`$filter=" + [uri]::EscapeDataString($filter)
        $pages = 0
        while ($uri -and $pages -lt 120) {
            $parsed = $null
            if (-not [uri]::TryCreate($uri, [UriKind]::Absolute, [ref]$parsed) -or $parsed.Scheme -ne 'https' -or $parsed.Host -ine 'prices.azure.com' -or $parsed.UserInfo) { throw 'nextLink fuori da prices.azure.com.' }
            $page = Invoke-RestMethod -Uri $uri -Method Get -TimeoutSec 60 -ErrorAction Stop
            foreach ($item in $page.Items) {
                if (-not $item.armSkuName -or $item.unitPrice -le 0) { continue }
                if ($item.meterName -match 'Spot|Low Priority' -or $item.productName -match 'Cloud Services|Dedicated|Reserved') { continue }
                $os = if ($item.productName -match 'Windows') { 'Windows' } else { 'Linux' }
                if (-not $prices.ContainsKey($item.armSkuName)) { $prices[$item.armSkuName] = @{} }
                $current = $prices[$item.armSkuName][$os]
                if ($null -eq $current -or [double]$item.unitPrice -lt $current) { $prices[$item.armSkuName][$os] = [double]$item.unitPrice }
            }
            $uri = $page.NextPageLink
            $pages++
            if ($pages % 10 -eq 0) { Write-Host "Prezzi: $pages pagine lette..." }
        }
    }
    catch { Write-Warning "Prezzi non disponibili ($($_.Exception.Message)): l'elenco mostra le dimensioni senza costo." }
    return $prices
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
        # Risorse e resource group del progetto, trovati dal tag project (convenzione Get-ShipyardTags): module/code/environment/region servono a scegliere fra piu' candidati.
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
                code = Get-TagValue $item 'code'
                environment = Get-TagValue $item 'environment'
                region = Get-TagValue $item 'region'
            }
        }
    }
    'VmSizes' {
        # Dimensioni disponibili nella region, con vCPU, memoria e costo orario (Linux / Windows) dall'API pubblica Retail Prices.
        if (-not $SubscriptionId) { throw 'SubscriptionId obbligatorio.' }
        $region = Get-ShipyardRegion $Region
        Set-AzContext -SubscriptionId $SubscriptionId -TenantId $TenantId | Out-Null
        $sizes = @(Invoke-ShipyardArmGet -Path "/subscriptions/$SubscriptionId/providers/Microsoft.Compute/locations/$region/vmSizes?api-version=2024-07-01")
        Write-Host "Dimensioni VM in ${region}: $($sizes.Count). Leggo i prezzi (EUR/ora)..."
        $prices = Get-ShipyardVmPrices -Region $region
        foreach ($size in $sizes) {
            $cost = @()
            if ($prices.ContainsKey($size.name)) {
                foreach ($os in 'Linux', 'Windows') {
                    if ($prices[$size.name].ContainsKey($os)) { $cost += ('{0} {1} EUR/h' -f $os, ([double]$prices[$size.name][$os]).ToString('0.####', [cultureinfo]::InvariantCulture)) }
                }
            }
            $details = ('{0} vCPU · {1} GB' -f $size.numberOfCores, ([math]::Round($size.memoryInMB / 1024, 1)).ToString([cultureinfo]::InvariantCulture))
            if ($cost.Count -gt 0) { $details += ' · ' + ($cost -join ' · ') }
            [pscustomobject]@{ name = $size.name; details = $details }
        }
    }
    'VmImages' {
        # Tutte le offer e tutte le SKU dei publisher principali nella region, senza filtri: la ricerca e' nella UI. URN publisher:offer:sku:latest.
        # Letto in parallelo e salvato in una cache per region (3 giorni): per rileggere basta cancellare il file.
        if (-not $SubscriptionId) { throw 'SubscriptionId obbligatorio.' }
        $region = Get-ShipyardRegion $Region
        Set-AzContext -SubscriptionId $SubscriptionId -TenantId $TenantId | Out-Null
        $cacheFile = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) "AzureIoTShipyard\cache\vmimages-$region.json"
        if ((Test-Path -LiteralPath $cacheFile) -and ((Get-Date) - (Get-Item -LiteralPath $cacheFile).LastWriteTime).TotalDays -lt 3) {
            Write-Host "Immagini dalla cache: $cacheFile"
            Get-Content -LiteralPath $cacheFile -Raw | ConvertFrom-Json
        }
        else {
            $secure = (Get-AzAccessToken -ResourceUrl 'https://management.azure.com/' -AsSecureString).Token
            $token = if ($secure -is [securestring]) { ConvertFrom-SecureString -SecureString $secure -AsPlainText } else { [string]$secure }
            $publishers = @('MicrosoftWindowsDesktop', 'MicrosoftVisualStudio', 'MicrosoftWindowsServer', 'MicrosoftSQLServer', 'microsoft-dsvm',
                'Canonical', 'Debian', 'RedHat', 'SUSE', 'OpenLogic', 'oracle', 'almalinux', 'kinvolk', 'cloudera', 'center-for-internet-security-inc')
            $root = "https://management.azure.com/subscriptions/$SubscriptionId/providers/Microsoft.Compute/locations/$region/publishers"
            $crawl = {
                # Legge una lista di URL ARM in parallelo (stesso token, solo management.azure.com); ritenta su 429 e 5xx.
                param([string[]]$Urls, [string]$Bearer)
                $Urls | ForEach-Object -ThrottleLimit 24 -Parallel {
                    $headers = @{ Authorization = "Bearer $using:Bearer" }
                    $outcome = @{ Url = $_; Items = @(); Error = '' }
                    for ($try = 0; $try -lt 5; $try++) {
                        # Invoke-RestMethod consegna un array JSON come un solo oggetto: Invoke-WebRequest + ConvertFrom-Json lo scompone negli elementi.
                        try { $outcome.Items = @((Invoke-WebRequest -Uri $_ -Headers $headers -TimeoutSec 90 -ErrorAction Stop).Content | ConvertFrom-Json -Depth 20); $outcome.Error = ''; break }
                        catch {
                            $code = if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { 0 }
                            # 404 = publisher/offer assente nella region: normale, nessun errore.
                            $outcome.Error = if ($code -eq 404) { '' } else { "HTTP ${code}: $($_.Exception.Message)" }
                            if ($code -eq 429 -or $code -ge 500 -or $code -eq 0) { Start-Sleep -Seconds (2 * ($try + 1)); continue }
                            break
                        }
                    }
                    $outcome
                }
            }
            $api = 'api-version=2024-07-01'
            # Legge gli URL in parallelo; quelli falliti (token, throttling...) vengono ritentati uno alla volta con la sessione Az, e l'errore resta visibile.
            $read = {
                param([string[]]$Urls)
                $results = @(& $crawl $Urls $token)
                $failed = @($results | Where-Object { $_.Error })
                if ($failed.Count -gt 0) {
                    Write-Warning "$($failed.Count) letture parallele non riuscite (prima: $($failed[0].Error)). Riprovo una alla volta..."
                    foreach ($f in $failed) {
                        try { $f.Items = @(Invoke-ShipyardArmGetArray -Path $f.Url); $f.Error = '' }
                        catch { $f.Error = $_.Exception.Message; if ($_.Exception.Message -match 'HTTP 404') { $f.Error = '' } }
                    }
                    $still = @($failed | Where-Object { $_.Error })
                    if ($still.Count -gt 0) { Write-Warning "$($still.Count) letture non riuscite: $($still[0].Error)" }
                }
                $results
            }
            $offerUrls = @($publishers | ForEach-Object { "$root/$([uri]::EscapeDataString($_))/artifacttypes/vmimage/offers?$api" })
            Write-Host "Offer di $($publishers.Count) publisher in ${region}..."
            $offers = foreach ($result in (& $read $offerUrls)) {
                $publisher = [uri]::UnescapeDataString(($result.Url -split '/publishers/')[1].Split('/')[0])
                foreach ($offer in $result.Items) { if ($offer.name) { [pscustomobject]@{ Publisher = $publisher; Offer = $offer.name } } }
            }
            $offers = @($offers)
            Write-Host "Offer trovate: $($offers.Count). Leggo le SKU..."
            foreach ($group in ($offers | Group-Object Publisher | Sort-Object Name)) { Write-Host ("  {0}: {1} offer" -f $group.Name, $group.Count) }
            $skuUrls = @($offers | ForEach-Object { "$root/$([uri]::EscapeDataString($_.Publisher))/artifacttypes/vmimage/offers/$([uri]::EscapeDataString($_.Offer))/skus?$api" })
            $images = [System.Collections.Generic.List[object]]::new()
            $batch = 200
            for ($i = 0; $i -lt $skuUrls.Count; $i += $batch) {
                $slice = $skuUrls[$i..([math]::Min($i + $batch, $skuUrls.Count) - 1)]
                foreach ($result in (& $read $slice)) {
                    $parts = ($result.Url -split '/publishers/')[1] -split '/'
                    $publisher = [uri]::UnescapeDataString($parts[0]); $offerName = [uri]::UnescapeDataString($parts[4])
                    $family = if ($offerName -match 'visualstudio(\d{4})') { "Visual Studio $($Matches[1])" } elseif ($offerName -match '^windows-(10|11)') { "Windows $($Matches[1])" } else { '' }
                    $os = if ($publisher -match '^Microsoft(Windows|VisualStudio|SQL)') { 'Windows' } else { '' }
                    foreach ($sku in $result.Items) {
                        if (-not $sku.name) { continue }
                        $details = (@($os, $family, $publisher, $offerName, $sku.name) | Where-Object { $_ }) -join ' · '
                        $images.Add([pscustomobject]@{ name = "${publisher}:${offerName}:$($sku.name):latest"; details = $details })
                    }
                }
                Write-Host "SKU: $([math]::Min($i + $batch, $skuUrls.Count)) / $($skuUrls.Count) offer lette..."
            }
            Write-Host "Immagini trovate: $($images.Count)."
            foreach ($group in ($images | Group-Object { $_.name.Split(':')[0] } | Sort-Object Name)) { Write-Host ("  {0}: {1} SKU" -f $group.Name, $group.Count) }
            if ($images.Count -eq 0) { throw "Nessuna immagine letta in ${region} (offer trovate: $($offers.Count)). Vedi gli avvisi sopra: sessione Az, permessi sulla subscription o region senza Marketplace." }
            if ($images.Count -gt 0) {
                $null = New-Item -ItemType Directory -Force -Path (Split-Path -Parent $cacheFile)
                ConvertTo-Json -InputObject $images.ToArray() -Depth 4 -Compress -EscapeHandling EscapeNonAscii | Set-Content -LiteralPath $cacheFile -Encoding utf8
            }
            $images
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

# EscapeNonAscii: l'output passa dalla console, che non e' UTF-8 (altrimenti "·" diventa "ú").
$json = ConvertTo-Json -InputObject @($result) -Depth 30 -Compress -EscapeHandling EscapeNonAscii
Write-Output "__AZURE_IOT_SHIPYARD_JSON__$json"
