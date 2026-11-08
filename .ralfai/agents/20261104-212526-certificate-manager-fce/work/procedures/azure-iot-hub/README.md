# Azure IoT Hub

Crea prima DPS e poi IoT Hub, abilita le rispettive identita' di sistema e li collega a un namespace ADR esistente con `az iot adr ns link`. Eseguire prima `azure-iot-adr`; questa separazione consente di sostituire o rieseguire ciascun flusso indipendentemente.

L'integrazione ADR richiede uno IoT Hub Standard (`S1`, `S2` o `S3`); `F1` non e' supportato.

La public preview ADR + IoT Hub e' disponibile in `australiaeast`, `japaneast`, `centralus` e `uksouth`. Namespace, DPS e IoT Hub devono essere nella stessa regione.

Per enrollment group, CSR, certificato operativo e ruoli data-plane vedere [Certificati, provisioning e RBAC](../../docs/CERTIFICATE-FLOW.md).
