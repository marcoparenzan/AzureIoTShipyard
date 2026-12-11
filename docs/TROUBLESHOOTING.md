# Troubleshooting e lezioni apprese

Questa guida raccoglie gli errori osservati durante la costruzione del flusso. Prima di applicare una correzione verificare sempre tenant, subscription, resource group e nomi delle risorse selezionate.

## Login e browse

### Azure CLI risulta non installata

**Sintomo:** Shipyard non trova `az`, anche se funziona in una shell interattiva.

**Causa:** risoluzione diversa di `PATH`/`PATHEXT` o dipendenza da `az.cmd` su Windows.

**Correzione:** il browse usa Az PowerShell; quando serve Azure CLI, Shipyard risolve esplicitamente `az.cmd`/`az.exe`. Verificare con:

```powershell
(Get-Command az).Source
az version
```

### `InteractiveBrowserCredential` richiede un window handle

**Sintomo:** `Connect-AzAccount` fallisce con riferimento a WAM e parent window handle.

**Causa:** il processo console non dispone della finestra richiesta da WAM.

**Correzione:** login device-code con `Connect-AzAccount -UseDeviceAuthentication`.

### Login completato ma console apparentemente bloccata

**Causa:** il selettore tenant/subscription introdotto da Az PowerShell legge dalla stessa console della UI.

**Correzione:** `Azure.Browse.ps1` imposta `LoginExperienceV2 Off` solo per il processo figlio e lascia la scelta a Spectre.Console.

### Warning `Get-AzAccessToken` su `SecureString`

**Correzione:** usare `Get-AzAccessToken -AsSecureString`; non sopprimere globalmente i warning dell'utente.

## Azure CLI, PowerShell e output

### `Parameter name 'o' is ambiguous`

**Causa:** PowerShell interpreta `-o` come abbreviazione di parametri comuni invece che come argomento Azure CLI.

**Correzione:** il wrapper `Invoke-Az` dichiara un alias esplicito e inoltra `--output`.

### `az set` non riconosciuto

**Causa:** il comando corretto e' `az account set`, non `az set`.

### Warning preview contaminano un resource ID

**Sintomo:** un parametro ARM inizia con `WARNING: The behavior...`.

**Causa:** stderr e stdout catturati insieme; il warning viene scambiato per output TSV.

**Correzione:** le letture machine-readable usano `--only-show-errors` e controllano exit code e contenuto.

### Conditional Access richiede MFA durante una scrittura

**Sintomo:** `AADSTS50076`, `invalid_grant` o claims challenge.

**Correzione:** il wrapper estrae il claims challenge, ripete `az login` con tenant e scope ARM, ripristina la subscription e ritenta una volta. Se fallisce, eseguire una sessione pulita senza cancellare automaticamente altre sessioni dell'utente.

## Preview ADR e API

### `NoRegisteredProviderFound` nonostante la regione appaia supportata

**Causa:** combinazione non valida fra regione, tipo risorsa, API version e abilitazione preview della subscription. I messaggi provider possono elencare versioni pubblicate che non sono ancora utilizzabili in quello scenario.

**Correzione:** Shipyard limita il flusso ADR + IoT Hub alle regioni collaudate e prova l'endpoint reale. Le API preview vanno aggiornate insieme alla versione dell'estensione.

### Argomenti ADR non riconosciuti

**Sintomo:** `unrecognized arguments` per opzioni CA/policy.

**Causa:** sintassi appartenente a una versione diversa dell'estensione `azure-iot`.

**Correzione:** pin coordinato a `azure-iot 1.0.0b2`; non mescolare esempi di versioni precedenti.

### `Unsupported Media Type` con `az rest`

**Causa:** richiesta JSON senza `Content-Type: application/json`.

**Correzione:** passare header esplicito e body da file temporaneo per evitare problemi di quoting.

## Gerarchia CA e certificate policy

### La policy richiede una CA `ICA`, ma e' stata scelta una `Root`

**Causa:** Root CA e Issuing CA sono ruoli distinti.

**Correzione:** usare nomi differenti, per esempio `<ca>` e `<ca>-ica`; la policy deve riferirsi alla ICA.

### Il tipo CA sembra includere un warning

**Sintomo:** il tipo letto e' `WARNING: ... Root`.

**Causa:** output preview contaminato.

**Correzione:** stessa regola delle letture TSV: `--only-show-errors` e validazione del valore.

### Enrollment punta a una policy inesistente

**Sintomo:** `Device Registry Policy ... was not found`.

**Causa:** nome policy salvato diverso da quello creato, spesso a causa di default separati fra procedure.

**Correzione:** valori condivisi per variabile d'ambiente in `settings.json`; verificare namespace, ICA e policy come una terna.

## UI e parametri

### `Page size must be greater or equal to 3`

**Causa:** Spectre.Console riceve una page size inferiore al minimo quando le scelte sono poche.

**Correzione:** applicare `Math.Clamp(..., 3, ...)` anche a liste con zero o una risorsa.

### Default DPS/enrollment obsoleti

**Sintomo:** la configurazione contiene una risorsa non piu esistente.

**Correzione:** DPS ed enrollment group hanno `alwaysPrompt`; vengono riconfermati anche quando si riusa la configurazione. Lo script esegue un secondo preflight e corregge automaticamente solo quando esiste una scelta univoca.

## IoT Hub device registry

### `DisableLocalAuth` impedisce autenticazione SAS

**Sintomo:** `IotHub has DisableLocalAuth flag set to true`.

**Correzione:** tutti i comandi device usano `--auth-type login`; Shipyard non riabilita local auth.

### Principal non autorizzato sul device registry

**Sintomo:** `IotHubUnauthorized` su `/devices/query`.

**Causa:** un ruolo ARM non concede automaticamente accesso data-plane IoT Hub.

**Correzione:** `IoT Hub Data Contributor` sul singolo Hub e polling della propagazione.

### Role assignment riuscita ma lo step viene segnalato fallito

**Causa:** una precedente implementazione usava `throw` per comunicare che era necessario attendere.

**Correzione:** una assegnazione riuscita non e' un errore; lo step esegue polling e termina con exit code zero quando il data-plane risponde.

### Lo step Device sceglie il flusso sbagliato

**Causa:** la modalita' dello Hub viene dal tag `provisioning` (`direct`, `dps`, `adr`). Senza il tag e' dedotta dai collegamenti e lo step lo scrive nel log («dedotta dai collegamenti»); la deduzione puo' sbagliare se i link non sono leggibili con i permessi correnti.

**Correzione:** impostare il tag a mano: `az tag update --resource-id <id-hub> --operation Merge --tags provisioning=adr` (o `dps`, `direct`). La procedura Azure IoT Hub lo imposta da sola quando crea o collega lo Hub.

## DPS e provisioning certificati

### DPS non trovato

**Sintomo:** `Unable to find IoT Hub Device Provisioning Service`.

**Causa:** default obsoleto o DPS in un resource group diverso.

**Correzione:** browse DPS, preflight e scelta automatica soltanto se la risorsa valida e' unica.

### Enrollment group non trovato

**Correzione:** sfogliare gli enrollment group del DPS selezionato. Il browse usa l'accesso disponibile per la lettura; il provisioning usa Microsoft Entra per il bootstrap.

### `ERROR: (401002) Invalid certificate` alla registrazione DPS

**Causa (provata contro Azure il 2026-11-10):** il gruppo e' stato creato con `--certificate-path`, cioe' con la CA come certificato *intermedio* (`attestation.x509.signingCertificates.primary`). Con quel gruppo DPS rifiuta qualsiasi certificato del device, qualunque sia la curva (P-384, P-256, RSA) e con o senza catena nel file. Con la CA caricata e **verificata** su DPS (`az iot dps certificate create` + proof of possession) e il gruppo creato con `--root-ca-name` la registrazione riesce.

**Correzione:** eliminare il gruppo e rieseguire lo step dell'enrollment group della procedura Azure IoT Hub: carica e verifica la CA (`shipyard-bootstrap-ca` o `shipyard-classic-ca`) e crea il gruppo con `--root-ca-name`. Lo step riconosce un gruppo con certificato intermedio e si ferma con il comando di eliminazione.

### Il gruppo esiste ma usa ancora la chiave simmetrica

**Causa:** il gruppo e' stato creato prima del passaggio all'attestation X.509: la registrazione con certificato di bootstrap viene rifiutata. `az iot dps enrollment-group create` non sovrascrive (`409202 EnrollmentGroup already exists`): lo step di creazione riconosce il gruppo esistente e si ferma con il comando di eliminazione; con un gruppo gia' X.509 termina senza errori.

**Correzione:** eliminare il gruppo (`az iot dps enrollment-group delete --dps-name <dps> --resource-group <rg> --enrollment-id <id> --auth-type login`) e rieseguire lo step dell'enrollment group della procedura Azure IoT Hub (modalita' ADR o DPS classico). I device registrati con la chiave simmetrica devono essere registrati di nuovo.

### `bootstrap-ca.pem` e chiave: CA di bootstrap incompleta

**Causa:** in `certificates\_bootstrap-ca\` c'e' solo uno dei due file. Shipyard non rigenera la CA, perche' il suo certificato e' gia' sul gruppo DPS.

**Correzione:** ripristinare la coppia. Se la chiave e' persa, spostare il certificato rimasto, eliminare e ricreare il gruppo (la nuova CA va caricata sul gruppo).

### `401002 Authorization failed` sul DPS

**Causa:** Owner/Contributor ARM non autorizzano le service API DPS.

**Correzione:** assegnare `Device Provisioning Service Data Contributor` al principal sul singolo DPS. Shipyard lo verifica, lo assegna se possibile e attende la propagazione.

### Separazione fra principal e managed identity DPS

Il messaggio DPS cita due confini indipendenti:

1. il principal che legge enrollment e bootstrap key;
2. la managed identity DPS che usa namespace e policy ADR durante l'emissione.

Correggere il primo non dimostra che il secondo sia configurato. Controllare le role assignment della managed identity sul namespace ADR e i link DPS/ADR.

### Il provisioning fallisce dopo la generazione della CSR

Shipyard conserva chiave, CSR e `dps-registration-error.log` nella directory timestamped. L'errore completo viene mostrato anche in console. Non riutilizzare o distribuire automaticamente la chiave di un tentativo fallito; conservarla soltanto se serve alla diagnosi.

## Diagnostica minima

```powershell
az account show -o table
az extension show --name azure-iot -o table
az iot dps list -g <resource-group> -o table
az iot dps enrollment-group list -n <dps> -g <resource-group> -o table
az role assignment list --scope <resource-id> -o table
```

Non incollare in issue o materiale didattico token, chiavi, connection string, object ID reali o file `device-private-key.pem`.

