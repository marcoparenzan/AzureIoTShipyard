# Azure IoT Shipyard - pacchetto AIO per Windows VM

Questa cartella e' il modello del pacchetto trasferibile. Il comando di pubblicazione copia qui accanto l'eseguibile self-contained, la procedura `azure-aio` e le funzioni PowerShell condivise.

Sulla VM Windows:

1. estrarre l'archivio in una cartella locale;
2. aprire PowerShell come amministratore;
3. eseguire `Initialize-AzureIoTShipyard.ps1 -ConfigPath D:\Configurations\AzureIoTShipyard -InstallAzAccounts`;
4. eseguire `Start-AzureIoTShipyard.cmd --config-path D:\Configurations\AzureIoTShipyard`;
5. scegliere lo step AIO da eseguire oppure `Esegui tutti gli step`.

Prerequisiti: Windows con WSL, modulo PowerShell Az.Accounts e Azure CLI disponibili, accesso Internet verso Azure e permessi Azure adeguati. Az.Accounts gestisce login e selezione guidata; Azure CLI esegue gli step IoT specifici. L'inserimento manuale resta disponibile. La prima inizializzazione della distribuzione WSL puo' richiedere input interattivo. Il supporto a una VM Linux nativa e' pianificato nella ROADMAP.
