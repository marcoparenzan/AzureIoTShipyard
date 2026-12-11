# Azure Certificates

> **Parcheggiata (novembre 2026).** Questa procedura non e' piu' nel catalogo: il manifest e' `powershell/procedure.parked.json` (rinominato da `procedure.json`, che il catalogo cerca per nome). Le CA e gli enrollment group si creano ora dentro ciascuna modalita' della procedura *Azure IoT Hub*, e *Azure IoT Hub Device* genera i certificati dei device. Gli script restano qui come base per la futura gestione dei certificati (rotazione, rinnovo, elenco); per riattivarla basta ripristinare il nome `procedure.json`, tenendo conto che i suoi step delegano a `azure-iot-hub` e `azure-iot-adr` e usano parametri di `authMethod` del Device che non esistono piu'.

Procedura per i certificati usati dai device con Azure IoT Hub. Ci sono due modelli, alternativi.

**Catena a tre livelli** (ADR + DPS)

1. Root CA ADR (vertice della catena).
2. Issuing CA ADR, che emette i certificati dei device, con la certificate policy.
3. Certificato del device, emesso da DPS alla creazione del device a partire dalla CSR generata localmente (procedura *Azure IoT Hub Device*, metodo `x509_ca`).

L'operazione «Crea catena a tre livelli» crea i primi due livelli e l'enrollment group DPS che li riferisce. Si può anche eseguire un passo alla volta («solo CA e policy», «solo enrollment group») e verificare la catena.

**Certificato del solo device** (`x509_thumbprint`)

L'operazione «Genera certificato self-signed del device» crea in locale chiave ECC P-384 e certificato. IoT Hub memorizza soltanto l'impronta (thumbprint). Certificato e chiave restano nella cartella `certificates` del progetto, il certificato viene registrato nell'inventario e si può selezionare in *Azure IoT Hub Device* con origine «certificato esistente».

## Rotazione del certificato self-signed

Per un device con autenticazione `x509_thumbprint` la rotazione è in due tempi, così il device non perde mai l'accesso:

1. **Ruota certificato del device (secondario)**: genera un nuovo certificato e lo imposta come thumbprint *secondario*; il primario resta valido. Si ferma se il device ha già un secondario (non lo sovrascrive) o se non usa `x509_thumbprint`.
2. Il device passa al nuovo certificato e si connette con successo.
3. **Promuovi il secondario (scambia)**: il nuovo certificato diventa primario e il precedente resta come secondario di fallback fino alla rotazione successiva.

4. **Rimuovi il secondario obsoleto**: dopo la rotazione toglie il secondario; il primario resta invariato. Si ferma se non c'è un secondario.

Con `x509_ca` non si ruota un thumbprint: **Rinnova il certificato leaf** chiede a DPS un nuovo certificato (nuova chiave e CSR, i file precedenti restano nella loro cartella). **Elenca certificati** mostra la scadenza e segnala quelli scaduti o in scadenza entro 30 giorni. Il certificato emesso, in forma di catena (`issued-chain.pem`), viene registrato nell'inventario del progetto; la chiave privata no.

Il test `scripts/Test-CertificateRotation.ps1` verifica questa logica con un finto `az`, senza contattare Azure.

## Implementazione

Gli step 01-04 non duplicano la logica: eseguono gli script delle procedure *Azure IoT ADR* (step 01, 04, 05) e *Azure IoT Hub* (step 07), nello stesso processo e con le stesse variabili d'ambiente `SHIPYARD_*`. Per questo i parametri di questa procedura usano gli stessi nomi di variabile di quelle procedure e condividono i valori. Gli step 05-06 lavorano solo sui file locali; gli step 07-08 (rotazione) usano direttamente Azure CLI sulla device identity.

## Sicurezza

- La chiave privata non viene mai inviata ad Azure e non viene letta dall'elenco certificati.
- Le directory dei certificati sono immutabili per tentativo (timestamp): nessuna chiave precedente viene sovrascritta.

Vedi [Certificati, provisioning e RBAC](../../docs/CERTIFICATE-FLOW.md).
