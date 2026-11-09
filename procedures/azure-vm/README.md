# Azure VM

VM Windows privata nella subnet `services` della VNet del progetto. Richiede la VNet creata con la procedura *Azure Network*, e il resource group delle VM (esistente o nuovo; vuoto = nome composto `<progetto><ambiente><region>`).

Operazioni: crea (NIC privata + VM) e verifica. La VM va nella subnet `services` oppure in uno degli **spazi liberi** (spare) della VNet: scegliendone uno la subnet viene creata solo se manca, col nome della VM e con l'indirizzo dello schema (vedi *Azure Network*). La password amministrativa è un segreto: non viene mai salvata né scritta nei log.

## Implementazione

Lo script è di questa procedura (step 01, 06, 07, 09). Nomi, piano IP e validazione arrivano dal contesto di rete condiviso, `_shared/powershell/Shipyard.Network.ps1`, lo stesso usato da *Azure Network*: i parametri della rete (CIDR) restano qui perché il piano serve a risolvere nomi e subnet. Il nome della VM è quello della risorsa Azure (fino a 64 caratteri); il *Nome computer* è la forma corta (15 caratteri per Windows), passata a `az vm create --computer-name`, e lo step di creazione si ferma con un messaggio chiaro se per Windows lo supera.

## Codice VM e resource group

Ogni VM ha il suo resource group: il parametro *Codice VM* (`SHIPYARD_VM_CODE`) entra nel nome del resource group, della VM e della NIC (`<progetto><codice><ambiente><region>`) e nel tag `code`. Il *Codice VNet* (`SHIPYARD_VNET_CODE`) indica la VNet esistente a cui collegarsi (il suo resource group). Vedi `docs/NAMING.md`.

## Dimensione e immagine: Sfoglia

*Dimensione VM* e *Immagine VM* hanno il pulsante Sfoglia. L'elenco delle dimensioni viene dalla region (ARM) e mostra vCPU, memoria e il costo orario pay-as-you-go, Linux e Windows, in EUR, letto dal listino pubblico Azure Retail Prices (`prices.azure.com`, senza autenticazione e senza inviare dati del progetto; se non risponde l'elenco appare senza costi). L'elenco delle immagini legge, senza filtri su offer e SKU, tutto ciò che i publisher principali (Microsoft Windows/Visual Studio/SQL Server/DSVM, Canonical, Debian, Red Hat, SUSE, OpenLogic, Oracle, AlmaLinux e altri) pubblicano nella region, e restituisce l'URN `publisher:offer:sku:latest`; il primo caricamento richiede qualche decina di secondi e viene salvato in `%LOCALAPPDATA%\AzureIoTShipyard\cache\vmimages-<region>.json` per 3 giorni (cancellare il file per rileggere). Il resto del Marketplace non è incluso: sono migliaia di publisher e la lettura supererebbe i limiti ARM. La ricerca accetta più parole in qualsiasi ordine (`windows 11`, `ubuntu lts`, `d4 v5`); la lista mostra i primi 300 risultati. Il costo è quello della sola macchina: dischi, IP pubblici e rete non sono inclusi.

## IP pubblico per una VM esistente

L'operazione *Aggiungi IP pubblico* crea un IP pubblico Standard statico (`<progetto><codice VM>pip<ambiente><region>`, tag `module=pip` e `code`) e lo collega alla NIC della VM già creata; se la NIC ha già quell'IP non fa nulla, se ne ha un altro si ferma. Servono il codice VM (o il resource group e il nome della NIC). Un IP Standard è chiuso finché un NSG non apre la porta: per RDP o SSH serve una regola limitata al proprio indirizzo. In alternativa si usa Azure Bastion, anche nella variante Developer della procedura Network (nessun IP pubblico).
