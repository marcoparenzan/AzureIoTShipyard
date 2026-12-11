# Azure IoT Hub Device

Gestisce il ciclo di vita delle device identity: elenco, creazione e provisioning, dettaglio, abilitazione, disabilitazione ed eliminazione. Lo step di eliminazione e' distruttivo e richiede conferma nella UI.

Tutte le operazioni sul registry usano Microsoft Entra (`--auth-type login`) e sono compatibili con Hub configurati con `DisableLocalAuth=true`. Lo step `00` verifica `IoT Hub Data Contributor` sul singolo Hub, assegna il ruolo quando manca e attende la propagazione data-plane.

Lo step `02 - Crea device e credenziali` usa sempre certificati e non chiede il metodo: legge la modalita' dello Hub dal tag `provisioning` (`direct`, `dps`, `adr`; se manca la deduce dai collegamenti) e sceglie il flusso:

- `adr`: provisioning DPS con CSR e certificato operativo emesso dalla issuing CA ADR, con attestation del gruppo tramite certificato di bootstrap;
- `dps`: leaf firmato dalla CA self-signed del progetto e registrazione a DPS classico (non collaudato contro Azure);
- `direct`: certificato self-signed generato qui, IoT Hub registra il thumbprint.

Le chiavi simmetriche non sono piu' supportate. Con un DPS, DPS ed enrollment group vengono validati (vuoti = l'unico disponibile). La lettura dell'enrollment con Microsoft Entra richiede `Device Provisioning Service Data Contributor` sul singolo DPS; Shipyard lo verifica e attende la propagazione prima di generare la nuova chiave.

Chiavi, CSR, certificati e risposte DPS sono salvati sotto `certificates/<device-id>/<timestamp>/` nella configuration root. La chiave privata non viene inviata ai servizi Azure e non deve essere inclusa nel repository o nel materiale didattico.

Approfondimenti:

- [Certificati, provisioning e RBAC](../../docs/CERTIFICATE-FLOW.md)
- [Troubleshooting](../../docs/TROUBLESHOOTING.md)
- [Guida per presentazioni e corsi](../../docs/TEACHING-GUIDE.md)
