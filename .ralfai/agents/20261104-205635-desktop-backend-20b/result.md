# desktop-backend - completed, applied

- id: `20261104-205635-desktop-backend-20b`
- started: 2026-11-04 20:56:35 +01:00, 485,2 s, 39 tool calls
- tokens: 489.724 in, 19.583 out
- read-only: src/AzureIoTShipyard.Desktop.Core/Contracts.cs, src/AzureIoTShipyard.Desktop.Core/AzureIoTShipyard.Desktop.Core.csproj, src/AzureIoTShipyard.Console/**, procedures/**

## Task

Implementa backend completo IDesktopService in src/AzureIoTShipyard.Desktop.Core/DesktopService.cs (contratto Contracts.cs già presente readOnly), riutilizzando modelli/catalogo/ConfigurationStore console. Constructor DesktopService(string configurationRoot,string proceduresRoot). Gestione projects ultimo progetto via state JSON root default crea default, valida nomi e impedisci traversal. Per progetto directory resources per tipologie, certificates logs scripts e config. Load/Save ConfigurationStore per progetto. ExpandSteps DFS con guardie cicli e validazione. ExecuteAsync process PowerShell no shell ArgumentList, env parametri applicabili e config root progetto, logs live file con redazione secret, cancellazione kill process tree, fail fast exit; dry run, validazione parametri, usa stessi script/arguments della console. ExportManualScript produce .ps1 per progetto con env config e parametri NON secret (richiedere secret interattivamente), esecuzione stessi step exit checking. BrowseAsync supporta TUTTE sorgenti browse console incluso DPS/enrollment via az CLI e configurationCertificate; esamina AzureParameterBrowser.cs e Azure.Browse.ps1 per contratti. Log device auth, cancellation. Aggiungi test xunit src/AzureIoTShipyard.Desktop.Tests (crea csproj manualmente net10.0) per progetti isolamento ultimo traversal dependency conditions export secrets. Non cambiare console/scripts esistenti. Elimina eventuale scaffolding nested src/AzureIoTShipyard.Desktop.Core/AzureIoTShipyard.Desktop.Core per evitare double compile. Build/test tuoi progetti.

## Acceptance

Core build e xunit tests pass; copertura di tutte sorgenti browse esistenti; riferisci limitazioni.

## Changes

- D src/AzureIoTShipyard.Desktop.Core/AzureIoTShipyard.Desktop.Core/AzureIoTShipyard.Desktop.Core.csproj
- D src/AzureIoTShipyard.Desktop.Core/AzureIoTShipyard.Desktop.Core/Class1.cs
- C src/AzureIoTShipyard.Desktop.Core/DesktopService.Browse.cs
- C src/AzureIoTShipyard.Desktop.Core/DesktopService.cs
- C src/AzureIoTShipyard.Desktop.Tests/AzureIoTShipyard.Desktop.Tests.csproj
- C src/AzureIoTShipyard.Desktop.Tests/DesktopServiceTests.cs
- C src/AzureIoTShipyard.Desktop.Tests/Program.cs

## Report

Implementerò il servizio riutilizzando catalogo e ConfigurationStore della console, con isolamento per progetto e snapshot del progetto durante esecuzione/browse. Aggiungerò un runner cancellabile con log redatti, export PowerShell senza segreti incorporati e browse per tutte le sorgenti esistenti; verificherò build Core e test xUnit senza modificare console o procedure.
La prima verifica è passata: 35 test, inclusi processi PowerShell reali per argomenti, fail-fast, export e cancellazione dell’albero processi. Tutte le sorgenti browse sono coperte tramite fixture del protocollo PowerShell e un processo CLI simulato; sto aggiungendo verifiche sul catalogo reale e sul cambio progetto durante un’esecuzione.
**MET**

Implementato `IDesktopService` con progetti isolati e ultimo progetto persistito, validazione anti-traversal, ConfigurationStore, DFS delle dipendenze, runner PowerShell cancellabile, log live redatti, dry-run ed export `.ps1` senza segreti incorporati.

**File modificati**
- Aggiunti `DesktopService.cs` e `DesktopService.Browse.cs`.
- Creato `src/AzureIoTShipyard.Desktop.Tests/` con csproj e test.
- Eliminati csproj e `Class1.cs` dello scaffolding annidato.
- Nessuna modifica a contratti, console o procedure read-only.

**Verifica:** build Core riuscita, zero warning/errori; **38 test passati**, copertura di tutte le 13 sorgenti browse, catalogo reale, isolamento, condizioni, export, fail-fast e cancellazione process tree.

**Da verificare dal coordinatore:** autenticazione e browse su Azure reale e distribuzione Windows Azure CLI MSI. I test cloud usano fixture; la redazione protegge il log del backend per segreti noti, non eventuali transcript autonomi degli script o valori trasformati/codificati. I callback log richiedono dispatch sul thread UI.
