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
    [ValidateSet('01', '02', '03', '04', '05', '06', '07', '08')]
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

function Test-WslAvailable {
    # 'wsl --list' fallisce anche quando WSL c'e' ma non ha distribuzioni: 'wsl --status' distingue WSL assente da WSL vuoto.
    $env:WSL_UTF8 = '1'
    try { $null = & wsl --status 2>&1 } catch { return $false }
    return $LASTEXITCODE -eq 0
}

function Get-ShipyardWslUserName {
    # Utente Linux predefinito: parametro esplicito oppure nome utente Windows ridotto alle regole di useradd.
    $name = Get-ShipyardValue SHIPYARD_WSL_USER -Optional
    if ([string]::IsNullOrWhiteSpace($name)) { $name = ($env:USERNAME ?? 'shipyard').ToLowerInvariant() -replace '[^a-z0-9_-]', '' }
    if ($name -notmatch '\A[a-z_][a-z0-9_-]{0,31}\z' -or $name -eq 'root') { throw "Nome utente Linux non valido: '$name'. Usare minuscole, cifre, '_' o '-' (inizia con lettera o '_')." }
    return $name
}

function Initialize-ShipyardWslUser {
    # Sostituisce la prima apertura interattiva (che chiede utente e password e bloccherebbe la console Shipyard):
    # crea l'utente come root, gli da' sudo senza password (gli step successivi usano sudo senza terminale) e lo rende predefinito.
    param([Parameter(Mandatory)][string]$Distro)
    $user = Get-ShipyardWslUserName
    $current = (& wsl -d $Distro -- id -un 2>$null | Out-String).Trim()
    if ($LASTEXITCODE -eq 0 -and $current -and $current -ne 'root') {
        Write-Host "Utente predefinito di ${Distro}: $current. Nessuna azione." -ForegroundColor Green
        return
    }
    Write-Host "Creo l'utente Linux '$user' in $Distro (sudo senza password) e lo imposto come predefinito." -ForegroundColor Cyan
    $q = ConvertTo-BashSingleQuoted $user
    $script = @"
set -e
u=$q
id -u "`$u" >/dev/null 2>&1 || useradd -m -s /bin/bash -G sudo "`$u"
printf '%s ALL=(ALL) NOPASSWD:ALL\n' "`$u" > "/etc/sudoers.d/90-shipyard-`$u"
chmod 0440 "/etc/sudoers.d/90-shipyard-`$u"
visudo -cf "/etc/sudoers.d/90-shipyard-`$u" >/dev/null
touch /etc/wsl.conf
if grep -q '^\[user\]' /etc/wsl.conf; then sed -i "/^\[user\]/,/^\[/{s/^default=.*/default=`$u/}" /etc/wsl.conf; grep -q '^default=' /etc/wsl.conf || sed -i "/^\[user\]/a default=`$u" /etc/wsl.conf
else printf '\n[user]\ndefault=%s\n' "`$u" >> /etc/wsl.conf; fi
"@ -replace "`r", ''
    # Base64: lo script multilinea con virgolette attraversa la riga di comando di wsl.exe senza problemi di quoting.
    $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($script))
    & wsl -d $Distro -u root -- bash -c "echo $encoded | base64 -d | bash"
    if ($LASTEXITCODE -ne 0) { throw "Creazione dell'utente Linux fallita: exit code $LASTEXITCODE." }
    # wsl.conf viene letto all'avvio: si riavvia la distribuzione e, se il comando esiste, si imposta l'utente anche lato Windows.
    & wsl --manage $Distro --set-default-user $user 2>&1 | Out-Null
    & wsl --terminate $Distro 2>&1 | Out-Null
    $check = (& wsl -d $Distro -- id -un 2>$null | Out-String).Trim()
    if ($check -ne $user) { throw "L'utente predefinito di $Distro e' '$check' invece di '$user'." }
    Write-Host "Utente predefinito di ${Distro}: $user." -ForegroundColor Green
}

function Invoke-Step01 {
    # WSL e distribuzione che ospitera' il nodo Kubernetes: installa quello che manca, non tocca quello che c'e'.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    $wslAvailable = Test-WslAvailable
    $installed = if ($wslAvailable) { Get-WslInstalledDistros } else { $null }
    if ($null -ne $installed -and $installed -contains $distro) {
        Write-Host "La distribuzione $distro e' gia' installata." -ForegroundColor Green
        Initialize-ShipyardWslUser -Distro $distro
        return
    }
    if (-not $wslAvailable) { Write-Host 'WSL non risulta installato: lo installo insieme alla distribuzione. Servono i privilegi di amministratore.' -ForegroundColor Yellow }
    else { Write-Host "WSL e' presente ma la distribuzione $distro manca: la installo." -ForegroundColor Cyan }
    # --no-launch: niente prima apertura interattiva (richiesta di utente e password), l'utente lo crea Initialize-ShipyardWslUser.
    & wsl --install $distro --no-launch
    if ($LASTEXITCODE -ne 0) { throw "Installazione WSL fallita: $LASTEXITCODE. Verificare di aver avviato l'applicazione come amministratore e che il nome '$distro' sia tra quelli di 'wsl --list --online'." }
    if (-not $wslAvailable) {
        throw "WSL e la distribuzione $distro sono stati installati: riavviare Windows e rieseguire lo step 01, che completera' la creazione dell'utente Linux."
    }
    Initialize-ShipyardWslUser -Distro $distro
}

function Invoke-WslScript {
    # Script bash multilinea passato in base64: wsl.exe espande i '$' della riga di comando prima di bash, cosi' invece arrivano intatti.
    param([Parameter(Mandatory)][string]$Distro, [Parameter(Mandatory)][string]$Script)
    $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($Script -replace "`r", '')))
    & wsl -d $Distro -- bash -lc "echo $encoded | base64 -d | bash"
    if ($LASTEXITCODE -ne 0) { throw "Il comando WSL ha restituito exit code $LASTEXITCODE." }
}

function Install-ShipyardWindowsKubeTools {
    # kubectl e k9s anche su Windows (winget), per guardare il cluster k3s senza entrare in WSL. Non blocca lo step se winget manca.
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) { Write-Host 'winget non disponibile: kubectl e k9s per Windows non installati.' -ForegroundColor Yellow; return }
    foreach ($tool in @(@{ Command = 'kubectl'; Id = 'Kubernetes.kubectl' }, @{ Command = 'k9s'; Id = 'Derailed.k9s' })) {
        if (Get-Command $tool.Command -ErrorAction SilentlyContinue) { Write-Host "$($tool.Command) per Windows gia' presente." -ForegroundColor Green; continue }
        Write-Host "Installo $($tool.Command) per Windows (winget $($tool.Id))." -ForegroundColor Cyan
        & winget install --id $tool.Id -e --silent --accept-package-agreements --accept-source-agreements --disable-interactivity
        if ($LASTEXITCODE -ne 0) { Write-Host "Installazione di $($tool.Command) per Windows fallita (winget $LASTEXITCODE): proseguo." -ForegroundColor Yellow }
    }
}

function Export-ShipyardKubeconfigToWindows {
    # WSL2 inoltra localhost: il kubeconfig di k3s (server https://127.0.0.1:6443) funziona cosi' com'e' anche da Windows.
    # Non sovrascrive un kubeconfig Windows diverso: in quel caso salva a parte e indica come usarlo.
    param([Parameter(Mandatory)][string]$Distro)
    $content = ((& wsl -d $Distro -- cat /etc/rancher/k3s/k3s.yaml) -join "`n") + "`n"
    if ($LASTEXITCODE -ne 0 -or $content -notmatch 'apiVersion') { throw "Impossibile leggere /etc/rancher/k3s/k3s.yaml da $Distro." }
    $kubeDirectory = Join-Path $HOME '.kube'
    New-Item -ItemType Directory -Force $kubeDirectory | Out-Null
    $target = Join-Path $kubeDirectory 'config'
    if ((Test-Path $target) -and ([IO.File]::ReadAllText($target) -ne $content)) {
        $target = Join-Path $kubeDirectory "k3s-$Distro.yaml"
        Write-Host "Esiste gia' un kubeconfig Windows diverso: quello di k3s e' in $target (usare `$env:KUBECONFIG = '$target')." -ForegroundColor Yellow
    }
    [IO.File]::WriteAllText($target, $content, [Text.UTF8Encoding]::new($false))
    Write-Host "Kubeconfig per Windows: $target" -ForegroundColor Green
}

function Set-ShipyardWindowsK9sDefaults {
    # k9s per Windows apre di default il namespace 'default' (vuoto con k3s) o la vista dei contesti: sembra che il cluster non si veda.
    # Si fa aprire sui pod di tutti i namespace per il contesto 'default' del kubeconfig di k3s.
    $file = Join-Path $env:LOCALAPPDATA 'k9s\clusters\default\default\config.yaml'
    New-Item -ItemType Directory -Force (Split-Path $file) | Out-Null
    $content = "k9s:`n  cluster: default`n  namespace:`n    active: all`n    lockFavorites: false`n    favorites:`n      - all`n      - default`n  view:`n    active: pods`n  featureGates:`n    nodeShell: false`n  proxy: null`n"
    [IO.File]::WriteAllText($file, $content, [Text.UTF8Encoding]::new($false))
    Write-Host "k9s per Windows: apertura sui pod di tutti i namespace ($file)." -ForegroundColor Green
}

function Register-ShipyardWslKeepAlive {
    # WSL ferma la distribuzione dopo pochi secondi senza processi collegati (instanceIdleTimeout/vmIdleTimeout in .wslconfig non bastano):
    # k3s e gli agenti Arc muoiono e Azure vede il cluster offline (nessun connectivityStatus, 'az iot ops init' fallisce con KeyError).
    # Un wsl.exe sempre collegato la tiene accesa: attivita' pianificata dell'utente, avviata al logon e subito, senza finestra.
    # Il trigger si ripete ogni 5 minuti (IgnoreNew se gia' in esecuzione): se la distribuzione viene fermata dopo il logon
    # (wsl --terminate/--shutdown, aggiornamento di WSL) il wsl.exe termina e l'attivita' la riaccende, senza attendere un nuovo logon.
    param([Parameter(Mandatory)][string]$Distro)
    $taskName = "AzureIoTShipyard-WslKeepAlive-$Distro"
    $action = New-ScheduledTaskAction -Execute 'wsl.exe' -Argument "-d $Distro --exec sleep infinity"
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"
    $trigger.Repetition = (New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 5)).Repetition
    $principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive -RunLevel Limited
    $settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -Hidden -StartWhenAvailable
    Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Description 'Tiene accesa la distribuzione WSL che ospita k3s (Azure IoT Shipyard).' -Force | Out-Null
    if ((Get-ScheduledTask -TaskName $taskName).State -ne 'Running') { Start-ScheduledTask -TaskName $taskName }
    Write-Host "WSL: attivita' pianificata '$taskName' attiva: la distribuzione resta accesa, cosi' k3s e Arc restano online." -ForegroundColor Cyan
}
function Invoke-Step02 {
    # Installa k3s in WSL, attende che il nodo sia Ready e lascia il kubeconfig all'utente WSL.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    Invoke-WslBash -Distro $distro -Command 'curl -sfL https://get.k3s.io | INSTALL_K3S_EXEC="--write-kubeconfig-mode 644" sh -'
    Invoke-WslScript -Distro $distro -Script @'
set -e
# L'installer dichiara di abilitare il servizio, ma dopo un riavvio di WSL k3s puo' risultare disabled e fermo (nessun cluster,
# Arc offline): si abilita e si avvia esplicitamente e si verifica.
sudo systemctl enable --now k3s
if [ "$(systemctl is-enabled k3s)" != "enabled" ]; then echo "Il servizio k3s non risulta abilitato all'avvio." >&2; exit 5; fi
echo "Attendo che il nodo k3s sia Ready..."
for i in $(seq 1 60); do kubectl get nodes 2>/dev/null | grep -q ' Ready ' && break; sleep 5; done
kubectl get nodes
mkdir -p ~/.kube
cp /etc/rancher/k3s/k3s.yaml ~/.kube/config
chmod 600 ~/.kube/config
'@
    Register-ShipyardWslKeepAlive -Distro $distro
}

function Invoke-Step08 {
    # Strumenti facoltativi: k9s in WSL, kubeconfig su Windows, kubectl e k9s per Windows.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    Invoke-WslScript -Distro $distro -Script @'
set -e
if ! test -r /etc/rancher/k3s/k3s.yaml; then echo "k3s non trovato in WSL: eseguire prima lo step 02." >&2; exit 3; fi
mkdir -p ~/.kube
cp /etc/rancher/k3s/k3s.yaml ~/.kube/config
chmod 600 ~/.kube/config
if command -v k9s >/dev/null; then
  echo "k9s gia' presente in WSL."
else
  echo "Installo k9s in WSL."
  curl -fsSL -o /tmp/k9s.deb "https://github.com/derailed/k9s/releases/latest/download/k9s_linux_$(dpkg --print-architecture).deb"
  sudo dpkg -i /tmp/k9s.deb >/dev/null
  rm -f /tmp/k9s.deb
fi
k9s version --short | head -1
'@
    Export-ShipyardKubeconfigToWindows -Distro $distro
    Install-ShipyardWindowsKubeTools
    Set-ShipyardWindowsK9sDefaults
    # Da Windows il cluster si vede solo se la distribuzione e' accesa: si (ri)registra il keep-alive anche qui.
    Register-ShipyardWslKeepAlive -Distro $distro
    Write-Host "Da Windows: 'k9s -A' (tutti i namespace; 'default' e' vuoto) oppure 'kubectl get pods -A'." -ForegroundColor Cyan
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
    Assert-ShipyardAioRegion -Region $region -Distro $distro
    Invoke-WslAz -Distro $distro group create --name $group --location $region --tags @tags
}

function Wait-ShipyardK3sApi {
    # Se WSL e' ferma, il primo comando la riaccende ma k3s impiega decine di secondi a esporre l'API su 127.0.0.1:6443:
    # senza attesa 'connectedk8s connect' fallisce con 'Connection refused' (AZK8S0202).
    param([Parameter(Mandatory)][string]$Distro, [int]$TimeoutSeconds = 240)
    Invoke-WslScript -Distro $Distro -Script @"
echo "Attendo che l'API di k3s risponda (max $TimeoutSeconds s)..."
end=`$((SECONDS + $TimeoutSeconds))
until kubectl get nodes 2>/dev/null | grep -q ' Ready '; do
  if [ `$SECONDS -ge `$end ]; then echo "k3s non risponde: eseguire prima lo step 02 e verificare 'systemctl status k3s' in WSL." >&2; exit 4; fi
  sleep 3
done
kubectl get nodes
"@
}

function Invoke-Step07 {
    # Connette k3s ad Azure Arc e abilita le funzionalità richieste da workload identity.
    $distro = Get-ShipyardValue SHIPYARD_WSL_DISTRO
    Wait-ShipyardK3sApi -Distro $distro
    $cluster = Get-ShipyardValue SHIPYARD_AIO_CLUSTER_NAME
    $group = Get-ShipyardValue SHIPYARD_AIO_RESOURCE_GROUP
    $region = Get-ShipyardValue SHIPYARD_REGION
    $correlationId = [guid]::NewGuid().Guid
    # Il cluster Arc fissa la regione dell'estensione AIO: in una regione non supportata 'az iot ops create' fallirebbe molto dopo.
    Assert-ShipyardAioRegion -Region $region -Distro $distro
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
    '08' { Invoke-Step08 }
}