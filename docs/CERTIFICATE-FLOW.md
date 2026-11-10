# Certificati, provisioning e RBAC

## Scopo

Questo documento descrive il flusso di creazione device con Azure Device Registry (ADR), Device Provisioning Service (DPS) e IoT Hub. Distingue credenziali di onboarding, certificato operativo, thumbprint e autorizzazioni del personale che esegue la procedura.

## Due credenziali con scopi diversi

Nel flusso ADR il device usa:

1. una credenziale di onboarding per autenticarsi a DPS;
2. un certificato operativo emesso dalla issuing CA ADR per autenticarsi a IoT Hub.

Shipyard usa un enrollment group con attestation a certificato X.509 come bootstrap. Una **CA di bootstrap** locale (ECC P-384, una per progetto, in `certificates\_bootstrap-ca\` nella configuration root) viene creata alla prima creazione del gruppo e il suo certificato (`bootstrap-ca.pem`) viene caricato sul gruppo con `--certificate-path`. Per ogni device Shipyard genera un certificato di bootstrap (`CN=<deviceId>`, client auth, 30 giorni) firmato da quella CA; DPS lo valida contro il gruppo e la richiesta di registrazione include la CSR. Le chiavi private (`bootstrap-ca-private-key.pem`, `bootstrap-private-key.pem`, `device-private-key.pem`) non lasciano il computer.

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

1. `azure-iot-adr`: namespace, Root CA, Issuing CA e certificate policy;
2. `azure-iot-hub`: DPS, IoT Hub, link ADR ed enrollment group;
3. `azure-iot-hub-device`: credenziali e provisioning del device.

Root e issuing CA devono avere nomi diversi. La convenzione consigliata e':

```text
Root CA:    <nome-ca>
Issuing CA: <nome-ca>-ica
Policy:     <nome-ca>-cp
```

La certificate policy deve riferirsi a una CA di tipo `ICA`, non alla Root.

## Modalita offerte dallo step device

### `x509_ca`

E' il flusso ADR completo:

1. riconferma DPS ed enrollment group;
2. verifica che entrambi esistano;
3. verifica RBAC data-plane DPS;
4. genera una chiave ECDSA NIST P-384;
5. genera una CSR PKCS #10 firmata SHA-384 con `CN=<deviceId>`;
6. genera il certificato di bootstrap del device, firmato dalla CA di bootstrap;
7. esegue la registrazione DPS autenticandosi con il certificato di bootstrap (`--certificate-file-path`/`--key-file-path`) e con `--csr`;
8. conserva la risposta originale e prova a esportare gli elementi X.509 riconoscibili.

Il `CN` deve coincidere esattamente con il registration ID. Il certificato e' emesso dalla policy ADR collegata all'enrollment group: non si passa direttamente il nome della CA al comando di registrazione.

### `x509_thumbprint`

E' il flusso self-signed. Il certificato non si genera in questa procedura: si crea con *Azure Certificates* (operazione «Genera certificato self-signed del device») e qui si seleziona. Sono disponibili due sorgenti:

- `existing_certificate`: seleziona `.cer`, `.crt`, `.pem`, `.pfx` o `.p12` (per esempio quello creato con Certificati) e calcola l'impronta;
- `manual_thumbprint`: richiede impronta primaria e, opzionalmente, secondaria.

IoT Hub memorizza soltanto i thumbprint. Non riceve il file del certificato o la chiave privata.

### `shared_private_key`

Crea la device identity classica con chiavi simmetriche gestite da IoT Hub. E' separata dal flusso ADR di emissione del certificato operativo.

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

