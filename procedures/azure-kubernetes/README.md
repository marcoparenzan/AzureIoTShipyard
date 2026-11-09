# Azure Kubernetes

Cluster Kubernetes locale (WSL + k3s) collegato ad Azure Arc. È il prerequisito di *Azure AIO*.

Operazioni:

- **Prepara host Kubernetes**: distribuzione WSL, cluster k3s e Azure CLI sul computer locale. Lavora solo in locale.
- **Collega il cluster ad Azure Arc**: login (in WSL), resource provider, resource group (esistente o nuovo) e connessione del cluster ad Arc.

Il resource group usa lo stesso parametro (`SHIPYARD_AIO_RESOURCE_GROUP`) di *Azure AIO*, quindi il valore si propaga.

## Implementazione

Lo script è di questa procedura (step 01-07). Login e registrazione dei provider in WSL sono funzioni condivise di `_shared/powershell/Shipyard.Common.ps1` (`Connect-ShipyardWslAzure`, `Register-ShipyardWslProviders`), usate anche dal preambolo di *Azure AIO*.

Assunzione: «Kubernetes» è il cluster k3s su WSL collegato con Arc. Un AKS sarebbe una procedura diversa.

## Verificare k3s (WSL e Windows)

Lo step 02 installa k3s, attende che il nodo sia `Ready` e copia il kubeconfig in `~/.kube/config` dell'utente WSL.

L'operazione facoltativa **Strumenti Kubernetes (k9s)** (step 08, richiede lo step 02) installa k9s in WSL (pacchetto `.deb` dell'ultima release GitHub), copia il kubeconfig su Windows in `%USERPROFILE%\.kube\config` (se ne esiste già uno diverso lo salva in `k3s-<distro>.yaml`) e installa `kubectl` e `k9s` per Windows con winget. Il kubeconfig punta a `https://127.0.0.1:6443`, che WSL2 inoltra a Windows: risponde solo se la distribuzione è accesa, per questo gli step 02 e 08 registrano l'attività pianificata `AzureIoTShipyard-WslKeepAlive-<distro>` (al logon e ogni 5 minuti la riaccende se è stata fermata). Da Windows usare `k9s -A`: il namespace `default` è vuoto.

- In WSL: `wsl -d Ubuntu-26.04 -- kubectl get nodes`, `systemctl status k3s`, `k9s`.
- Da Windows (nuovo terminale): `kubectl get nodes`, `kubectl get pods -A`, `k9s`.

## Distribuzione WSL e WSL assente

*Distribuzione WSL* ha il pulsante Sfoglia: elenca prima le distribuzioni già installate (`wsl --list --quiet`, senza quelle interne di Docker Desktop) e poi quelle installabili (`wsl --list --online`, con il nome esteso). La predefinita è `Ubuntu-26.04`. Se `wsl.exe` non risponde, cioè WSL non è installato, l'elenco propone comunque Ubuntu-26.04, 24.04, 22.04 e Debian, e lo dice. Lo step 01 controlla WSL (con `wsl --status`, perché `wsl --list` fallisce anche quando WSL c'è ma non ha distribuzioni) e la distribuzione: se manca solo la distribuzione la installa con `wsl --install <distro> --no-launch`; se manca WSL installa WSL e la distribuzione (servono i privilegi di amministratore) e si ferma chiedendo di riavviare Windows e rieseguire lo step 01. La prima apertura interattiva di Ubuntu (richiesta di utente e password) non viene mai lanciata, perché bloccherebbe la console Shipyard che non ha un terminale: se l'utente predefinito della distribuzione è ancora root, lo step crea come root l'utente *Utente Linux* (vuoto = nome utente Windows in minuscolo), senza password e con sudo senza password in `/etc/sudoers.d/90-shipyard-<utente>` (gli step 02-07 usano sudo senza terminale), e lo imposta come predefinito in `/etc/wsl.conf`. Se la distribuzione ha già un utente predefinito diverso da root, lo step non la tocca. Non provato su una macchina reale: va collaudato sulla VM Shipyard.

## Resource group AIO dedicato

Il cluster Arc e l'istanza AIO stanno in un resource group dedicato, distinto da quello dell'IoT Hub. Il *Codice AIO* (`SHIPYARD_AIO_CODE`, predefinito `aio`) ne compone il nome `<progetto><codice><ambiente><region>` (per esempio `thing26aiodevuks`) e il tag `code`; la procedura AIO propone lo stesso nome dallo stesso codice. Si può comunque scegliere un resource group esistente con Sfoglia.
