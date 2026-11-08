# Azure Kubernetes

Cluster Kubernetes locale (WSL + k3s) collegato ad Azure Arc. È il prerequisito di *Azure AIO*.

Operazioni:

- **Prepara host Kubernetes**: distribuzione WSL, cluster k3s e Azure CLI sul computer locale. Lavora solo in locale.
- **Collega il cluster ad Azure Arc**: login (in WSL), resource provider, resource group (esistente o nuovo) e connessione del cluster ad Arc.

Il resource group usa lo stesso parametro (`SHIPYARD_AIO_RESOURCE_GROUP`) di *Azure AIO*, quindi il valore si propaga.

## Implementazione

Lo script è di questa procedura (step 01-07). Login e registrazione dei provider in WSL sono funzioni condivise di `_shared/powershell/Shipyard.Common.ps1` (`Connect-ShipyardWslAzure`, `Register-ShipyardWslProviders`), usate anche dal preambolo di *Azure AIO*.

Assunzione: «Kubernetes» è il cluster k3s su WSL collegato con Arc. Un AKS sarebbe una procedura diversa.
