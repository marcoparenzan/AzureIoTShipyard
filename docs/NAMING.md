# Naming e ambienti

## Regola canonica

Il progetto, l'ambiente e la region appartengono al **progetto**: nessuna operazione li chiede. Un nome si compone come:

```text
<progetto>[<modulo>][<ambiente>][<region>][<nn>][<hash>]
```

Tutto minuscolo, solo lettere e cifre, **senza separatori**, come uno Storage Account. Esempi con progetto `Demo Hub`, ambiente `dev`, region `uksouth` (codice `uks`):

| Risorsa | Modulo | Nome |
|---|---|---|
| Namespace ADR | `adr` | `demohubadrdevuks` |
| Resource group (qualsiasi) | **mai**: né di default né a mano | `demohubdevuks` |
| Root CA / Issuing CA / policy | `rca` / `ica` / `cp` | `demohubrcadevuks` … |
| Virtual network | `vnet` | `demohubvnetdevuks` |
| IP pubblico Bastion | `bastionpip` | `demohubbastionpipdevuks` |

- **progetto**: il progetto aperto. Non è un parametro delle procedure.
- **modulo**: è il ruolo della risorsa (`adr`, `vnet`, `hub`, `vm`…) ed è **acceso di default per ogni nome**, così i nomi sono riconoscibili e non collidono fra risorse dello stesso progetto. Si può spegnere (campo vuoto) o cambiare per ogni nome. **Eccezione: i resource group**, che non hanno mai il modulo: nel form non compare il campo e non c'è l'avviso di collisione, perché riusare un resource group esistente è normale.
- **ambiente**: `dev`, `test`, `stage`, `prod`, la chiave di `custom` oppure **`nessuno`**, dal contesto del progetto. Con «nessuno» il token è omesso dai nomi, le risorse create non hanno il tag `environment` e le procedure di rete non hanno un piano IP predefinito: servono i quattro CIDR espliciti (come per stage e custom).
- **region**: codice a **tre caratteri** della region del progetto (o della sovrascrittura dell'operazione): `westeurope` → `weu`, `uksouth` → `uks`, `eastus2` → `eu2`, `swedencentral` → `sdc`. La tabella è in `ResourceNaming` (39 region, codici univoci verificati da un test); una region sconosciuta usa le prime tre lettere. Se vuota è omessa. Per i tipi con pochi caratteri disponibili è il primo a cedere.
- **nn**: indice opzionale per più istanze dello stesso ruolo.
- **interruttori per nome** (nel form, accanto al modulo): **Ambiente** e **Region** sono normalmente accesi, **Hash** normalmente spento. L'hash sono 4 caratteri esadecimali stabili (subscription, progetto, ruolo) e serve ai nomi che devono essere unici in tutto Azure (IoT Hub, DPS, Storage, Key Vault); vale per qualsiasi nome, resource group compresi. Gli interruttori valgono finché la procedura resta aperta e non vengono salvati.

Regole per tipo: Storage Account e schema registry massimo 24 caratteri, Key Vault massimo 24 e inizia con una lettera, IoT Hub massimo 50, DPS massimo 64, nome computer della VM Windows massimo 15. Il progetto viene troncato prima di modulo, ambiente e region; la region cede per prima. Con il modulo acceso il nome computer della VM (15 caratteri) perde la region: `thethingshvmdev`.

## Nel form: modulo, anteprima, sovrascrittura

Per ogni nome di una risorsa **creata** dall'operazione il form mostra sempre:

1. il campo del nome, che **sostituisce** l'anteprima quando è compilato;
2. l'**anteprima** del nome composto (con «Usa» per fissarla nel campo);
3. il **modulo**: una casella per accenderlo e un campo per cambiarlo.

Un campo vuoto significa «usa l'anteprima»: al momento dell'esecuzione (e dell'esportazione dello script) i nomi vuoti prendono l'anteprima. Questo non avviene per le operazioni distruttive: un'eliminazione deve indicare il bersaglio.

Se l'anteprima coincide con una risorsa dello stesso tipo già presente nel progetto compare un avviso di **collisione**: l'operazione la riuserebbe invece di crearne una nuova; cambiare il modulo dà un nome diverso. Se il nome viola un vincolo Azure compare un avviso, non un blocco, perché le risorse esistenti conservano il loro nome. I campi che selezionano una risorsa esistente non hanno anteprima.

Il modulo scelto nel form vale finché la procedura resta aperta e non viene salvato; i nomi scritti a mano nel campo sì.

## Ambiente

L'ambiente è del progetto (finestra «Modifica contesto»). Oltre ad entrare nei nomi, diventa il tag `environment` delle risorse.

## Eccezioni Azure

Gli script ricevono il nome già composto e non lo ricalcolano. Per le esecuzioni da console senza l'app, restano i nomi di fallback degli script (`New-ShipyardResourceName`, ancora nella forma `<progetto>-<ruolo>-<region>`): **non coincidono con la convenzione sopra** finché non vengono allineati (vedi ROADMAP). Le procedure esistenti continuano ad accettare i nomi già salvati, per non rinominare o duplicare risorse.

Assunzione da verificare su Azure: il nome dello schema registry è trattato come 3-24 caratteri alfanumerici minuscoli.

### VM

Il nome della **VM Windows** è anche il nome computer: massimo 15 caratteri. Il nome proposto cede prima la region e poi accorcia il progetto (mai sotto 8 caratteri finché possibile). Il fallback dello script (`thethingshub-vm-uksouth`, 23 caratteri) lo supera, quindi lo step della VM si ferma con un messaggio chiaro invece di fallire in `az vm create`.

## Composizione nel Core

I nomi si compongono in un solo punto, `ResourceNaming` (Desktop.Core), che contiene anche le regole per tipo (`ModuleByDefault`, `AllowModule`, lunghezza).

## Tag: l'informazione completa

Il nome è una comodità, i **tag** sono l'informazione formale. Ogni risorsa creata da Shipyard (resource group, namespace ADR, DPS, IoT Hub, cluster Kubernetes) porta, tramite `Get-ShipyardTags` in `Shipyard.Common.ps1`:

| Tag | Valore |
|---|---|
| `project` | il progetto aperto |
| `module` | il ruolo della risorsa (`hub`, `dps`, `adr`…); assente sul resource group |
| `environment` | l'ambiente; assente con «nessuno» |
| `region` | la region (`uksouth`) |
| `managedBy` | `AzureIoTShipyard` |

Il form usa i tag per **dedurre** i campi: «Deduci dai tag» (intestazione di «Configurazione del progetto») cerca in Azure le risorse con `project=<progetto>`, scarta quelle con altro ambiente o altra region e compila i campi **vuoti** che hanno **un solo** candidato dello stesso tipo e ruolo. I resource group seguono le risorse trovate. Con più candidati non sceglie: lo segnala. Non sovrascrive mai un valore già presente.

Limiti: le risorse create prima di questa convenzione non hanno i tag completi, e rete e VM per ora usano ancora solo `project`, `environment` e `managedBy`.