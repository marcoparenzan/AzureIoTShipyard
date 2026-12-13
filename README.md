# Azure IoT Shipyard

## New application (Azure Harness modules)

```powershell
dotnet run --project src/AzureIoT/Shipyard.App
```

The IoT scenarios plus networks and virtual machines, in the shell of
[DotNetAzureHarness](https://github.com/marcoparenzan/DotNetAzureHarness): C# and REST only, no PowerShell. It is replacing the
application below; see [USAGE.md](USAGE.md).

## Desktop Blazor Hybrid / Windows Forms (.NET 11)

```powershell
dotnet run --project src/AzureIoTShipyard.Desktop
dotnet test src/AzureIoTShipyard.slnx
```

Applicazione massimizzata, non un sito/server web. Richiede Windows, .NET 11 SDK/Desktop Runtime, Microsoft Edge WebView2 Runtime, PowerShell (preferibilmente 7), Az.Accounts e Azure CLI con estensione azure-iot per le procedure pertinenti. Tailwind v4 viene caricato da CDN: per lo stile è necessaria connettività Internet.

Le configurazioni desktop sono in `S:\`; ogni sessione vive in `projects/<nome>` e l'ultimo progetto viene ripristinato da `desktop-state.json`. Al primo avvio viene creato `default`. La console preesistente rimane disponibile; nessuna migrazione automatica delle vecchie configurazioni globali.

Il desktop carica tutte le procedure esistenti, con step, dipendenze, guida, parametri condizionali, browse/selezione, dry-run, log live, annullamento e conferma delle operazioni distruttive. Il selettore Esplora permette anche lookup di resource group, LAN/VNet, VM, certificati e risorse ARM della subscription. Gli export `.ps1` sono avviabili manualmente e richiedono i segreti senza incorporarli nel file.

Build e test automatici verificano logica e componenti; autenticazione cloud e resa effettiva in WebView2 devono essere verificate sul desktop Windows con un account Azure reale.


Versione corrente: `0.1.1-preview`, revisione `2026.11.04.3`. L'intestazione della console legge versione e revisione dai metadati dell'assembly, così non duplica il catalogo mostrato dal selettore.

Azure IoT Shipyard e' una console .NET/Spectre.Console in stile Norton Commander per scoprire, configurare ed eseguire procedure operative Azure IoT a step. La UI chiede soltanto i parametri usati dagli step selezionati; gli stessi script PowerShell restano avviabili autonomamente tramite variabili d'ambiente. Ogni step e' anche una scheda tutorial con obiettivo, risultato atteso, parametri e note didattiche, adatta a demo, presentazioni e corsi.

## Procedure disponibili

| ID | Procedura | Scopo |
|---|---|---|
| `azure-iot-adr` | Azure IoT ADR | Resource group, managed identity, namespace Device Registry e ruoli |
| `azure-iot-hub` | Azure IoT Hub | IoT Hub in tre modalità, ognuna con i propri certificati: solo Hub, Hub + DPS classico, Hub + DPS + ADR |
| `azure-aio` | Azure AIO | Installazione guidata AIO sul nodo target Windows/WSL |
| `azure-iot-hub-device` | Azure IoT Hub Device | Device con certificato: il flusso (ADR, DPS classico, solo Hub) dipende dalla modalità dell'Hub |
| `azure-aio-device` | Azure AIO Device | Login, device namespaced AIO ed endpoint inbound OPC UA |
| `azure-kubernetes` | Azure Kubernetes | Cluster k3s su WSL collegato ad Azure Arc |

Rete, VM e resource group non sono IoT: dal 12 dicembre 2026 sono operazioni C# REST in [DotNetAzureHarness.Rest](https://github.com/marcoparenzan/DotNetAzureHarness/blob/master/docs/REST.md) (notebook di esempio nella cartella `samples` di quel repository) e le procedure `azure-resource-group`, `azure-network-foundation` e `azure-vm` non sono più in Shipyard.

ADR e IoT Hub sono procedure separate: `azure-iot-adr` non crea Hub/DPS; `azure-iot-hub` usa un namespace ADR gia' esistente. Il flusso integrato ADR + IoT Hub e' in public preview e la selezione guidata limita le regioni a Australia East, Japan East, Central US e UK South.

## Avvio rapido

Richiede .NET 11 SDK, PowerShell, il modulo `Az.Accounts` per login/browse e Azure CLI per gli step IoT specifici.

```powershell
dotnet restore AzureIoTShipyard.slnx
dotnet run --project src/AzureIoTShipyard.Console
```

Modalita' non interattiva e validazione senza eseguire comandi:

```powershell
dotnet run --project src/AzureIoTShipyard.Console -- --list
dotnet run --project src/AzureIoTShipyard.Console -- --run azure-iot-adr --all --dry-run --non-interactive
dotnet run --project src/AzureIoTShipyard.Console -- --run azure-aio --all --guided
```

Percorso configurazione consigliato:

```powershell
dotnet run --project src/AzureIoTShipyard.Console -- --config-path S:\
```

La precedenza e': `--config-path`, variabile `AZURE_IOT_SHIPYARD_CONFIG_PATH`, default Windows `S:\`. Il repository non contiene tenant ID, subscription ID, object ID o nomi dell'ambiente reale.

Certificati, CSR, risposte DPS e chiavi private vengono creati sotto `certificates/<device-id>/<timestamp>/` nel medesimo percorso esterno. Il selettore dei certificati cerca `.cer`, `.crt`, `.pem`, `.pfx` e `.p12` in questo catalogo.

Setup iniziale consigliato:

```powershell
./scripts/Initialize-AzureIoTShipyard.ps1 -ConfigPath S:\ -InstallAzAccounts
```

## Documentazione

- [USAGE.md](USAGE.md): avvio, UI, CLI, configurazione e operativita quotidiana.
- [Architettura](docs/ARCHITECTURE.md): componenti, manifest, configurazione e decisioni progettuali.
- [Certificati, provisioning e RBAC](docs/CERTIFICATE-FLOW.md): flusso ADR/DPS/Hub, artefatti e identita.
- [Troubleshooting](docs/TROUBLESHOOTING.md): sintomi, cause e correzioni degli errori osservati.
- [Guida per presentazioni e corsi](docs/TEACHING-GUIDE.md): scaletta demo, concetti e laboratori; [presentazione pronta](docs/lessons/IoT-Hub-ADR-Lezione.pptx) (31 slide con note; copia di lavoro in `D:\Dev\2026\IoTHub\WPC2026`).
- [REST library plan](docs/PLAN.md): Shipyard as the reference project, REST-only libraries, scenarios, FabricShipyard.
- [REST inventory](docs/api/INVENTORY.md): every Azure operation of WPC2026 mapped to its REST call (Phase 0 of the REST library plan).
- [samples/](samples/README.md): the scenarios as JupyterSharp notebooks.
- [DotNetAzureHarness.RestCore](https://github.com/marcoparenzan/DotNetAzureHarness): the Azure base used by these libraries (REST foundation, general ARM operations, PKI), packages from the public feed `https://nuget.marcoparenzan.com/v3/index.json`.
- [AzureIoT.Pki](docs/api/PKI.md): what IoT adds to the generic PKI: ADR issued chains, the DPS bootstrap CA of a fleet, the device file layout.
- [AzureIoT.Rest](docs/api/REST.md): typed REST operations for resource groups, IoT Hub, DPS, ADR, roles and Event Grid.
- [AzureIoT.Device](docs/api/DEVICE.md): the device side with X.509: DPS registration with an ADR certificate request, telemetry over HTTPS, MQTT connect check.
- [Scenarios](docs/SCENARIOS.md): from infrastructure to Fabric telemetry, run from the console, the desktop or notebooks.
- [OPENPOINTS.md](OPENPOINTS.md): what is not finished or not verified.
- [Naming e ambienti](docs/NAMING.md): regola project/ruolo/regione, tag ambiente ed eccezioni Azure.
- [ROADMAP.md](ROADMAP.md): evoluzione, Linux e debito noto.

## Struttura

```text
src/AzureIoTShipyard.Console/       applicazione .NET
procedures/
  _shared/powershell/               funzioni comuni
  <procedura>/
    powershell/                     manifest e step eseguibili
                                    (altre tecnologie, es. az-cli/ o notebook/, si aggiungono quando ci sono)
packaging/azure-aio-windows/        launcher e guida del pacchetto VM
scripts/Publish-AioWindowsPackage.ps1
```

Ogni implementazione eseguibile contiene un `procedure.json`. Il catalogo lo valida all'avvio: ID univoci, parametri referenziati e presenza degli script. I campi `description`, `expectedResult` e `tips` alimentano la guida mostrata prima dell'esecuzione. Gli step `optional` non fanno parte di `--all`; questo impedisce che operazioni di stato o eliminazioni vengano eseguite accidentalmente.

Il modello PowerShell compatto usa un solo `procedure.ps1` per implementazione, con funzioni `Invoke-StepXX` e dispatcher `-StepId`. Il manifest resta l'unica fonte dichiarativa per parametri, default, description, dipendenze e argomenti. Tutte le procedure PowerShell usano questo schema; non esistono piu sottocartelle `steps/`.

Ogni script importa `Shipyard.Common.ps1`, che individua automaticamente lo step nel relativo `procedure.json` e stampa obiettivo, risultato atteso e note didattiche. Il comportamento funziona anche avviando direttamente il file `.ps1`, fuori dalla console .NET. Gli script possono inoltre usare `Write-ShipyardGuide` per approfondimenti contestuali con valori reali, convenzioni di naming, motivazioni ed effetti irreversibili.

## Pacchetto AIO per VM Windows

Il flusso AIO e' pensato per essere portato sulla VM target in una cartella autonoma:

```powershell
./scripts/Publish-AioWindowsPackage.ps1
```

Il comando produce `artifacts/azure-aio-windows/` e il relativo `.zip`, con eseguibile self-contained, launcher e sola procedura AIO. Copiare lo zip sulla VM Windows, estrarlo e avviare `Start-AzureIoTShipyard.cmd --config-path S:\`. Linux nativo e' pianificato nella ROADMAP.

## Sicurezza

- I valori passati con `--set` possono apparire nella history della shell: non usarlo per segreti.
- Le chiavi private dei device restano nel percorso di configurazione: proteggerlo e non includerlo nei materiali del corso o nei commit.
- Le operazioni marcate `destructive` richiedono conferma nella UI.
- Tenant, subscription e altre selezioni operative vengono scritte soltanto nel percorso di configurazione esterno.
- La UI esegue il login Azure e mostra tenant/subscription con nome e ID; l'ID serve all'esecuzione ma non entra nel repository.
- Gli script non devono contenere password, shared key o identificativi ambientali hard-coded: usare configuration root, variabili di processo o un secret store.
- Il materiale legacy recuperato viene archiviato sotto `S:\recovered` e non fa parte del catalogo o del repository.
