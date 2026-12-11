# Guida per presentazioni e corsi

## Obiettivo didattico

La console e' pensata per mostrare non soltanto il risultato, ma il ragionamento operativo: dipendenze, identita, scope RBAC, input, risultato atteso e verifica.

## Presentazione pronta

[docs/lessons/IoT-Hub-ADR-Lezione.pptx](lessons/IoT-Hub-ADR-Lezione.pptx): 31 slide in italiano con note del relatore su ogni slide, pensate per una sessione di 60 minuti con demo (aggiornata il 2026-11-15 dalla cartella `D:\Dev\2026\IoTHub\WPC2026`, che e' la copia di lavoro). Segue la stessa logica delle procedure, passo per passo:

1. **IoT Hub con ADR e DPS**: il problema prima di ADR, l'architettura, i vincoli per collegare i servizi, perche' serve DPS, onboarding e credenziale operativa.
2. **Certificati**: la PKI nel namespace ADR, il flusso di emissione, le modalita' senza ADR (solo Hub, DPS classico), il confronto e la trappola dell'enrollment group (la CA va verificata).
3. **Job per la flotta**: gruppi, aggiornamenti software e job, con cosa c'e' e cosa non c'e' nella preview (niente canary, soglie, rollback, retry; le procedure non li automatizzano ancora).
4. **Laboratorio** in sei passi con una verifica per ognuno, preceduto da una slide sullo stato del collaudo.

La demo e' stata spostata in `D:\Dev\2026\IoTHub\WPC2026` (sessione dedicata, vedi il suo README): sei notebook JupyterSharp (01-02 su Azure: namespace ADR, DPS, due IoT Hub, quattro device; 03-06 in locale: confronto delle credenziali, rinnovo con un device PowerShell, gruppi/aggiornamenti/job fedeli alla preview, script firmato). Va tenuta allineata con le procedure di questa cartella.

Le slide dichiarano cio' che non e' ancora provato contro Azure (DPS classico, solo Hub con certificato generato dal Device, CA verificata insieme alla policy ADR): aggiornarle quando la VM le avra' collaudate. Il file e' un binario generato; non e' stato aperto in PowerPoint al momento della consegna.

## Sequenza consigliata per una demo

1. Mostrare titolo, versione e configuration root.
2. Aprire `Azure IoT ADR` e spiegare namespace, Root CA, ICA e policy.
3. Aprire `Azure IoT Hub` e spiegare perche DPS precede IoT Hub e perche entrambi vengono collegati ad ADR.
4. Aprire `Azure IoT Hub Device` e osservare come il flusso cambia con la modalità dello Hub (ADR, DPS classico, solo Hub): sempre certificati.
5. Prima dello step certificati, disegnare il confine onboarding/operational credential.
6. Durante RBAC, distinguere control-plane, data-plane e managed identity.
7. Al termine, mostrare la directory degli artefatti senza aprire o copiare la chiave privata.

## Concetti da evidenziare

### Root CA e Issuing CA

La Root stabilisce la fiducia; la ICA emette i certificati dei device. La convenzione `<ca>` / `<ca>-ica` rende la distinzione visibile anche durante una demo.

### DPS non e' IoT Hub

DPS esegue onboarding e assegnazione. Dopo il provisioning, il device usa il certificato operativo per collegarsi direttamente a IoT Hub.

### Certificato e thumbprint non sono equivalenti

Con un Hub «solo Hub», IoT Hub memorizza l'impronta di un certificato self-signed. Con DPS classico il leaf è firmato dalla CA del progetto. Con ADR il device riceve una catena firmata dalla policy ADR.

### Owner non significa accesso ai dati

Un ruolo ARM puo creare la risorsa ma non interrogare automaticamente device registry o enrollment. I ruoli data-plane vengono assegnati alla risorsa minima necessaria.

### La chiave privata resta locale

La CSR contiene la chiave pubblica. La private key viene scritta nella configuration root e non viene inviata ai servizi Azure.

## Uso delle pause

La scheda `GUIDA` viene mostrata prima dei parametri. Usare questo momento per:

- dichiarare l'obiettivo;
- anticipare il risultato osservabile;
- spiegare i parametri che cambiano lo scenario;
- chiedere agli studenti quale identita sta operando;
- indicare se lo step e idempotente, opzionale o distruttivo.

Premere Invio soltanto dopo la discussione. La pausa per step e' sufficiente; non serve una seconda conferma generale.

## Laboratorio suggerito

### Laboratorio 1: catalogo e dry-run

- elencare le procedure;
- aprire un manifest;
- eseguire `--dry-run --non-interactive`;
- identificare parametri e dipendenze.

### Laboratorio 2: gerarchia ADR

- creare Root e ICA con nomi distinti;
- associare una policy alla ICA;
- verificare tipo, stato e validita.

### Laboratorio 3: RBAC

- confrontare un ruolo ARM con un ruolo data-plane;
- osservare la propagazione;
- verificare lo scope esatto della role assignment.

### Laboratorio 4: credenziali device

- generare un certificato self-signed e osservarne il thumbprint;
- generare una CSR ADR;
- confrontare gli artefatti senza esporre la private key;
- verificare la device identity risultante.

## Gestione sicura degli errori in aula

- Usare nomi e subscription dedicate al laboratorio.
- Non mostrare `settings.json` se contiene identificativi reali.
- Non proiettare token, chiavi o connection string.
- Conservare gli error log soltanto per il tempo necessario.
- Trasformare gli errori RBAC in una spiegazione degli scope, non in un invito ad assegnare ruoli a livello subscription.

La raccolta di casi reali e' in [TROUBLESHOOTING.md](TROUBLESHOOTING.md); il flusso completo dei certificati e' in [CERTIFICATE-FLOW.md](CERTIFICATE-FLOW.md).

