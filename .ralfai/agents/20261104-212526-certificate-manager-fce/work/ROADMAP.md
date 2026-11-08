# Roadmap di Azure IoT Shipyard

## Completato

- Desktop .NET 10 Blazor Hybrid in Windows Forms, Tailwind, UI massimizzata e console preservata.
- Progetti isolati in `D:\Configurations\AzureIoTShipyard\projects`, ultimo progetto persistito.
- Inventario locale per tipo delle risorse selezionate, riutilizzo esplicito in parametri compatibili e rimozione solo locale.
- Esplorazione ARM paginata, VNet e subnet, controlli di host/status/loop per nextLink.
- Guardie modifiche non salvate su navigazione, validazione obbligatori e snapshot conferma distruttiva.
- Preflight locale in sola lettura per PowerShell, Az.Accounts, CLI e azure-iot.
- Test xUnit backend e bUnit workspace; rimosso riferimento WPF inutilizzato e warning WindowsBase.

- Console .NET 10 con Spectre.Console e navigazione a due pannelli.
- Catalogo di procedure dichiarativo e validato.
- Parametri richiesti per step, default e scelte guidate.
- Esecuzione singolo step, intero flusso, CLI non interattiva e dry-run.
- Separazione Azure IoT ADR / Azure IoT Hub.
- Procedure Azure AIO, IoT Hub Device e AIO Device.
- Cartelle tecnologia `powershell`, `az-cli`, `notebook` per ogni procedura.
- Publisher del pacchetto AIO self-contained per VM Windows.
- Schede tutorial per step e modalita' guidata con pause, pensate per presentazioni e corsi.
- Configuration root esterna selezionabile da CLI/variabile ambiente, senza identificativi nel repository.
- Login e browse Azure per tenant, subscription, regioni e risorse esistenti.
- Migrazione coordinata ad `azure-iot 1.0.0b2`, gerarchia CA ADR e nuovo flusso `az iot adr ns link` per DPS e IoT Hub.
- Generazione ECC P-384 di chiave, CSR e certificato self-signed; provisioning certificato ADR tramite DPS e selezione certificati dal catalogo esterno.
- Documentazione separata per architettura, certificati/RBAC, troubleshooting e uso didattico.
- Commenti manutentivi e didattici su applicazione .NET, runtime condiviso e procedure PowerShell.
- Procedura guidata `azure-network-foundation` per VNet, VPN site-to-site, VM Windows privata e Azure Bastion.
- Naming centralizzato `<project-name>-<ruolo>-<region>`, selezione ambiente e profili IP dev/test/prod.

## Prossimo

- Collaudare end-to-end il pacchetto AIO su una VM Windows pulita.
- Aggiungere preflight automatici: privilegi amministratore, WSL, virtualizzazione, spazio disco, rete, versioni CLI e quota Azure.
- Rendere gli step idempotenti, in particolare role assignment e installazioni/upgrade.
- Persistenza locale dei profili ambiente senza salvare segreti.
- Estrarre DNS Private Resolver e AKS recuperati in procedure indipendenti, con lo stesso naming e senza credenziali incorporate.
- Log strutturati con redazione di connection string, token e chiavi.
- Stato/checkpoint per riprendere una procedura interrotta.
- Firma e checksum del pacchetto Windows.
- Esportazione delle schede tutorial in Markdown/PDF per materiale didattico e handout.
- Aggiungere rotazione guidata dei certificati primario/secondario e integrazione con TPM/HSM.

## Linux

- Creare un pacchetto self-contained `linux-x64` trasferibile sul nodo target.
- Sostituire gli step Windows/WSL con installazione diretta di k3s, Azure CLI e prerequisiti sul sistema Linux.
- Aggiungere launcher `.sh`, rilevamento distribuzione/package manager e gestione sudo.
- Condividere gli step cloud fra Windows e Linux, mantenendo separati soltanto bootstrap e comandi host-specifici.

## Tecnologie alternative

- Implementazioni shell Azure CLI native nelle cartelle `az-cli/`.
- Notebook operativi con celle eseguibili e output di verifica nelle cartelle `notebook/`.
- Valutare Bicep/Terraform per il provisioning dichiarativo, lasciando alla console orchestrazione e procedure day-2.

## Debito noto

- Il piano IP recuperato non definisce stage/custom: questi ambienti richiedono CIDR espliciti finche' non verra approvato un piano dedicato.
- Il browse richiede PowerShell e `Az.Accounts`; gli step IoT specifici richiedono ancora Azure CLI finche' non esiste una copertura equivalente dei cmdlet Az.
- I comandi `az iot ops ns` evolvono rapidamente e richiedono test/version pin dell'estensione prima della produzione.
- Le API preview ADR e IoT Hub evolvono rapidamente: il pin `azure-iot 1.0.0b2` va aggiornato soltanto insieme ai relativi script e test.
- La preview ADR + IoT Hub e' attualmente limitata a Australia East, Japan East, Central US e UK South; rivalutare il filtro regioni a ogni aggiornamento dell'estensione/API.
- Migrazione completata: tutte le implementazioni PowerShell usano un solo `procedure.ps1`, funzioni per step e dispatcher `-StepId`; eliminate le sottocartelle `steps/`.
- L'esecuzione `--all` esclude gli step `optional`, ma non implementa ancora rollback transazionale.
