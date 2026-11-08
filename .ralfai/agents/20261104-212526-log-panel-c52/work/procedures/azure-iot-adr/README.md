# Azure IoT ADR

Procedura autonoma per creare resource group, namespace Azure Device Registry con identita' outbound di sistema, root CA, issuing CA Microsoft e certificate policy. Non crea IoT Hub o DPS: questi sono nella procedura `azure-iot-hub`.

La gerarchia CA e i collegamenti con IoT Hub/DPS appartengono alla public preview ADR + IoT Hub. Le regioni attualmente supportate sono `australiaeast`, `japaneast`, `centralus` e `uksouth`; la procedura verifica anche che la subscription esponga le API preview prima di creare il namespace.

Root CA e Issuing CA sono due risorse distinte: la prima deve avere tipo `Root`, la seconda tipo `ICA`. Lo step convalida sia nomi sia tipi prima di creare la certificate policy, evitando che una Root venga riutilizzata accidentalmente come CA emittente.

L'implementazione corrente e' `powershell/procedure.json`; `az-cli/` e `notebook/` sono slot espliciti per implementazioni future.

Il ruolo della gerarchia nel provisioning device e' descritto in [Certificati, provisioning e RBAC](../../docs/CERTIFICATE-FLOW.md).
