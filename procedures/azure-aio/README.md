# Azure AIO

Procedura per installare Azure IoT Operations, in due operazioni:

- **Crea risorse di supporto** (step 01, 08-12): storage account, Key Vault, identity e schema registry. Usa `az` di Windows e **non richiede WSL**: il resource group AIO e la risorsa Arc/AIO (procedura *Azure Kubernetes*) devono gia' esistere. Lo step 01 fa login, subscription, resource provider ed estensione `azure-iot-ops`.
- **Crea istanza AIO** (step 04, 05, 13-16): lavora sul cluster, quindi i comandi Azure e Kubernetes sono eseguiti dentro la distribuzione WSL selezionata, dopo login e provider in WSL.

Ogni step include obiettivo, risultato atteso e note didattiche nel manifest. Azure IoT Shipyard li presenta come schede sequenziali con una pausa prima del comando, in modo che lo stesso flusso possa essere usato come installazione operativa, demo o laboratorio guidato.

Prima degli step 2-3, configurare una distribuzione di laboratorio con sudo non interattivo oppure eseguire manualmente le operazioni che richiedono la password. Lo step 14 richiede un namespace ADR gia' esistente; il relativo resource ID e' un parametro esplicito e non piu' un include implicito di un altro scenario.
