# Uso di Azure IoT Shipyard

## New application (`src/AzureIoT/Shipyard.App`)

Requirements: Windows with the WebView2 runtime, .NET 11 SDK. The `DotNetAzureHarness` and `Fabric` packages come from the public feed
`https://nuget.marcoparenzan.com/v3/index.json`, already set in `nuget.config`. No PowerShell; the Azure CLI only if
you choose it for sign-in (for an MFA profile, set `AZURE_CONFIG_DIR` before starting).

```powershell
dotnet run --project src/AzureIoT/Shipyard.App
```

1. Sign in (device code or Azure CLI session) and choose the subscription. When Azure refuses an operation because it wants MFA, use *Sign in with MFA*
   (device code with the challenge, or `az login --claims-challenge` in the browser) and run the operation again.
2. **IoT project**: a folder under `{configuration root}/scenarios`, with the Azure names in `settings.json`.
   *Save project settings* creates it or changes the fields you fill in; *Show project settings* lists them.
3. Run the scenarios `S0`-`S100` ([docs/SCENARIOS.md](docs/SCENARIOS.md)). Those that cost money or delete something ask first.
   A project of another subscription than the chosen one is refused. `S0` registers the resource providers it needs.
4. **IoT Hub devices**: the identities of the project's hub. *Give myself access to the devices* assigns IoT Hub Data Contributor (once);
   then list, show, enable, disable, delete, and create with a self-signed certificate or through DPS with an ADR certificate (after `S2` and `S3`).
   Keys and certificates stay in the project folder. Classic DPS without ADR has its own group, below.
5. **DPS without ADR** (the path of a migration from IoT Central), on a project of its own (default `shy-classic`, with resource group, hub and DPS names):
   create hub and DPS linked, CA and enrollment group, register a device (it also sends one message), optionally register the CA on the hub,
   check, delete. Hub and DPS are billed until deleted.
6. **Resource names**: a form with names of resources shows **Names from** (project and environment), and offers **Use {name}** under each
   empty name field (IoT project, edge and network). **Suggest resource names** fills all the empty names of an IoT project at once.
   To change the patterns, write `naming.json` in the configuration root, for example `{ "hubName": "iot-{project}-{env}-{region}" }`;
   tokens `{project}`, `{env}`, `{region}`. Kinds: `resourceGroup`, `hubName`, `dpsName`, `adrNamespace`, `issuingCa`,
   `certificatePolicy`; edge `edgeResourceGroup`, `arcCluster`, `iotOperationsInstance`, `customLocation`, `keyVault`, `secretsIdentity`,
   `instanceIdentity`, `storageAccount`, `schemaRegistry`, `edgeNamespace`; network `virtualNetwork`, `subnet`, `networkInterface`,
   `publicIp`, `virtualMachine`, `bastion`, `vpnGateway`, `localNetworkGateway`, `vpnConnection`. Another convention in code implements
   `INamingConvention` (DotNetAzureHarness).

**Guidance**, under the description of an operation, says what to expect and what is worth knowing; its text is [docs/GUIDE.md](docs/GUIDE.md).

### Edge: k3s, Azure Arc, IoT Operations

The **Edge** module goes from a Windows machine to Azure IoT Operations. Run the numbered operations in order:

| Step | Does | Needs |
|---|---|---|
| 1. Distribution and Linux user | `wsl --install` when missing, a default user with sudo | administrator only when WSL itself is missing |
| 2. Install k3s | k3s, the Linux limits IoT Operations asks for, a kubeconfig in `~/.kube/k3s-{distro}.yaml`, a scheduled task that keeps WSL on, without a window | |
| 3. Providers and resource group | REST | |
| 4. Connect the cluster | `az connectedk8s connect` from Windows, agents upgraded by hand; k3s restarted with the Arc OIDC issuer; `cluster-connect` and `custom-locations` enabled | Azure CLI, `az login` |
| 5-6. Key Vault, managed identities | REST | |
| 7. Schema registry and namespace | REST: storage account (hierarchical namespace), container, schema registry and its role on the container, Device Registry namespace | |
| 8-11. Prepare, create, secret sync, identity | `az iot ops ...` | Azure CLI |

Devices of the instance (list, create, endpoint, enable, disable, delete) are REST calls. **Edge removal** deletes the
instance, disconnects Arc, and uninstalls k3s with its scheduled task. Your `~/.kube/config` is never touched.
The Key Vault, identities, storage account, schema registry and namespace stay: delete the edge resource group to remove them.

The Azure CLI is the one of Windows: nothing is installed or signed in inside WSL.

The configuration root is `AZURE_IOT_SHIPYARD_CONFIG_PATH`, else `S:\`, else `%LOCALAPPDATA%\AzureIoTShipyard`. The typed values
are in `app-settings.json` there; passwords are never saved.

## REST library (`src/AzureIoT/`)

Requirements: .NET 11 SDK. No other dependency (the Azure CLI is optional, used only by `AzureCliTokenProvider`).

```powershell
dotnet build src/AzureIoT/AzureIoT.Pki
dotnet test  src/AzureIoT/AzureIoT.Pki.Tests
dotnet build src/AzureIoT/AzureIoT.Rest
dotnet test  src/AzureIoT/AzureIoT.Rest.Tests
dotnet build src/AzureIoT/AzureIoT.Device
dotnet test  src/AzureIoT/AzureIoT.Device.Tests
dotnet test  src/AzureIoT/Shipyard.Scenarios.Tests
```

Run the REST scenarios (details in [docs/SCENARIOS.md](docs/SCENARIOS.md)):

```powershell
dotnet run --project src/AzureIoTShipyard.Console -- scenario list
```

The libraries use the `DotNetAzureHarness` and `Fabric.Pipelines` packages of the public feed `https://nuget.marcoparenzan.com/v3/index.json` (see `nuget.config`): nothing to build first. To try a change of [DotNetAzureHarness](https://github.com/marcoparenzan/DotNetAzureHarness) or [FabricShipyard](https://github.com/marcoparenzan/FabricShipyard), `dotnet pack` it with a new version into a local feed.

Use and reference: [docs/api/PKI.md](docs/api/PKI.md).

## Desktop Windows Forms / Blazor Hybrid

```powershell
dotnet run --project src/AzureIoTShipyard.Desktop
```

1. Scegli o crea il progetto in alto. L'ultimo progetto viene ripristinato all'avvio.
2. Cerca una procedura, scegli gli step e configura i parametri. Le dipendenze vengono evidenziate e incluse automaticamente.
3. Usa Sfoglia per assegnare direttamente una risorsa al parametro. L'esploratore generico («Esplora») serve solo a consultare le risorse Azure.
4. I riferimenti alle risorse registrati dalle operazioni sono salvati sotto `projects/<nome>/resources/<tipo>` e non hanno più una vista dedicata.
5. Per esplorare le subnet, seleziona Subnet e scegli una VNet salvata nel progetto oppure inserisci il suo ID ARM. La subscription deve corrispondere alla VNet.
6. Salva parametri, prova Dry run e poi Esegui. I campi obbligatori mancanti sono evidenziati. Per step distruttivi viene mostrato il riepilogo con contesto bloccato.
7. Prerequisiti verifica PowerShell, Az.Accounts, Azure CLI e azure-iot senza login/installazioni. Non verifica RBAC, quote Azure, WSL o la correttezza completa dell'ambiente target.

Cambiare progetto/procedura con modifiche non salvate richiede Salva, Scarta o Annulla. Chiudere la finestra non offre ancora questo controllo: salva prima di uscire. Cambiare effettivamente tenant/subscription/resource group invalida i valori Azure dipendenti, non certificati locali o regione. I segreti non sono salvati nel JSON.

Gli script esportati restano avviabili manualmente; dipendono dalle procedure presenti nell'installazione. I risultati ARM vengono raccolti da tutte le pagine prima di mostrarli: un errore non restituisce un elenco parziale. L'inventario è un insieme di riferimenti scelti dall'utente, non un sincronizzatore/backup Azure e non viene aggiornato automaticamente dopo il provisioning.


Per il modello complessivo vedere [Architettura](docs/ARCHITECTURE.md). Il flusso X.509 e descritto in [Certificati, provisioning e RBAC](docs/CERTIFICATE-FLOW.md); gli errori noti sono raccolti in [Troubleshooting](docs/TROUBLESHOOTING.md).

## UI interattiva

Avviare dalla root del repository:

```powershell
dotnet run --project src/AzureIoTShipyard.Console -- --config-path S:\
```

Il pannello sinistro elenca le procedure, quello destro tecnologia e numero di step. Dopo la selezione si puo' eseguire un singolo step oppure tutti gli step non opzionali. Gli ultimi parametri salvati nella configuration root diventano i default della sessione successiva e vengono inoltrati agli script come variabili d'ambiente solo per il processo figlio.

Prima di ogni esecuzione viene mostrata una scheda didattica con avanzamento, obiettivo, risultato atteso, script, parametri e note per il docente. La UI interattiva mette in pausa ogni step: si puo' quindi spiegare la slide/scheda, rispondere alle domande e premere Invio per proseguire.

`Ctrl+C` interrompe la console. Se uno step restituisce un exit code diverso da zero, gli step successivi non vengono eseguiti.

## CLI

```text
AzureIoTShipyard [--config-path <cartella>] [--root <cartella>] --list
AzureIoTShipyard --run <procedura> --step <step> [--set chiave=valore]
AzureIoTShipyard --run <procedura> --all [--guided] [--dry-run] [--non-interactive]
```

Esempi:

```powershell
# Catalogo
dotnet run --project src/AzureIoTShipyard.Console -- --config-path S:\ --list

# Un solo step con parametri sostituiti
dotnet run --project src/AzureIoTShipyard.Console -- `
  --config-path S:\ `
  --run azure-iot-hub-device --step 02 `
  --set hubName=my-hub --set resourceGroup=my-rg --set deviceId=device-001

# Tutto il flusso ADR, senza esecuzione
dotnet run --project src/AzureIoTShipyard.Console -- `
  --config-path S:\ `
  --run azure-iot-adr --all --dry-run --non-interactive
```

Gli esempi non interattivi presuppongono che `settings.json` sia gia' stato compilato da una sessione guidata. I parametri mancanti possono essere forniti con `--set`. `--dry-run` valida manifest, selezione e parametri e stampa i comandi PowerShell, ma non avvia gli script.

`--guided` abilita le pause tutorial anche quando si avvia una procedura direttamente da CLI. E' utile per corsi, workshop e registrazioni; ometterlo per pipeline o esecuzioni unattended.

## Configurazione esterna

Tutti i valori operativi sono salvati in `settings.json` sotto la configuration root. Precedenza:

1. parametro `--config-path`;
2. variabile ambiente `AZURE_IOT_SHIPYARD_CONFIG_PATH`;
3. `S:\` su Windows.

Esempio permanente:

```powershell
[Environment]::SetEnvironmentVariable(
  'AZURE_IOT_SHIPYARD_CONFIG_PATH',
  'S:\',
  'User')
```

Il file separa valori globali (`tenantId`, `subscriptionId`, `region`, `projectName`, `environment`, `environmentKey`), valori condivisi per variabile d'ambiente e valori per procedura. La sezione `Shared` mantiene coerenti i parametri riutilizzati da procedure diverse: per esempio `SHIPYARD_ADR_POLICY_NAME` assume lo stesso ultimo valore in Azure IoT ADR e Azure IoT Hub. I parametri marcati come segreti non vengono persistiti.

Struttura generata (i valori reali esistono solo nel percorso esterno):

```json
{
  "Version": 2,
  "Global": {
    "tenantId": "...",
    "subscriptionId": "...",
    "region": "...",
    "projectName": "thethingshub",
    "environment": "dev"
  },
  "Shared": {
    "SHIPYARD_ADR_NAMESPACE_NAME": "...",
    "SHIPYARD_ADR_ISSUING_CA_NAME": "...",
    "SHIPYARD_ADR_POLICY_NAME": "..."
  },
  "Procedures": {
    "azure-iot-adr": {
      "resourceGroup": "...",
      "namespaceName": "..."
    }
  }
}
```

Quando esiste una configurazione, la UI chiede se riutilizzarla. Rispondere `No` per ripetere il browse e cambiare contesto.

## Login e browse Azure

Quando serve un parametro Azure, la UI usa lo script condiviso `Azure.Browse.ps1`, verifica realmente il token ARM e apre `Connect-AzAccount -UseDeviceAuthentication` se necessario. Il device-code viene mostrato in tempo reale nella console: non dipende da WAM, window handle o callback localhost. Lo script disattiva `LoginExperienceV2` soltanto nel proprio processo: in questo modo il selettore numerico interno di `Connect-AzAccount` non intercetta l'input e tenant e subscription vengono scelti dalla UI di Shipyard. La configurazione globale di Az PowerShell non viene modificata. La UI permette di selezionare:

- tenant con display name, dominio e ID;
- subscription con nome, stato e ID;
- regione Azure;
- resource group;
- IoT Hub, namespace ADR, managed identity e istanza AIO quando gia' esistenti.

Ogni selettore offre anche `Inserisci manualmente`. Gli step `Login Azure` restano parte delle procedure, così gli script sono leggibili ed eseguibili anche senza la UI. Il browse richiede soltanto il modulo `Az.Accounts`; usa `Invoke-AzRestMethod` per le risorse e non richiede `Az.Resources`.

Se una policy di Conditional Access richiede MFA soltanto al momento di creare o modificare una risorsa, il wrapper condiviso intercetta il `claims challenge` di Azure CLI, rinnova interattivamente la sessione con lo scope Azure Resource Manager, ripristina la subscription e ritenta il comando una sola volta. Il recupero non esegue automaticamente `az logout` e quindi non rimuove le altre sessioni Azure CLI. Se il rinnovo non riesce, la UI suggerisce di eseguire `az logout` e ripetere la procedura con una sessione pulita.

Le procedure Azure IoT ADR, IoT Hub e IoT Hub Device usano l'estensione preview `azure-iot 1.0.0b2`. Gli step di accesso ne controllano la versione e usano `az extension add --version 1.0.0b2 --upgrade --allow-preview true` soltanto quando serve. La procedura ADR segue il modello corrente `namespace -> root CA -> issuing CA -> certificate policy`; la procedura IoT Hub collega prima DPS e poi Hub tramite `az iot adr ns link`.

La creazione e la lettura del namespace ADR usano direttamente Azure Resource Manager con l'API `2026-11-01`. Prima della creazione, Shipyard blocca le regioni non compatibili e diagnostica le API pubblicate dal provider nella subscription. Poiche' i metadati provider possono essere in ritardo durante una preview, l'assenza dell'API genera un avviso ma la verifica definitiva resta la risposta dell'endpoint ARM. L'integrazione ADR + IoT Hub e' una public preview disponibile in `australiaeast`, `japaneast`, `centralus` e `uksouth`; `northeurope` supporta altri scenari Device Registry, ma non questo flusso con CA e collegamenti Hub/DPS.

Per la PKI ADR, `rootCaName` e `issuingCaName` devono essere diversi. La Root CA ha tipo `Root`; solo una CA di tipo `ICA` puo essere passata come `--ca-name` durante la creazione della certificate policy.

## Certificati dei device IoT Hub

Questa sezione e' il riferimento operativo breve. La spiegazione completa di onboarding credential, CSR, certificate policy, identita e scope RBAC e' in [docs/CERTIFICATE-FLOW.md](docs/CERTIFICATE-FLOW.md).

Lo step `02 - Crea device e credenziali` non chiede un metodo: usa sempre certificati e sceglie il flusso dalla **modalità dello IoT Hub**, scritta come tag `provisioning` (`direct`, `dps` o `adr`) quando la procedura Azure IoT Hub crea o collega lo Hub. Se il tag manca (Hub creato prima), la modalità viene dedotta in sola lettura dai collegamenti (link ADR dello Hub, poi DPS che lo elenca, altrimenti solo Hub) e lo step lo dice. I flussi sono:

- **ADR** (`adr`): genera localmente una chiave ECC P-384 e una CSR SHA-384 con `CN=<deviceId>` e un certificato di bootstrap firmato dalla CA di bootstrap locale (`certificates/_bootstrap-ca/`, creata con l'enrollment group e verificata su DPS), quindi usa DPS e l'enrollment group ADR (attestation X.509) per richiedere il certificato operativo. Salva chiave, CSR, risposta DPS e catena emessa in `certificates/<device-id>/<timestamp>/`.
- **DPS classico** (`dps`): genera chiave e un certificato leaf (`CN=<deviceId>`, 90 giorni) firmato dalla CA self-signed del progetto (`certificates/_classic-ca/`) e registra il device a DPS presentandolo. Non vale per Hub con ADR. Non ancora collaudato contro Azure.
- **Solo Hub** (`direct`): genera un certificato self-signed (365 giorni) e crea la device identity con il suo thumbprint: IoT Hub riceve soltanto l'impronta, non il certificato o la chiave privata.

Le chiavi simmetriche (SAS) non sono più supportate dalla procedura Device. La risposta DPS originale viene sempre conservata in `dps-registration.json`; gli elementi della catena riconosciuti come certificati DER vengono inoltre esportati in PEM senza assumere un ordine semantico non garantito dall'API preview.

Con un DPS (flussi ADR e classico) i campi «Nome DPS» ed «Enrollment group ID» sono facoltativi: vuoti, lo script usa l'unico DPS del resource group e l'unico enrollment group del DPS; con più alternative richiede una scelta esplicita. Se il provisioning fallisce, l'errore Azure CLI completo viene mostrato e salvato in `dps-registration-error.log`.

La lettura dell'enrollment group con `--auth-type login` e un'operazione data-plane: i ruoli ARM come Owner non la autorizzano. Prima del provisioning, Shipyard verifica quindi `Device Provisioning Service Data Contributor` sullo scope del singolo DPS, lo assegna al principal corrente quando manca e attende la propagazione RBAC. Non assegna il ruolo a livello di resource group o subscription.

Tutti gli script stampano automaticamente un blocco `GUIDA` derivato dal proprio step in `procedure.json`, anche quando il `.ps1` viene eseguito direttamente. Il blocco presenta obiettivo, risultato atteso e note docente. Gli step piu articolati aggiungono un secondo approfondimento contestuale con i valori selezionati e regole come naming distinto Root/ICA, stessa regione per ADR/DPS/Hub, SKU Standard e irreversibilita dei collegamenti.

Nella console interattiva la guida viene mostrata prima della scelta dei parametri. Ogni parametro visualizza la propria `description` dal manifest; dopo la raccolta non viene ripetuta dagli script. Avviando invece un `.ps1` direttamente, la guida automatica resta visibile.

La modalita tutorial chiede Invio prima di ogni step. Non aggiunge una seconda conferma generale dell'intera sequenza; una conferma separata rimane soltanto quando sono presenti operazioni distruttive.

Uno step puo dichiarare `dependsOn` nel manifest. Shipyard espande automaticamente i prerequisiti, nell'ordine corretto e senza duplicati, sia dalla UI sia con `--step`. Per esempio ogni operazione Azure IoT Hub Device esegue prima `00 - Login e accesso dati`, che verifica Microsoft Entra e RBAC.

Ogni implementazione PowerShell contiene soltanto `procedure.json` e `procedure.ps1`. Il manifest passa `-StepId <id>`; lo script unico inoltra l'esecuzione alla funzione `Invoke-Step<id>`. Per aggiungere uno step si aggiornano il manifest e una funzione, senza creare altre sottocartelle o file eseguibili.

Preparazione consigliata:

```powershell
./scripts/Initialize-AzureIoTShipyard.ps1 `
  -ConfigPath S:\ `
  -InstallAzAccounts `
  -PersistEnvironment
```

## Script PowerShell autonomi

Gli script leggono gli stessi valori da variabili d'ambiente. Esempio:

```powershell
$env:SHIPYARD_IOTHUB_RESOURCE_GROUP = 'my-rg'
$env:SHIPYARD_IOTHUB_NAME = 'my-hub'
$env:SHIPYARD_DEVICE_ID = 'device-001'
./procedures/azure-iot-hub-device/powershell/procedure.ps1 -StepId 02
```

Il manifest `procedure.json` di ciascuna procedura e' la tabella autorevole fra parametro logico e variabile d'ambiente.

## Ordine raccomandato

La sidebar mostra le procedure in questo ordine. Ogni procedura espone operazioni alternative (se ne sceglie una); login e registrazione dei provider sono automatici.

1. `azure-iot-adr` per il namespace ADR.
2. `azure-iot-hub` per lo IoT Hub, in una di tre modalità (solo Hub, Hub + DPS classico, Hub + DPS + ADR), ognuna con i propri certificati.
3. `azure-iot-hub-device` per i device, sempre con certificati.
4. `azure-kubernetes` per il cluster k3s su WSL collegato ad Arc.
5. `azure-aio` per risorse di supporto e istanza AIO (pacchetto `azure-aio-windows` sulla VM target).
6. `azure-aio-device` per le entita' AIO.

Rete, VM e resource group non sono IoT: dal 12 dicembre 2026 sono operazioni C# REST in [DotNetAzureHarness.Rest](https://github.com/marcoparenzan/DotNetAzureHarness/blob/master/docs/REST.md) (notebook di esempio nella cartella `samples` di quel repository) e le procedure `azure-resource-group`, `azure-network-foundation` e `azure-vm` non sono più in Shipyard.

## Pacchetto AIO Windows

Generazione:

```powershell
./scripts/Publish-AioWindowsPackage.ps1
```

La destinazione deve non esistere, per evitare sovrascritture involontarie. Per una destinazione diversa o senza zip:

```powershell
./scripts/Publish-AioWindowsPackage.ps1 -OutputPath D:\drop\aio-vm -NoArchive
```

Sulla VM estrarre l'archivio ed eseguire `Start-AzureIoTShipyard.cmd --config-path S:\` come amministratore. Lo step 1 installa/inizializza la distribuzione WSL; la prima apertura puo' chiedere username e password Linux. Gli step che usano `sudo` richiedono una sessione interattiva o una policy sudo adeguata all'ambiente.

## Aggiungere una tecnologia

Creare una nuova sottocartella sotto la procedura, per esempio `az-cli/` o `notebook/`. Quando diventa eseguibile, aggiungere un `procedure.json` con lo stesso `id`, una diversa `technology` e script propri. La console raggruppa le implementazioni per ID/tecnologia e non richiede modifiche al codice.

## Prerequisiti Azure

- Modulo PowerShell `Az.Accounts` per login, tenant, subscription e browse ARM.
- Azure CLI con permessi per resource group, provider, role assignment e risorse IoT specifiche.
- Estensione `azure-iot` per ADR, Hub e DPS.
- Estensione `azure-iot-ops` per AIO e AIO Device.
- Per AIO: WSL, k3s, accesso Internet e Azure Arc.

I comandi AIO Device usano l'API corrente `az iot ops ns device`, documentata GA. In produzione fissare e collaudare la versione dell'estensione `azure-iot-ops` per evitare variazioni inattese della CLI.

## Layout della finestra

- **Elenco procedure**: il pulsante «« Nascondi» lo riduce a una colonna stretta con i numeri nell'ordine della sequenza (il nome compare al passaggio del mouse); i numeri selezionano la procedura. «»» lo riapre.
- **Output**: si apre come dialog quando parte un comando o una ricerca (Sfoglia/Esplora) e resta aperto finché è in esecuzione (autenticazione device-code inclusa). Al termine resta visibile col risultato fino a «Chiudi»; il pulsante «Output» nella barra in basso lo riapre per rivedere, «Pulisci» svuota la vista.
- Le preferenze sono per utente e si salvano in `desktop-state.json` nella configuration root, insieme all'ultimo progetto; non sono per progetto.

## Region del progetto

Il campo «Region» nell'intestazione si può compilare in tre modi: scegliendo dall'elenco delle region più comuni (compare cliccando il campo), digitando (anche «UK South», che diventa `uksouth`) oppure con «Sfoglia region», che chiede ad Azure l'elenco della subscription corrente (serve il tenant/subscription compilati nel form). Vuoto = nessuna region di progetto; ogni operazione può sovrascriverla.

## Nomi delle risorse e vista risorse

Il nome del progetto è quello aperto: non si inserisce nei form. I nomi seguono `<progetto>[<modulo>]<ambiente><region>`, minuscolo, senza separatori e con la region in codice a tre caratteri (`uksouth` → `uks`) (`demohubadrdevuks`). Per ogni nome da creare il form mostra il campo che lo sovrascrive, l'anteprima e il modulo opzionale; vuoto = vale l'anteprima. Se l'anteprima coincide con una risorsa dello stesso tipo già nel progetto compare un avviso di collisione. Regole complete in `docs/NAMING.md`.

All'avvio l'app mostra la **panoramica «Risorse Azure»** (voce in cima all'elenco procedure): «Carica risorse da Azure» elenca in sola lettura tutto ciò che esiste nella subscription del progetto, raggruppato per ruolo (Hub e provisioning, Registro dispositivi ADR, Cluster e AIO, Rete, Macchine virtuali, Identità e sicurezza, Archiviazione, Altro), con filtro per resource group e ricerca. Non viene salvato nulla; «Vai alle procedure →» apre il form.

La scheda «Risorse del progetto» e la sezione «Risorse locali» sono state rimosse dall'interfaccia (novembre 2026). Le operazioni continuano a registrare in background le risorse create (usate per l'avviso di collisione e per il menu «VNet dal progetto»); «Esplora» in basso interroga Azure solo in lettura.

## Contesto Azure del progetto (barra sotto l'intestazione)

Tenant, subscription, ambiente e region sono del **progetto**, non della singola operazione: si impostano una volta e valgono per tutte le procedure (non compaiono più nei form, tranne la region che ogni operazione può sovrascrivere).

Le due barre in alto sono **in sola lettura**: l'intestazione mostra progetto corrente, «Nuovo progetto…», «Apri cartella» e «Prerequisiti»; la barra «Contesto Azure» mostra tenant, subscription, ambiente e region (con il nome se scelti con Sfoglia, «non impostato» se vuoti). Per cambiarli si apre un dialog: «Nuovo progetto…» chiede il nome, «Modifica contesto…» contiene i campi descritti sotto. Il dialog del contesto resta aperto mentre si usa «Sfoglia».

- **Ordine**: prima il tenant (campo o «Sfoglia tenant»), poi la subscription («Sfoglia subscription» elenca quelle del tenant), poi la region («Sfoglia region» elenca quelle della subscription). Ogni «Sfoglia» che dipende da un valore mancante lo dice, senza avviare il login.
- Cambiando il **tenant** la subscription viene azzerata, e nel form aperto vengono azzerate anche le risorse dipendenti, da riconfermare.
- **Ambiente**: dev, test, stage, prod o custom (con chiave). Predefinito dev; è il tag `environment` e sceglie il profilo di rete.
- Se mancano tenant o subscription, «Esegui» spiega di impostarli nel contesto del progetto.
