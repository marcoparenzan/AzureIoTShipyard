# Architettura desktop

- `src/AzureIoTShipyard.Desktop`: Windows Forms + BlazorWebView, UI Razor a piena finestra, Tailwind v4 CDN; nessun server HTTP o JavaScript applicativo necessario.
- `src/AzureIoTShipyard.Desktop.Core`: servizio DI, progetti, runner e selettori. Riusa catalogo, modelli e ConfigurationStore della console senza duplicare manifest.
- `src/AzureIoTShipyard.Desktop.Tests`: xUnit, fixture dei protocolli cloud e test di processi reali.
- `src/AzureIoTShipyard.Desktop.UiTests`: bUnit, salvataggio e browse/selezione.
- `procedures`: script originali copiati accanto all'eseguibile mantenendo percorsi relativi. Il browse ARM accetta anche l'assenza di ResourceType per esplorare tutte le risorse.

Ogni progetto ha settings.json, logs, certificates, scripts e resources suddivise per tipologia. ResourceInventoryStore salva i riferimenti selezionati in JSON individuali sotto resources/<tipo>, con chiave SHA-256 stabile e timestamp UTC, scrittura atomica e rifiuto di traversal/symlink. Non è un inventario sincronizzato o un backup di risorse cloud. Gli artefatti delle procedure seguono il contratto esistente del root di configurazione.

Esecuzione con ArgumentList, variabili ambiente e snapshot del progetto; stop al primo errore. La cancellazione termina l'albero processi locale, non annulla operazioni già accettate da Azure. I segreti noti vengono redatti nei log del backend; transcript autonomi degli script e output trasformati richiedono attenzione. L'export non incorpora segreti e conserva i percorsi degli script installati, quindi non è un pacchetto autonomo trasferibile senza procedure.

I test Azure sono simulati: non creano risorse o verificano permessi reali. La console può usare lo stesso progetto con `--config-path S:\projects\<nome>`.

## Operazioni (manifest)

Una procedura rappresenta un tipo di risorsa e può dichiarare `order` (posizione nella sequenza), `preamble` e `operations`.

- `preamble`: id di step eseguiti sempre prima di ogni operazione (login, provider). Non sono una scelta dell'utente.
- `operations`: funzionalità alternative, se ne sceglie una sola. Ciascuna elenca in `actions` gli id degli step che la compongono; le `dependsOn` degli step sono risolte come prima. Gli script non cambiano.
- Senza `operations` la UI mostra la checklist di step precedente (retrocompatibile).
- La validazione del catalogo rifiuta preamboli e azioni che citano step inesistenti.

## Output delle operazioni e resource group

- Gli script segnalano le risorse create o riusate con una riga `__AZURE_IOT_SHIPYARD_RESOURCE__{json}` (`Write-ShipyardResource` in `Shipyard.Common.ps1`). Il runner la intercetta, la valida (tipo tra quelli del browse, valore senza caratteri di controllo, JSON ben formato), la registra nell'inventario del progetto e non la riporta grezza nel log. Marcatori non validi sono ignorati con una nota.
- `Initialize-ShipyardResourceGroup` seleziona un resource group esistente oppure lo crea se manca (serve una region solo in creazione); un RG esistente non viene modificato. Lo usano le procedure RG, ADR, IoT Hub e Network.
- `SavedResource.ResourceGroup` e `Region` sono derivati (ID ARM, oppure dettagli `rg · tipo · region`), non persistiti.

## Layout della finestra

`ShellLayout` (laterale collassato; altezza e stato del pannello output sono ormai inutilizzati: l'output è un dialog) è salvato in `desktop-state.json` con l'ultimo progetto, in scrittura atomica, e normalizzato (limiti 96-640 px) sia in lettura sia in salvataggio. L'output delle esecuzioni è un dialog modale (`role=dialog`): si apre all'avvio, non si chiude finché è in corso, e il log usa `flex-col-reverse` per restare ancorato in fondo senza JavaScript.

## REST library (`src/AzureIoT/`, from December 2026)

- `Shipyard.Module` (+ `.Tests`): the scenarios as a Harness module (`IHarnessModule`), with no logic of its own: each operation calls `ScenarioRunner` with the pipeline and sign-in of the application. `HubDeviceModule` manages any device identity of the project's hub, over the hub data plane (`AzureIoT.Rest`). `ClassicDpsModule` runs `Shipyard.Scenarios.ClassicDps` (DPS without ADR). Names are proposed through `INamingConvention` of DotNetAzureHarness.Operations (default `TemplateNaming`, overridable by `naming.json`), registered once by the application; each module declares the `NameRule` of the resources it creates. The guidance of the operations is `docs/GUIDE.md`, carried in `Shipyard.Module` (`ShipyardGuides`).
- `Shipyard.Edge` (+ `.Tests`): module for k3s, Arc and IoT Operations. Azure resources go over REST; Linux commands through `wsl.exe`; the cluster through the `KubernetesClient` library (no kubectl); the Device Registry namespace through `AzureIoT.Rest`; the scheduled task through `schtasks.exe`; `az` (its Python, no `cmd.exe`) only for Arc connect, one Microsoft Entra lookup and `az iot ops`.
- `Shipyard.App`: Windows host (WinForms + BlazorWebView) of the Harness shell with `IotModule`, `HubDeviceModule`, `ClassicDpsModule`, `EdgeModule` and `NetworkModule`. It replaces the desktop application step by step.

- The Azure base is the packages `DotNetAzureHarness.RestCore`, `.Rest` (resource groups, role assignments) and `.Pki` (local feed), from [DotNetAzureHarness](https://github.com/marcoparenzan/DotNetAzureHarness); it lived here until 2026-12-12.
- `AzureIoT.Pki` (+ `.Tests`): what IoT adds to `DotNetAzureHarness.Pki`: ADR issued chains, the DPS bootstrap CA, the device file layout. Details: [docs/api/PKI.md](docs/api/PKI.md).
- `AzureIoT.Rest` (+ `.Tests`): ARM and data-plane operations on `DotNetAzureHarness.RestCore` and `.Rest`: IoT Hub, DPS (CA certificates, enrollment groups), ADR namespace and devices, hub identities. Details: [docs/api/REST.md](docs/api/REST.md).
- `ScenarioRunner` is the one way to run scenarios: the console command and the desktop page (`Components/Scenarios.razor` over `IScenarioService`) both call it.
- `Shipyard.Scenarios` uses `Fabric.Pipelines` (package from AzureDataHarness) for S15 and S98: IoT depends on Data, never the reverse.
- `AzureIoT.Device` (+ `.Tests`): the device side over HTTPS with X.509 (DPS registration with CSR, telemetry), on RestCore and `AzureIoT.Pki`. Details: [docs/api/DEVICE.md](docs/api/DEVICE.md).
- `Shipyard.Scenarios` (+ `.Tests`): named scenarios with verification and teardown on Rest and Device, run by the `scenario` command of the console; project files (with private keys) in the configuration folder, outside the repository. Details: [docs/SCENARIOS.md](docs/SCENARIOS.md).
- Coming next, as defined in [docs/PLAN.md](docs/PLAN.md): the rest of phases 3–5, then FabricShipyard and the UI.
- The projects under `src/AzureIoT/` share `src/AzureIoT/Directory.Build.props` (net11.0, warnings as errors, MIT, build output in `D:\Dev\BuildArtifacts\AzureIoTShipyard\`).
