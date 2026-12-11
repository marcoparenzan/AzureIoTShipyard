# Azure IoT Hub

Crea uno IoT Hub in una di tre modalita', ognuna con i propri certificati (nessuna procedura separata per i certificati: la gestione dei certificati verra' aggiunta in seguito):

| Operazione | Cosa crea | Certificati |
|---|---|---|
| IoT Hub + certificati (storico) | Solo IoT Hub Standard | I device usano un certificato self-signed (thumbprint), generato dalla procedura Device |
| IoT Hub + DPS + certificati | Hub, DPS classico collegato (`linked-hub`), enrollment group | CA self-signed del progetto (`certificates/_classic-ca/`); enrollment con attestation CA. **Non ancora collaudato contro Azure** |
| IoT Hub + DPS + ADR + certificati | DPS e Hub collegati a un namespace ADR esistente, Root CA, Issuing CA e policy, enrollment group | CA ADR per i certificati operativi, CA di bootstrap locale per l'attestation del gruppo |

Ogni modalita' scrive sull'Hub il tag `provisioning` (`direct`, `dps` o `adr`): lo legge la procedura Device per scegliere il flusso. Due verifiche in sola lettura: «Verifica» (qualsiasi modalita') e «Verifica ADR».

Nella modalita' ADR crea prima DPS e poi IoT Hub, abilita le rispettive identita' di sistema e li collega al namespace con `az iot adr ns link`; poi crea Root CA, Issuing CA e policy (stesso step di `azure-iot-adr`) e l'enrollment group. Eseguire prima `azure-iot-adr` per il namespace. Con un DPS collegato ad ADR l'elenco dei linked hub e' in sola lettura (errore 409313): i link del namespace sono quelli che contano, e il pannello «Linked hubs» del portale resta vuoto.

L'integrazione ADR richiede uno IoT Hub Standard (`S1`, `S2` o `S3`); `F1` non e' supportato.

La public preview ADR + IoT Hub e' disponibile in `australiaeast`, `japaneast`, `centralus` e `uksouth`. Namespace, DPS e IoT Hub devono essere nella stessa regione.

Per enrollment group, CSR, certificato operativo e ruoli data-plane vedere [Certificati, provisioning e RBAC](../../docs/CERTIFICATE-FLOW.md).
