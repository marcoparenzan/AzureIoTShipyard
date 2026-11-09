# Azure AIO

Procedura per installare Azure IoT Operations su un cluster Arc **gia' esistente** (procedura *Azure Kubernetes*). Usa solo `az` di Windows: **non richiede WSL**. Due operazioni:

- **Crea risorse di supporto** (step 01, 09-11): Key Vault e identity nel resource group AIO esistente. Storage account e schema registry non sono piu' qui: si creano con la procedura *Azure IoT ADR* (step 06-07), nel resource group del namespace ADR. Lo step 01 fa login (device code), subscription, resource provider ed estensione `azure-iot-ops` (serve Azure CLI a 64 bit).
- **Crea istanza AIO** (step 01, 13-16): inizializza il cluster, crea istanza e broker, sincronizza i secret e assegna le identity. Lo step 13 (`az iot ops init`) deve raggiungere il cluster dal kubeconfig di Windows (`%USERPROFILE%\.kube\config`, copiato dallo step 08 di *Azure Kubernetes*).

Ogni step include obiettivo, risultato atteso e note didattiche nel manifest. Azure IoT Shipyard li presenta come schede sequenziali con una pausa prima del comando, in modo che lo stesso flusso possa essere usato come installazione operativa, demo o laboratorio guidato.

Lo step 14 richiede un namespace ADR e uno schema registry gia' esistenti (procedura *Azure IoT ADR*); il relativo resource ID e' un parametro esplicito e non piu' un include implicito di un altro scenario.
