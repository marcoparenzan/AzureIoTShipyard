# Azure VM

VM Windows privata nella subnet `services` della VNet del progetto. Richiede la VNet creata con la procedura *Azure Network*, e il resource group delle VM (esistente o nuovo; vuoto = nome composto `<progetto><ambiente><region>`).

Operazioni: crea (NIC privata + VM) e verifica. La password amministrativa è un segreto: non viene mai salvata né scritta nei log.

## Implementazione

Lo script è di questa procedura (step 01, 06, 07, 09). Nomi, piano IP e validazione arrivano dal contesto di rete condiviso, `_shared/powershell/Shipyard.Network.ps1`, lo stesso usato da *Azure Network*: i parametri della rete (CIDR) restano qui perché il piano serve a risolvere nomi e subnet. Il nome della VM è limitato a 15 caratteri (nome computer Windows) e lo step di creazione si ferma con un messaggio chiaro se lo supera.
