# Guida per presentazioni e corsi

## Obiettivo didattico

La console e' pensata per mostrare non soltanto il risultato, ma il ragionamento operativo: dipendenze, identita, scope RBAC, input, risultato atteso e verifica.

## Sequenza consigliata per una demo

1. Mostrare titolo, versione e configuration root.
2. Aprire `Azure IoT ADR` e spiegare namespace, Root CA, ICA e policy.
3. Aprire `Azure IoT Hub` e spiegare perche DPS precede IoT Hub e perche entrambi vengono collegati ad ADR.
4. Aprire `Azure IoT Hub Device` e confrontare `x509_ca`, `x509_thumbprint` e `shared_private_key`.
5. Prima dello step certificati, disegnare il confine onboarding/operational credential.
6. Durante RBAC, distinguere control-plane, data-plane e managed identity.
7. Al termine, mostrare la directory degli artefatti senza aprire o copiare la chiave privata.

## Concetti da evidenziare

### Root CA e Issuing CA

La Root stabilisce la fiducia; la ICA emette i certificati dei device. La convenzione `<ca>` / `<ca>-ica` rende la distinzione visibile anche durante una demo.

### DPS non e' IoT Hub

DPS esegue onboarding e assegnazione. Dopo il provisioning, il device usa il certificato operativo per collegarsi direttamente a IoT Hub.

### Certificato e thumbprint non sono equivalenti

Con `x509_thumbprint`, IoT Hub memorizza l'impronta di un certificato self-signed. Con `x509_ca`, il device riceve una catena firmata dalla policy ADR.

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

