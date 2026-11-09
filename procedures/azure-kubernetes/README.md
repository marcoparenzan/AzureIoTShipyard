# Azure Kubernetes

Cluster Kubernetes locale (WSL + k3s) collegato ad Azure Arc. È il prerequisito di *Azure AIO*.

Operazioni:

- **Prepara host Kubernetes**: distribuzione WSL, cluster k3s e Azure CLI sul computer locale. Lavora solo in locale.
- **Collega il cluster ad Azure Arc**: login (in WSL), resource provider, resource group (esistente o nuovo) e connessione del cluster ad Arc.

Il resource group usa lo stesso parametro (`SHIPYARD_AIO_RESOURCE_GROUP`) di *Azure AIO*, quindi il valore si propaga.

## Implementazione

Lo script è di questa procedura (step 01-07). Login e registrazione dei provider in WSL sono funzioni condivise di `_shared/powershell/Shipyard.Common.ps1` (`Connect-ShipyardWslAzure`, `Register-ShipyardWslProviders`), usate anche dal preambolo di *Azure AIO*.

Assunzione: «Kubernetes» è il cluster k3s su WSL collegato con Arc. Un AKS sarebbe una procedura diversa.

## Distribuzione WSL e WSL assente

*Distribuzione WSL* ha il pulsante Sfoglia: elenca prima le distribuzioni già installate (`wsl --list --quiet`, senza quelle interne di Docker Desktop) e poi quelle installabili (`wsl --list --online`, con il nome esteso). La predefinita è `Ubuntu-26.04`. Se `wsl.exe` non risponde, cioè WSL non è installato, l'elenco propone comunque Ubuntu-26.04, 24.04, 22.04 e Debian, e lo dice. Lo step 01 controlla WSL e la distribuzione: se la distribuzione c'è non fa nulla; se manca solo quella la installa; se manca WSL installa WSL e la distribuzione (servono i privilegi di amministratore) e si ferma chiedendo di riavviare Windows, completare la prima apertura della distribuzione (utente e password) e rieseguire gli step. Non provato su una macchina reale: va collaudato sulla VM Shipyard.

## Resource group AIO dedicato

Il cluster Arc e l'istanza AIO stanno in un resource group dedicato, distinto da quello dell'IoT Hub. Il *Codice AIO* (`SHIPYARD_AIO_CODE`, predefinito `aio`) ne compone il nome `<progetto><codice><ambiente><region>` (per esempio `thing26aiodevuks`) e il tag `code`; la procedura AIO propone lo stesso nome dallo stesso codice. Si può comunque scegliere un resource group esistente con Sfoglia.
