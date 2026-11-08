# Azure AIO

Procedura in 16 step per installare Azure IoT Operations. Tutti i comandi Azure e Kubernetes del deployment sono eseguiti dentro la distribuzione WSL selezionata.

Ogni step include obiettivo, risultato atteso e note didattiche nel manifest. Azure IoT Shipyard li presenta come schede sequenziali con una pausa prima del comando, in modo che lo stesso flusso possa essere usato come installazione operativa, demo o laboratorio guidato.

Prima degli step 2-3, configurare una distribuzione di laboratorio con sudo non interattivo oppure eseguire manualmente le operazioni che richiedono la password. Lo step 14 richiede un namespace ADR gia' esistente; il relativo resource ID e' un parametro esplicito e non piu' un include implicito di un altro scenario.
