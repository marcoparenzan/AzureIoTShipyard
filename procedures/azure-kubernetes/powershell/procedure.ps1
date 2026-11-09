<#
.SYNOPSIS
    Procedura Azure Kubernetes: WSL, k3s e collegamento ad Azure Arc.
.DESCRIPTION
    Windows ospita la console; WSL contiene k3s e gli strumenti Linux. Gli step 04 e 05
    (login e provider) usano le funzioni condivise di Shipyard.Common.ps1, le stesse del
    preambolo della procedura Azure AIO.
#>
param(
    [Parameter(Mandatory)]
    [ValidateSet('01', '02', '03', '04', '05', '06', '07')]
    [string]$StepId
)

$env:SHIPYARD_STEP_ID = $StepId
. (Join-Path $PSScriptRoot '..\..\_shared\powershell\Shipyard.Common.ps1')

function Get-WslInstalledDistros {
    # wsl.exe scrive in UTF-16 (o UTF-8 con WSL_UTF8=1): si prova con WSL_UTF8 e si ripuliscono i NUL se serve. $null se WSL non risponde.
    $env:WSL_UTF8 = '1'
    try { $text = (& wsl --list --quiet 2>&1) -join "`n" } catch { return $null }
    if ($LASTEXITCODE -ne 0) { return $null }
    return @(($text -replace "`0", '') -split "[`r`n]+" | ForEach-Object { $_.Trim() } | Where-Object { $_ -and $_ -notlike 'docker-desktop*' })
}

function Invoke-Step01 {
    # WSL e distribuzione che ospitera' il nodo Kubernetes: installa quello che manca, non tocca quello che c'e'.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $installed = Get-WslInstalledDistros
    if ($null -ne $installed -and $installed -contains $distro) {
        Write-Host "La distribuzione $distro e' gia' installata: nessuna azione." -ForegroundColor Green
        return
    }
    if ($null -eq $installed) { Write-Host 'WSL non risulta installato (o non risponde): lo installo insieme alla distribuzione. Servono i privilegi di amministratore.' -ForegroundColor Yellow }
    else { Write-Host "WSL e' presente ma la distribuzione $distro manca: la installo." -ForegroundColor Cyan }
    & wsl --install $distro
    if ($LASTEXITCODE -ne 0) { throw "Installazione WSL fallita: $LASTEXITCODE. Verificare di aver avviato l'applicazione come amministratore e che il nome '$distro' sia tra quelli di 'wsl --list --online'." }
    if ($null -eq $installed) {
        throw "WSL e la distribuzione $distro sono stati installati: riavviare Windows, completare la prima apertura della distribuzione (utente e password) e rieseguire gli step."
    }
}

function Invoke-Step02 {
    # Installa k3s in WSL e attende che il cluster locale diventi interrogabile.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    Invoke-WslBash -Distro $distro -Command 'curl -sfL https://get.k3s.io | INSTALL_K3S_EXEC="--write-kubeconfig-mode 644" sh -'
}

function Invoke-Step03 {
    # Installa Azure CLI nello stesso ambiente Linux usato dagli step AIO.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    Invoke-WslBash -Distro $distro -Command 'curl -sL https://aka.ms/InstallAzureCLIDeb | sudo bash'
    Invoke-WslAz -Distro $distro config set extension.use_dynamic_install=yes_without_prompt
}

function Invoke-Step04 { Connect-ShipyardWslAzure }

function Invoke-Step05 { Register-ShipyardWslProviders }

function Invoke-Step06 {
    # Crea il resource group che contiene le risorse cloud del laboratorio.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $region = Get-ShipyardValue SHIPYARD_REGION
    $project = Get-ShipyardValue SHIPYARD_PROJECT_NAME
    $environment = Get-ShipyardEnvironmentName
    $tags = Get-ShipyardTags $project $environment $region '' (Get-ShipyardValue SHIPYARD_AIO_CODE -Optional)
    Invoke-WslAz -Distro $distro group create --name $group --location $region --tags @tags
}

function Invoke-Step07 {
    # Connette k3s ad Azure Arc e abilita le funzionalità richieste da workload identity.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $cluster = Get-ShipyardValue SHIPYARD_AIO_CLUSTER_NAME
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $region = Get-ShipyardValue SHIPYARD_REGION
    $correlationId = [guid]::NewGuid().Guid
    Invoke-WslAz -Distro $distro extension add --upgrade --name connectedk8s
    Invoke-WslAz -Distro $distro connectedk8s connect --name $cluster --resource-group $group --location $region --kube-config /etc/rancher/k3s/k3s.yaml --correlation-id $correlationId --tags 'Datacenter=My House' 'CountryOrRegion=Italy' --enable-oidc-issuer --enable-workload-identity
    Invoke-WslAz -Distro $distro connectedk8s update --name $cluster --resource-group $group --kube-config /etc/rancher/k3s/k3s.yaml --enable-oidc-issuer --enable-workload-identity
}

switch ($StepId) {
    '01' { Invoke-Step01 }
    '02' { Invoke-Step02 }
    '03' { Invoke-Step03 }
    '04' { Invoke-Step04 }
    '05' { Invoke-Step05 }
    '06' { Invoke-Step06 }
    '07' { Invoke-Step07 }
}