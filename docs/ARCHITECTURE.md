# Architettura di Azure IoT Shipyard

La convenzione trasversale per le nuove risorse e' `<project-name>-<ruolo>-<region>`. `projectName`, `environment`, `environmentKey` e `region` sono valori globali nella configuration root; l'ambiente viene applicato come tag e rimane separato dal nome. Dettagli ed eccezioni sono in [NAMING.md](NAMING.md).

## Obiettivo

Azure IoT Shipyard e' una console operativa e didattica per procedure Azure IoT. L'applicazione non nasconde gli step: li ordina, raccoglie i parametri, spiega cosa sta per accadere e avvia implementazioni sostituibili.

I principi sono:

- una procedura descrive l'intento, non una singola tecnologia;
- PowerShell, Azure CLI e notebook possono implementare la stessa procedura;
- ogni step deve essere eseguibile, spiegabile e verificabile;
- identificativi, default e artefatti non appartengono al repository;
- login, browse e autorizzazioni fanno parte della procedura;
- una demo deve poter essere interrotta e ripresa senza perdere il contesto.

## Componenti

```text
Utente
  |
  v
Console .NET + Spectre.Console
  |-- catalogo e navigazione
  |-- guida tutorial
  |-- raccolta e browse parametri
  |-- configurazione esterna
  |-- dipendenze fra step
  v
procedure.json
  |-- metadati procedura
  |-- parametri, default e condizioni
  |-- step, dipendenze e note docente
  v
procedure.ps1 -StepId <id>
  |-- funzioni Invoke-StepXX
  |-- Shipyard.Common.ps1
  |-- Azure CLI / Az PowerShell / comandi host
  v
Azure e nodo target
```

La console non contiene la logica Azure delle procedure. Conosce il contratto del manifest, prepara l'ambiente del processo figlio e presenta l'output. Gli script restano avviabili autonomamente.

## Organizzazione delle procedure

```text
procedures/
  _shared/
    powershell/
      Azure.Browse.ps1
      Shipyard.Common.ps1
  <procedura>/
    README.md
    powershell/
      procedure.json
      procedure.ps1
```

Altre tecnologie (`az-cli/`, `notebook/`) si aggiungono come sottocartelle solo quando esiste un'implementazione eseguibile: non si tengono cartelle segnaposto.

Ogni tecnologia ha una propria sottocartella. L'implementazione PowerShell usa intenzionalmente un solo script con funzioni per step: parametri e descrizioni rimangono nel manifest, mentre la logica correlata resta leggibile nello stesso file.

## Contratto del manifest

`procedure.json` e' la fonte autorevole per UI e runner.

Un parametro dichiara:

- `id`, `label`, `description` e variabile d'ambiente;
- `default`, `required` e `secret`;
- `choices` per valori enumerati;
- `browse` per selezioni Azure o file locali;
- `when` per mostrarlo soltanto quando serve;
- `alwaysPrompt` per valori infrastrutturali da riconfermare anche riutilizzando i default.

Uno step dichiara:

- identificativo, titolo e obiettivo;
- risultato atteso e note docente;
- script e argomenti;
- parametri utilizzati;
- prerequisiti `dependsOn`;
- indicatori `optional` e `destructive`.

Il catalogo controlla riferimenti, script mancanti, dipendenze e cicli prima dell'esecuzione. La console espande i prerequisiti in ordine e senza duplicati.

## Configurazione esterna

La configuration root viene risolta in quest'ordine:

1. `--config-path`;
2. `AZURE_IOT_SHIPYARD_CONFIG_PATH`;
3. default Windows `D:\Configurations\AzureIoTShipyard`.

```text
<configuration-root>/
  settings.json
  logs/
  certificates/
    <device-id>/
      <timestamp>/
```

`settings.json` separa valori globali, valori condivisi tramite variabile d'ambiente e valori specifici della procedura. I segreti non vengono persistiti. Il path viene passato agli script figli, così anche certificati e risposte operative restano fuori dal repository.

I valori salvati sono default, non verita' assolute. Parametri volatili come DPS ed enrollment group possono essere riconfermati con browse; lo script esegue comunque un preflight prima di produrre artefatti.

## Login e browse

Sono presenti due sessioni distinte:

- Az PowerShell per login device-code e browse ARM di tenant, subscription e risorse;
- Azure CLI per i comandi IoT e gli step operativi.

`Azure.Browse.ps1` usa `Connect-AzAccount -UseDeviceAuthentication`, disabilita `LoginExperienceV2` soltanto nel processo figlio e non modifica le impostazioni globali dell'utente. Questo evita dipendenze da WAM/window handle e impedisce al selettore interno di Az PowerShell di intercettare l'input della UI.

`Shipyard.Common.ps1` verifica la sessione Azure CLI, seleziona la subscription e gestisce una richiesta MFA aggiuntiva quando Azure restituisce un claims challenge.

## Guida tutorial

La guida viene mostrata prima della raccolta dei parametri, quindi prima che l'utente prenda decisioni. Ogni parametro espone la propria descrizione nel momento in cui viene richiesto.

Durante l'esecuzione:

- la modalita guidata mette in pausa prima di ogni step;
- non esiste una conferma generale ridondante;
- le operazioni distruttive hanno una conferma dedicata;
- un exit code non zero interrompe la sequenza;
- gli script avviati direttamente ricostruiscono la guida dal manifest.

Questa struttura consente di usare lo stesso materiale in una demo, in laboratorio o in automazione non interattiva.

## Separazione delle procedure Azure IoT

L'ordine logico e':

```text
Azure IoT ADR
  -> namespace, root CA, issuing CA, certificate policy

Azure IoT Hub
  -> DPS, IoT Hub, link al namespace, enrollment group

Azure IoT Hub Device
  -> identita device, credenziali, provisioning e certificati
```

La separazione evita una procedura monolitica, consente di sostituire una tecnologia per singola area e rende espliciti i confini di responsabilita.

Azure AIO segue lo stesso modello, ma il pacchetto Windows e' trasferibile sulla VM target. Il supporto Linux nativo riutilizzera gli step cloud e sostituira soltanto bootstrap e comandi host-specifici.

## Scelte progettuali rilevanti

- Spectre.Console presenta una UI testuale adatta a terminale, registrazioni e aule.
- Gli output Azure CLI vengono catturati senza confondere warning preview e valori TSV.
- Gli argomenti sono passati con `ProcessStartInfo.ArgumentList`, senza concatenare una command line fragile.
- Le API preview e la versione `azure-iot` sono fissate insieme agli script.
- I ruoli vengono assegnati allo scope minimo della risorsa quando la procedura ne ha bisogno.
- I preflight precedono le scritture e la generazione di chiavi private.

## Limiti intenzionali

- Le funzionalita ADR + IoT Hub e certificate management sono preview.
- Non esiste ancora rollback transazionale.
- I checkpoint persistenti e i log strutturati con redazione sono in roadmap.
- L'ordine della catena certificati restituita dalla API preview non viene ipotizzato.

