# Certificati, provisioning e RBAC

## Scopo

Questo documento descrive il flusso di creazione device con Azure Device Registry (ADR), Device Provisioning Service (DPS) e IoT Hub. Distingue credenziali di onboarding, certificato operativo, thumbprint e autorizzazioni del personale che esegue la procedura.

## Due credenziali con scopi diversi

Nel flusso ADR il device usa:

1. una credenziale di onboarding per autenticarsi a DPS;
2. un certificato operativo emesso dalla issuing CA ADR per autenticarsi a IoT Hub.

Shipyard usa un enrollment group con attestation a certificato X.509 come bootstrap. Una **CA di bootstrap** locale (ECC P-384, una per progetto, in `certificates\_bootstrap-ca\` nella configuration root) viene creata alla prima creazione del gruppo; il suo certificato (`bootstrap-ca.pem`) viene **caricato su DPS e verificato con la proof of possession** (certificato `shipyard-bootstrap-ca`), e il gruppo lo referenzia con `--root-ca-name`. Con `--certificate-path` DPS tratterebbe la CA come certificato intermedio e rifiuterebbe i device con `401002 Invalid certificate` (provato contro Azure il 2026-11-10: con la CA verificata la registrazione riesce, con o senza catena nel file del certificato). Per ogni device Shipyard genera un certificato di bootstrap (`CN=<deviceId>`, client auth, 30 giorni) firmato da quella CA; DPS lo valida contro il gruppo e la richiesta di registrazione include la CSR. Le chiavi private (`bootstrap-ca-private-key.pem`, `bootstrap-private-key.pem`, `device-private-key.pem`) non lasciano il computer.

La CA di bootstrap non ha niente a che fare con la Root e la Issuing CA ADR: le chiavi di queste ultime sono gestite da Azure e non possono firmare certificati di bootstrap. Il certificato di bootstrap serve solo a presentarsi a DPS; per parlare con IoT Hub il device usa il certificato operativo emesso dalla CA ADR.

```text
Device/Shipyard                    Azure
------------------------------    ----------------------------------
genera private key P-384
genera CSR SHA-384, CN=deviceId
        |
        | onboarding + CSR
        v
                                  DPS valida enrollment group
                                  DPS assegna IoT Hub/device identity
                                  DPS inoltra CSR ad ADR
                                  issuing CA firma il certificato
        ^
        | certificato + catena + connection profile
        |
device usa chiave privata e
catena per collegarsi a IoT Hub
```

## Prerequisiti cloud

Eseguire le procedure nell'ordine:

1. `azure-iot-adr`: namespace ADR (serve solo per la modalita' ADR);
2. `azure-iot-hub`: IoT Hub in una di tre modalita', ognuna con i propri certificati: solo Hub; Hub + DPS classico (CA self-signed del progetto, enrollment group con attestation CA); Hub + DPS + ADR (link ADR, Root CA, Issuing CA e policy, enrollment group con CA di bootstrap). La modalita' e' scritta come tag `provisioning` sull'Hub;
3. `azure-iot-hub-device`: certificato e registrazione del device, nel flusso previsto dalla modalita' dello Hub.

La procedura *Azure Certificates* (rotazione, rinnovo, elenco) e' parcheggiata in attesa della futura gestione dei certificati.

Root e issuing CA devono avere nomi diversi. La convenzione consigliata e':

```text
Root CA:    <nome-ca>
Issuing CA: <nome-ca>-ica
Policy:     <nome-ca>-cp
```

La certificate policy deve riferirsi a una CA di tipo `ICA`, non alla Root.

## Flussi dello step device

Lo step non chiede un metodo di autenticazione: usa sempre certificati e legge la modalita' dello Hub dal tag `provisioning` (`direct`, `dps`, `adr`). Se il tag manca la deduce in sola lettura (link ADR dello Hub, poi DPS che lo elenca, altrimenti solo Hub) e lo segnala.

### Modalita `adr`

E' il flusso ADR completo:

1. riconferma DPS ed enrollment group (vuoti = l'unico disponibile);
2. verifica che entrambi esistano;
3. verifica RBAC data-plane DPS;
4. genera una chiave ECDSA NIST P-384;
5. genera una CSR PKCS #10 firmata SHA-384 con `CN=<deviceId>`;
6. genera il certificato di bootstrap del device, firmato dalla CA di bootstrap;
7. esegue la registrazione DPS autenticandosi con il certificato di bootstrap (`--certificate-file-path` punta a `bootstrap-chain.pem`, cioe' leaf + CA di bootstrap; con una CA verificata DPS accetta anche il solo leaf, la catena e' innocua; `--key-file-path` alla chiave) e con `--csr`;
8. conserva la risposta originale e prova a esportare gli elementi X.509 riconoscibili.

Il `CN` deve coincidere esattamente con il registration ID. Il certificato e' emesso dalla policy ADR collegata all'enrollment group: non si passa direttamente il nome della CA al comando di registrazione.

### Modalita `dps` (classico)

Senza ADR: Shipyard genera chiave e certificato leaf (`CN=<deviceId>`, client auth, 90 giorni) firmato dalla CA self-signed del progetto (`certificates/_classic-ca/`, distinta dalla CA di bootstrap ADR perche' lo stesso certificato non deve stare in due enrollment group) e registra il device a DPS presentandolo. Lo stesso certificato vale per DPS e per lo Hub. **Non ancora collaudato contro Azure.**

### Modalita `direct` (solo Hub)

Genera un certificato self-signed (365 giorni) e crea la device identity con `--auth-method x509_thumbprint`. IoT Hub memorizza soltanto il thumbprint: non riceve il file del certificato o la chiave privata.

Le chiavi simmetriche (SAS) non sono piu' supportate.

## Artefatti locali

```text
<configuration-root>/certificates/<device-id>/<timestamp>/
  device-private-key.pem
  device.csr.pem
  device-certificate.pem          # modalita self-signed
  dps-registration.json           # risposta DPS riuscita
  dps-registration-error.log      # risposta DPS fallita
  issued-chain-01.pem
  issued-chain-02.pem
  issued-chain.pem
```

Ogni tentativo usa una directory timestamped per non sovrascrivere una chiave precedente. La risposta DPS originale viene sempre preservata. Poiche' la API preview descrive la catena come array di byte senza garantire encoding e ordine semantico, Shipyard non etichetta arbitrariamente leaf, ICA e Root e non presume che il bundle sia gia pronto per TLS.

## Matrice delle identita e dei ruoli

| Identita | Risorsa | Ruolo/scopo | Perche serve |
|---|---|---|---|
| Utente o service principal Shipyard | singolo IoT Hub | `IoT Hub Data Contributor` | Operazioni sul device registry con `--auth-type login` |
| Utente o service principal Shipyard | singolo DPS | `Device Provisioning Service Data Contributor` | Lettura enrollment e bootstrap autorizzato con Microsoft Entra |
| Managed identity del DPS | namespace ADR | accesso assegnato dal link/configurazione ADR | Inoltro CSR e uso della policy durante il provisioning |
| Utente amministratore | scope delle role assignment | Owner o User Access Administrator, o permesso equivalente | Creazione delle role assignment mancanti |

`Owner` e' un ruolo control-plane e non sostituisce automaticamente i ruoli data-plane. Shipyard assegna i ruoli dati allo scope piu stretto: il singolo Hub o DPS.

## Preflight e propagazione

La procedura controlla prima di generare materiale crittografico:

- esistenza del DPS nel resource group;
- esistenza dell'enrollment group;
- accesso Microsoft Entra al data-plane DPS.

Se un default non esiste e c'e una sola risorsa valida, lo script la seleziona e stampa un warning. Se le alternative sono multiple, si ferma per evitare una scelta implicita.

Quando manca un ruolo, Shipyard lo assegna e verifica la propagazione con polling numerato. Una role assignment riuscita non implica propagazione immediata al servizio.

## Sicurezza operativa

- Non committare la configuration root.
- Non distribuire `device-private-key.pem` con slide, repository o handout.
- Proteggere backup e ACL della cartella `certificates`.
- La password PFX/P12 e' secret e non viene salvata in `settings.json`.
- Eliminare chiavi e CSR dei tentativi falliti se non devono essere conservati per diagnosi.
- Usare device ID stabili e privi di segreti.
- La preview non e' raccomandata per produzione senza una valutazione specifica.

## Riferimenti Microsoft

- [Certificate management overview](https://learn.microsoft.com/en-us/azure/iot/iot-certificate-management-overview)
- [Device certificate issuance](https://learn.microsoft.com/en-us/azure/iot-hub/concept-certificate-issuance)
- [DPS access with Microsoft Entra ID](https://learn.microsoft.com/en-us/azure/iot-dps/concepts-control-access-dps-azure-ad)
- [Create or edit a certificate policy](https://learn.microsoft.com/en-us/azure/iot/how-to-create-edit-certificate-policy)
- [Azure built-in roles](https://learn.microsoft.com/en-us/azure/role-based-access-control/built-in-roles)

