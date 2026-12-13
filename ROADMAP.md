# Roadmap di Azure IoT Shipyard

## Completato

- Desktop .NET 11 Blazor Hybrid in Windows Forms, Tailwind, UI massimizzata e console preservata.
- Progetti isolati in `S:\projects`, ultimo progetto persistito.
- Inventario locale per tipo delle risorse selezionate, riutilizzo esplicito in parametri compatibili e rimozione solo locale.
- Esplorazione ARM paginata, VNet e subnet, controlli di host/status/loop per nextLink.
- Guardie modifiche non salvate su navigazione, validazione obbligatori e snapshot conferma distruttiva.
- Preflight locale in sola lettura per PowerShell, Az.Accounts, CLI e azure-iot.
- Test xUnit backend e bUnit workspace; rimosso riferimento WPF inutilizzato e warning WindowsBase.

- Console .NET 11 con Spectre.Console e navigazione a due pannelli.
- Catalogo di procedure dichiarativo e validato.
- Parametri richiesti per step, default e scelte guidate.
- Esecuzione singolo step, intero flusso, CLI non interattiva e dry-run.
- Separazione Azure IoT ADR / Azure IoT Hub.
- Procedure Azure AIO, IoT Hub Device e AIO Device.
- Cartella tecnologia `powershell` per ogni procedura; `az-cli` e `notebook` si creano quando c'è un'implementazione (i segnaposto vuoti sono stati rimossi, 20 cartelle spostate in `D:\Dev\BuildArtifacts\trash`).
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

## 2026-12-12: ciò che non è IoT va in DotNetAzureHarness

Rete, VM e resource group non sono IoT: dal 12 dicembre 2026 sono operazioni C# REST in [DotNetAzureHarness.Rest](https://github.com/marcoparenzan/DotNetAzureHarness/blob/master/docs/REST.md) (notebook di esempio nella cartella `samples` di quel repository) e le procedure `azure-resource-group`, `azure-network-foundation` e `azure-vm` non sono più in Shipyard. Nella stessa giornata si sono spostati la PKI generica e le operazioni ARM generiche. La procedura `azure-kubernetes` resta: non è AKS, prepara l'host k3s di AIO.

## Reference project: REST library and scenarios (plan of 2026-12-11, state on 2026-12-12)

Shipyard is the reference project: a C# library that calls Azure only through REST, with scenarios ported from WPC2026, a console command, a desktop page and JupyterSharp samples. Plan: [docs/PLAN.md](docs/PLAN.md). What is not verified is in [OPENPOINTS.md](OPENPOINTS.md).

| Phase | State |
|---|---|
| 0 Inventory | done: [docs/api/INVENTORY.md](docs/api/INVENTORY.md) |
| 1 RestCore | done, in [DotNetAzureHarness](https://github.com/marcoparenzan/DotNetAzureHarness) |
| 2 PKI | done: [docs/api/PKI.md](docs/api/PKI.md) |
| 3 REST operations | done for what the scenarios use: [docs/api/REST.md](docs/api/REST.md) |
| 4 Device | HTTPS registration and telemetry, MQTT connect check: [docs/api/DEVICE.md](docs/api/DEVICE.md) |
| 5 Scenarios and console | S0–S12, S14, S15, S98–S100: [docs/SCENARIOS.md](docs/SCENARIOS.md). Open: S13 (Azure Update Service), `--dry-run`, `--json` |
| 6 FabricShipyard | done, first pipeline: [FabricShipyard](https://github.com/marcoparenzan/FabricShipyard) |
| 7 Desktop page | done: **Scenari** button |
| 8 Notebooks | done: [samples/](samples/README.md) |
| 9 Legacy PowerShell procedures (network, VM, AKS) | not started: replacing procedures the desktop uses needs a decision |
| 10 Forge adaptation | not started, on purpose |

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

- Piano IP a /21 per ambiente con famiglia (10/172/192.168), secondo ottetto e blocco 0/8/16/24 a scelta; stage = blocco 24; «nessuno» e custom scelgono il blocco. Aperto: la AzureBastionSubnet del foglio e' /27 ma Azure Bastion richiede /26 (serve `bastionPrefix` esplicito); verificare su Azure la creazione della VNet e della subnet VM da uno spare.
- Codice di VNet e di VM (`vnetCode`, `vmCode`): ogni VNet e ogni VM ha il suo resource group, nome `<progetto><codice><ambiente><region>` e tag `code`; la procedura di rete non crea piu' il resource group delle VM. Non verificato su Azure (da provare sulla VM Shipyard).
- Il browse richiede PowerShell e `Az.Accounts`; gli step IoT specifici richiedono ancora Azure CLI finche' non esiste una copertura equivalente dei cmdlet Az.
- I comandi `az iot ops ns` evolvono rapidamente e richiedono test/version pin dell'estensione prima della produzione.
- Le API preview ADR e IoT Hub evolvono rapidamente: il pin `azure-iot 1.0.0b2` va aggiornato soltanto insieme ai relativi script e test.
- La preview ADR + IoT Hub e' attualmente limitata a Australia East, Japan East, Central US e UK South; rivalutare il filtro regioni a ogni aggiornamento dell'estensione/API.
- Migrazione completata: tutte le implementazioni PowerShell usano un solo `procedure.ps1`, funzioni per step e dispatcher `-StepId`; eliminate le sottocartelle `steps/`.
- L'esecuzione `--all` esclude gli step `optional`, ma non implementa ancora rollback transazionale.

## Modello a operazioni (in corso)

Fatto: `order`, `preamble` e `operations` nel manifest, radio di scelta operazione nella UI, login implicito. Sequenza: RG, ADR, IoT Hub, Device, Networking, VM, Kubernetes, AIO, AIO Device.

Da fare:
- Procedura RG (nuovo) e più resource group per progetto: il RG diventa una risorsa dell'inventario scelta per operazione, non un parametro unico.
- Naming per composizione in un solo componente del Core, con regole per tipo (storage/Key Vault senza trattini, limite 15 caratteri VM, suffisso hash per nomi globali) e anteprima sovrascrivibile.
- Output delle operazioni salvati automaticamente nell'inventario; input precompilati dalle risorse esistenti.
- Procedura Certificati: catena a tre livelli (Root, Issuing, policy, enrollment) e certificato self-signed del device come risorse; Device li seleziona invece dei parametri `certificateSource`.
- Separare Networking e VM, estrarre Kubernetes da AIO.

## Region di progetto (fatto)

- La region è una proprietà del progetto (selettore nell'intestazione, `Global.region` in settings.json) ed è opzionale.
- Ogni procedura la eredita come default e può sovrascriverla; l'override è salvato per procedura e non modifica il progetto. Un valore vuoto o uguale al default rimuove l'override.
- Il naming (`New-ShipyardResourceName`) omette il token region quando è vuota.
- Aperto: gli script usano `SHIPYARD_REGION` in 12 punti (AIO, ADR, Hub, Network); quelli che passano la region a `--location` vanno rivisti per le operazioni senza region. ADR/Hub restano con region obbligatoria (preflight della preview).
- Aperto: la region effettiva di ogni risorsa creata va salvata nell'inventario e ereditata dalle operazioni a valle.

## Resource group per risorsa (fatto)

- Nuova procedura `azure-resource-group` (ordine 10): crea, mostra, elenca, elimina. Nome composto `<progetto>-<ruolo>-rg[-<region>]` oppure esplicito; l'eliminazione è rifiutata se manca il tag `managedBy=AzureIoTShipyard`.
- Le risorse dell'inventario espongono il resource group ricavato dall'ID ARM (non persistito). Usando una risorsa in un parametro, il campo `resourceGroup` dell'operazione viene compilato solo se è vuoto.
- Aperto: ADR, Hub, AIO e Device hanno ancora il proprio parametro `resourceGroup` con step di creazione RG interno (ADR step 02, AIO step 06); vanno spostati su scelta di un RG esistente prodotto dalla procedura RG.
- Aperto: il browse `azureResourceGroup` restituisce l'ID ARM; la procedura RG non lo registra ancora automaticamente nell'inventario dopo la creazione (output di operazione).

## Output nell'inventario e RG esistente-o-nuovo (fatto)

- Le operazioni RG, ADR (namespace), IoT Hub (DPS, Hub) e Network (RG, VNet) registrano le risorse nell'inventario del progetto, che si aggiorna a fine esecuzione.
- RG, ADR, Hub, AIO e Network accettano un resource group esistente (Sfoglia) o nuovo (creato se manca). Network ha due RG sovrascrivibili (rete e VM), vuoti = nome composto.
- Aperto: l'IoT Hub usa un solo resource group per namespace ADR, DPS e Hub; serve un parametro `adrResourceGroup` separato per poterli distribuire.
- Aperto: AIO crea il RG tramite `az` in WSL e non lo registra nell'inventario; AIO e Network non registrano ancora tutte le risorse create (cluster, identity, VM).
- Aperto: il browse delle risorse filtra per il `resourceGroup` compilato nel form, quindi non mostra risorse di altri RG: serve un filtro opzionale.
- Non verificato: gli script modificati non sono stati eseguiti contro Azure; sono coperti dal parsing e dal test del marcatore.

## RG separati per l'Hub e browse su tutti i RG (fatto)

- IoT Hub: nuovo parametro `adrResourceGroup` (condivide `SHIPYARD_ADR_RESOURCE_GROUP` con la procedura ADR, quindi si compila dal RG usato in ADR). Le operazioni sul namespace (link, attesa, CA, policy) lo usano; DPS, Hub ed enrollment restano nel `resourceGroup` dell'Hub. Vuoto = stesso RG di prima (retrocompatibile).
- Browse: nella finestra di selezione il pulsante «Cerca in tutti i resource group» toglie il filtro sul `resourceGroup` del form.
- Non verificato: il comando `az iot dps enrollment-group create --adr-namespace` con un namespace in un RG diverso dal DPS; la CLI potrebbe richiedere l'ID completo del namespace. Da provare su una subscription reale.
- Non coperto da test: il pulsante di allargamento del browse (nessun test bUnit dedicato).

## Semplificazione IoT Hub / Device / Certificati (novembre 2026)

- `azure-iot-hub` diventa l'unica procedura per lo IoT Hub, con tre modalita' (operazioni): solo Hub, Hub + DPS classico, Hub + DPS + ADR; ognuna con i propri certificati. Prima i certificati stavano in una procedura a parte e le tre famiglie li gestivano in modo diverso.
- La modalita' e' il tag `provisioning` (`direct`, `dps`, `adr`) sull'Hub; `azure-iot-hub-device` lo legge (altrimenti deduce dai link) e sceglie il flusso: sempre certificati, nessun parametro `authMethod`. Le chiavi simmetriche (SAS) non sono piu' supportate.
- `azure-certificates` e' parcheggiata (manifest `procedure.parked.json`): le CA ADR si creano con lo step 15 della modalita' ADR (delega a `azure-iot-adr`), la CA di bootstrap con l'enrollment ADR, la CA classica con la modalita' DPS. La gestione dei certificati (rotazione, rinnovo, elenco) tornera' come procedura nuova; per ora la rotazione del secondario thumbprint non e' disponibile.
- Enrollment group con **CA verificata**: con `--certificate-path` DPS tratta la CA come certificato intermedio e risponde `401002 Invalid certificate` a ogni device (provato novembre 2026 con tre CA di prova: ECC P-384, P-256, RSA). Gli step 07 (ADR) e 12 (DPS classico) caricano la CA su DPS, ne completano la proof of possession e creano il gruppo con `--root-ca-name`; con la CA verificata la registrazione riesce con o senza catena. Un gruppo con certificato intermedio viene riconosciuto e va eliminato a mano. Non ancora provato: la combinazione `--root-ca-name` + `--adr-namespace/--adr-ca-name/--adr-cert-policy-name` (la prova non usava ADR) e la CSR sulla stessa registrazione.
- **Non verificato contro Azure**: i flussi `dps` classico (step 09-13 dell'Hub e registrazione Device con leaf), `direct` con certificato generato dal Device, il tag `provisioning` e la deduzione dai link. Verificati in locale: CA classica, leaf, catena; sintassi degli script e dei manifest.

## Procedura Certificati (fatto)

- Nuova `azure-certificates` (ordine 35, tra IoT Hub e Device): catena a tre livelli (Root CA, Issuing CA + policy, enrollment group DPS), verifica, certificato self-signed del device, elenco certificati locali.
- Riuso: gli step CA/policy/enrollment/verifica eseguono gli script di ADR (01, 04, 05) e IoT Hub (07) nello stesso processo; nessuna logica duplicata. I parametri condividono i nomi di variabile `SHIPYARD_*` di quelle procedure.
- ADR «Crea namespace ADR» non crea più CA e policy; IoT Hub «Crea IoT Hub con DPS» non crea più l'enrollment group: stanno in Certificati.
- Il certificato self-signed è registrato nell'inventario (kind `configurationCertificate`) e selezionabile in Device. I marcatori di risorsa sono JSON solo ASCII (escape `\uXXXX`), perché il runner non fissa la codifica dello stdout.
- Risolto (vedi «Device snellito sui certificati»): Device conservava `certificateSource`/`generate` e la generazione del certificato nello step 02; va snellito in modo che selezioni solo un certificato o una catena esistenti.
- Aperto: rotazione primario/secondario e inventario dei certificati emessi dalla catena (leaf) restano da fare.
- Non verificato su Azure: gli step 01-04 sono delegati e non sono stati eseguiti contro una subscription. Eseguiti localmente con esito corretto: step 05 (generazione) e 06 (elenco).

## Naming per composizione nel Core (fatto)

- (SUPERATO, vedi «Convenzione nomi senza separatori») `ResourceNaming` componeva `{project}-{role}[-{region}][-{nn}][-{hash}]` con regole per tipo (limiti, trattini, lettera iniziale, hash stabile per i nomi globali). La UI propone il nome, lo valida come avviso e lo lascia sovrascrivere.
- Fatto più sotto: i nomi di rete e VM passano da `ResourceNaming` (vedi «Naming di rete e VM»).
- Aperto: nessun suggerimento per `deviceId`, `deviceName` e nomi VM; l'indice `{nn}` non è ancora esposto nella UI.
- Non verificato su Azure: i limiti dello schema registry e la sigla dei ruoli sono assunzioni documentate in `docs/NAMING.md`.

## Split Network / VM / Kubernetes (fatto)

- Sequenza della sidebar: Resource Group (10), ADR (20), IoT Hub (30), Certificati (35), Device (40), Network (50), VM (60), Kubernetes (70), AIO (80), AIO Device (90).
- `azure-vm` e `azure-kubernetes` sono procedure a sé con manifest, parametri e operazioni propri; i loro script inoltrano a quelli di `azure-network-foundation` (step 01, 06, 07, 09) e `azure-aio` (step 01-07), nello stesso processo e con le stesse variabili `SHIPYARD_*`. Nessuna logica duplicata.
- `azure-aio` mantiene login (04) e registrazione provider (05) come preambolo; le operazioni sono «risorse di supporto» e «istanza AIO». Il resource group dev'essere già disponibile (procedura RG o Kubernetes/Arc).
- Risolto più sotto («Codice di VM e Kubernetes nei propri script»): il codice è ora nei rispettivi script.
- Aperto: il naming di Network/VM è ancora composto in PowerShell (`New-ShipyardResourceName`), non in `ResourceNaming`; limite 15 caratteri per la VM Windows.
- Aperto: «Kubernetes» assume k3s su WSL con Arc; un AKS sarebbe una procedura separata.
- Non verificato su Azure o con WSL reale: i passi delegati. Verificato solo il percorso di inoltro (VM → rete, Kubernetes → AIO).

## Collaudo su VM (modalità di test)

I test end-to-end che toccano la macchina o Azure (WSL, k3s, Arc, `az` su subscription reale, creazione risorse) si eseguono su una VM creata con questo stesso sistema (procedure Network + VM), con strumenti di sviluppo analoghi, non sul PC di sviluppo. Sul PC restano test unitari, bUnit, controlli di sintassi e step solo-locali con configuration root temporanea.

Da collaudare sulla VM, in ordine:
- Resource Group: crea/riusa/elimina con guardia `managedBy`; marcatore nell'inventario.
- ADR → Hub (RG separati) → Certificati (catena, enrollment) → Device (`x509_ca` e self-signed).
- Network → VM (inoltro agli step 06/07/09).
- Kubernetes (WSL, k3s, Arc) → AIO (supporto, istanza) → AIO Device.
- Verifiche aperte: `enrollment-group create --adr-namespace` con namespace in altro RG; limiti dello schema registry; step 01-04 dei Certificati.

## Device snellito sui certificati (fatto)

- L'enrollment group DPS usa attestation X.509 (novembre 2026) al posto della chiave simmetrica: CA di bootstrap locale per progetto in `certificates/_bootstrap-ca/`, certificato di bootstrap per device firmato da quella CA, registrazione con `--certificate-file-path`/`--key-file-path` e `--csr`. Verificato solo il lato locale (CA, leaf, catena); la creazione del gruppo e la registrazione contro Azure vanno provate sulla VM.
- `azure-iot-hub-device` non genera più il certificato self-signed: `certificateSource` ammette solo `existing_certificate` e `manual_thumbprint`, il parametro `certificateValidDays` è stato rimosso. Senza certificato selezionato lo step spiega di eseguire prima la procedura Certificati; lo stesso rimando compare se per `x509_ca` manca l'enrollment group.
- La CSR e la chiave ECC P-384 del metodo `x509_ca` restano nello step 02: sono specifiche del device e il certificato leaf lo emette DPS.
- Impatto: impostazioni salvate con `certificateSource=generate` non sono più valide e vanno riselezionate.
- Non verificato su VM/Azure: il flusso completo Certificati → Device (`x509_thumbprint` ed `x509_ca`).

## Migrazione a .NET 11 (fatto)

- Tutti i progetti puntano a `net11.0` / `net11.0-windows`; `Microsoft.AspNetCore.Components.WebView.WindowsForms` è a `11.0.0-rc.2.26505.5`; lo script di pubblicazione AIO usa `-f net11.0`.
- SDK e runtime in uso sono release candidate (`11.0.100-rc.3`): eventuali regressioni della preview vanno distinte da quelle del codice.
- Aperto: avvio reale dell'app desktop e pubblicazione self-contained del pacchetto AIO non verificati; collaudo sulla VM.
- Aperto: gli output `bin`/`obj` stanno ancora dentro il repository (le cartelle `net10.0` precedenti restano) e andrebbero spostati in `D:\Dev\BuildArtifacts`.

## Layout: laterale collassabile e log ridimensionabile (fatto)

- Laterale collassabile (colonna con numeri), output ridimensionabile (trascinamento e tastiera) e riducibile; preferenze in `desktop-state.json`.
- Non fatti per scelta: laterale pinnabile/auto-nascondente e larghezza del laterale trascinabile.
- Non verificato a vista: il trascinamento con un mouse reale (i test bUnit simulano gli eventi); da guardare aprendo la finestra.

## Contesto Azure di progetto: tenant, subscription, ambiente (fatto)

- Barra «Contesto Azure» con tenant, subscription, ambiente (+ chiave custom) e region, ciascuno con Sfoglia dove ha senso; salvati in `settings.json` del progetto (Global + variabili Shared, quindi vincono sui valori salvati dalle singole procedure). Tenant, subscription e ambiente sono tolti dai form delle operazioni.
- Cambiare tenant azzera la subscription; nel form aperto si azzerano le risorse dipendenti. Aperto: le altre procedure conservano i loro valori dipendenti già salvati (resource group, nomi) finché non vengono aperte e riconfermate.
- Risolto più sotto: il nome del tenant/subscription scelti con Sfoglia compare accanto al GUID.
- Non verificato a vista né contro Azure: Sfoglia tenant/subscription/region.

- Fatto: barre in alto semplificate e in sola lettura; creazione progetto e modifica del contesto (tenant, subscription, ambiente, region) in dialog («Nuovo progetto…», «Modifica contesto…»). Verificato solo con i test UI (41); la finestra non è stata aperta.
- Fatto: la barra del contesto mostra il nome di tenant e subscription scelti con Sfoglia (solo etichetta, salvata nel progetto accanto al GUID, mai nelle variabili condivise). Un GUID digitato a mano non ha nome; cambiare tenant azzera subscription e relativo nome.
- Aperto: il nome non si recupera per un GUID digitato o già salvato prima di questa modifica.

## Naming di rete e VM (fatto)

- Nove nuovi parametri nome (VNet, IP pubblico VPN, VPN Gateway, Local Gateway, connessione VPN, Bastion, IP Bastion, NIC, VM) proposti da `ResourceNaming` e passati agli script; con parametro vuoto lo script compone come prima.
- VM Windows: limite di 15 caratteri nel Core (la region cede per prima) e controllo esplicito nello step 07; il default dello script superava il limite già prima di questa modifica.
- Verificato in locale: step 02 di Network, senza override (nomi invariati) e con override (vince quello dell'applicazione).
- Non verificato su VM/Azure: creazione reale delle risorse con i nomi passati dall'applicazione.
- Aperto: i nomi del piano di rete compaiono come parametri nel form di Network anche se l'utente non vuole cambiarli (sono molti): valutare una sezione comprimibile «Nomi».

## Codice di VM e Kubernetes nei propri script (fatto)

- `azure-vm` ha il proprio script (step 01, 06, 07, 09); il contesto di rete (nomi, CIDR, validazione) è in `_shared/powershell/Shipyard.Network.ps1`, condiviso con `azure-network-foundation`, che ora contiene solo VNet, VPN e Bastion (step 01-05, 08, 09).
- `azure-kubernetes` ha il proprio script (step 01-07); login e provider in WSL sono funzioni condivise in `Shipyard.Common.ps1`, e `azure-aio` le usa nel preambolo (step 04 e 05) e conserva solo gli step 08-16.
- Non c'è più inoltro fra script: modificare una procedura non può rompere l'altra, salvo i file condivisi.
- Verificato in locale: parsing di tutti gli script; Network step 02 (nomi invariati); VM step 07 (si ferma al controllo dei 15 caratteri senza chiamare `az`).
- Non verificato su VM/Azure: gli step di creazione, WSL, k3s e Arc dopo lo spostamento.
- Resta delegante solo `azure-certificates` verso ADR e IoT Hub, per scelta (CA, policy ed enrollment hanno un unico proprietario).

## Sezione «Nomi delle risorse» comprimibile (fatto)

- I nomi opzionali con regola di naming (VNet, gateway, connessione VPN, Bastion, NIC, VM…) stanno in una sezione chiusa di default nel form; «Proponi nomi vuoti» li compila e la apre; l'intestazione segnala gli avvisi. I nomi obbligatori e i resource group restano nell'elenco principale.
- Correzione di accessibilità: `aria-expanded` è ora sempre scritto come "true"/"false". Blazor omette gli attributi booleani `false`, quindi il laterale collassabile e il pannello output (aggiunti prima) lo perdevano quando erano chiusi.

## Rotazione certificati e inventario dei leaf (preparato, da collaudare su VM)

- Certificati ha due nuove operazioni: «Ruota certificato del device (secondario)» (step 07) e «Promuovi il secondario (scambia)» (step 08), per device `x509_thumbprint`. Il secondario non viene mai sovrascritto; con un device non `selfSigned` lo step si ferma con spiegazione.
- Il certificato emesso da DPS per un device `x509_ca` (`issued-chain.pem`) è registrato nell'inventario come `configurationCertificate`, con DPS ed enrollment nei dettagli; la chiave privata non lo è.
- Verificato in locale con un finto `az` (`scripts/Test-CertificateRotation.ps1`, 10 verifiche): logica di primario/secondario, rifiuti e certificato generato. Non verificato: la sintassi reale di `az iot hub device-identity update` (`--auth-method`, `--primary-thumbprint`, `--secondary-thumbprint`) e il comportamento di IoT Hub, da collaudare sulla VM.
- Fatto (stesso criterio di verifica, ora 13 controlli): «Rimuovi il secondario obsoleto» (step 10, distruttiva; si ferma senza secondario), «Rinnova il certificato leaf (x509_ca)» (step 09, delega il ramo x509_ca di «Crea device»: nuova chiave e CSR, file precedenti intatti) ed «Elenca certificati» con stato di scadenza (SCADUTO / IN SCADENZA entro 30 giorni / valido).
- Il test ha trovato un difetto reale: `Invoke-Az` rifiuta un argomento vuoto; lo step 10 passa `'""'` per svuotare `--secondary-thumbprint`. Da verificare sulla VM che `az` lo accetti davvero (alternativa: `--set`).
- Il rinnovo del leaf (step 09) non è stato eseguito nemmeno con finto `az`: usa lo step 02 di Device, che richiede DPS reale.

## Convenzione nomi senza separatori, progetto implicito, vista risorse (fatto, da collaudare con la finestra aperta)

- Il nome del progetto non è più un campo delle procedure: è il progetto aperto, passato dall'app a `SHIPYARD_PROJECT_NAME`. Rimosso anche il campo «Ruolo del resource group» (sostituito dal modulo).
- Nuova regola dei nomi in `ResourceNaming`: `<progetto>[<modulo>]<ambiente><region>[<nn>][<hash>]`, minuscolo e senza separatori. Il modulo è opzionale e acceso di default solo per i tipi che collidono (resource group, CA, policy, identità, IP pubblici, risorse a nome globale). Ambiente e region dal contesto del progetto. Dettagli in `docs/NAMING.md`.
- Il form mostra sempre, per ogni nome creato: campo di sovrascrittura, anteprima («Usa» la fissa) e modulo (casella + campo). Un campo vuoto prende l'anteprima all'esecuzione e all'esportazione, tranne nelle operazioni distruttive. Avviso di collisione se l'anteprima coincide con una risorsa dello stesso tipo nel progetto. Rimosso «Proponi nomi vuoti»; la sezione «Nomi delle risorse» è aperta di default.
- Nuova vista «Risorse del progetto» (scheda accanto a «Procedure»): tutte le risorse registrate, raggruppate per tipo, con filtri per tipo, resource group e testo. Sono riferimenti locali, senza chiamate ad Azure; «Esplora» in basso resta per interrogare Azure.
- Test: 44 UI + 134 backend passano. Non verificato su Azure né con la finestra aperta.
- Aperto: gli script hanno ancora il nome di fallback `<progetto>-<ruolo>-<region>` (`New-ShipyardResourceName`) per le esecuzioni da console senza app: da allineare alla nuova convenzione. Il modulo scelto nel form non è salvato (si salva solo un nome scritto a mano). Le risorse create fuori da Shipyard non compaiono nella vista finché non si usa «Aggiungi al progetto». Le descrizioni di alcuni parametri nei manifest citano ancora il vecchio formato con trattini.

- Browser di dimensioni VM (con costo/ora dal listino pubblico) e di immagini Marketplace nella procedura Azure VM. Non verificato su Azure: l'elenco delle immagini (offer e SKU di Visual Studio 2026) e l'esito di `az vm create` con un'immagine Windows 11 o Linux vanno provati sulla VM Shipyard; la procedura crea la VM con password anche per Linux.

- Subnet allocate solo alla decisione: la VNet nasce senza subnet, `GatewaySubnet` e `AzureBastionSubnet` con i loro step, `services` e gli spare con la VM; step distruttivo per rimuovere le subnet vuote create in anticipo (aks, services, dns...). Non verificato su Azure.

- IP pubblico per una VM esistente (operazione della procedura VM) e Azure Bastion Developer (SKU della procedura Network, senza IP pubblico e senza subnet). Non verificato su Azure: la disponibilita' di Bastion Developer nella region e il parametro `--sku Developer` della CLI vanno provati sulla VM Shipyard.

- Procedura Kubernetes: elenco delle distribuzioni WSL (installate e installabili, predefinita Ubuntu-26.04) e step 01 che installa WSL se manca. Non verificato su una macchina reale (WSL non si prova sul PC di sviluppo). Il resource group di AIO è dedicato: codice `aioCode` (predefinito `aio`) nel nome, `thing26aiodevuks`, uguale in Kubernetes e AIO; il cluster Arc e l'istanza AIO restano nello stesso resource group. AKS Edge Essentials come secondo runtime non è in programma.

## 2026-12-12: new application on the Harness shell

- `Shipyard.Module` and `Shipyard.App`: scenarios S0-S100 and the network module, no PowerShell.
- Next: k3s (commands through `wsl.exe`, cluster calls with the `KubernetesClient` library), Azure Arc and IoT Operations (`az` only for connect, init and create); the resource views of the old application that are still useful.
- Then: remove the old desktop, console and PowerShell procedures.

## 2026-12-12: edge module

- `Shipyard.Edge` replaces the Azure Kubernetes, Azure AIO and AIO device procedures. Not yet run against a real cluster.
- Next: live run; then remove the old desktop, console and PowerShell procedures.

## 2026-12-13: closing the gaps with the old procedures

- Done: IoT Hub device operations, provider registration in `S0`, sign-in again for MFA.
- Done: the classic DPS path (needed for the migration from IoT Central) and a pluggable naming convention.
- Done: the classic path run live (2026-12-13).
- Done: the documents describe the new application (first step of [docs/REMOVAL.md](docs/REMOVAL.md)).
- Next: tag, then remove the old desktop, console and PowerShell procedures.
- Next: publish a new `Shipyard.Scenarios` for the notebooks.
- Done: the naming convention moved to DotNetAzureHarness; names are proposed for IoT, edge and network resources.
- Done: the teaching notes of the procedures are in `docs/GUIDE.md` and in the application; the AIO package for a Windows VM is not needed.
- To think about: k9s integrated in the application.
