# workspace-ux - completed, applied

- id: `20261104-211210-workspace-ux-880`
- started: 2026-11-04 21:12:10 +01:00, 438,5 s, 56 tool calls
- tokens: 1.208.852 in, 16.390 out
- read-only: src/AzureIoTShipyard.Desktop.Core/**, procedures/**, src/AzureIoTShipyard.Desktop/Program.cs, src/AzureIoTShipyard.Desktop/AzureIoTShipyard.Desktop.csproj, src/AzureIoTShipyard.Desktop/wwwroot/**, src/AzureIoTShipyard.Desktop.UiTests/AzureIoTShipyard.Desktop.UiTests.csproj

## Task

Own src/AzureIoTShipyard.Desktop/Components/Workspace.razor and optional NEW components/code files under same Components folder, plus src/AzureIoTShipyard.Desktop.UiTests/WorkspaceTests.cs and new UI test files. Improve desktop UX significantly maintaining all existing functions: integrate @inject IResourceInventory Inventory (contract InventoryContracts.cs): local saved resource panel load per CurrentProject, save ResourceChoice from browse 'Aggiungi al progetto', select saved record into compatible parameter via explicit dropdown no arbitrary mismatching unknown IDs, delete local only with clear label. Browser distinguishes parameter picking vs generic explorer no misleading selection. Unsaved changes prompts before procedure/project switch/new project, Save/Discard/Cancel preserving destination; no secret persistence, reset stale resources ONLY if tenant/subscription actually changed, resource group change clear dependent azure resources incl manually entered known resource fields but do not erase unrelated certificate paths/region. Show required field validation before run, visible dependencies checked/marked automatically while allowing own step selection. Capture immutable execution snapshot at destructive confirmation so users cannot change context behind confirmation. Handle empty catalog. Responsive wrap toolbar/header for 1100px app; log panel auto-scroll optional only if necessary JS ES class module, don't touch wwwroot (skip JS if not needed). Include searchable procedures and sensible status. Add bUnit tests for dirty guards, identical context no reset, destructive confirmation, inventory selection; update fake DI IResourceInventory registrations. Do not change service contracts/backend/project csproj/Program. Build UI tests and run.

## Acceptance

Blazor build, bUnit tests pass with new UX behavior tests; existing tests maintained.

## Changes

- C src/AzureIoTShipyard.Desktop.UiTests/WorkspaceBehaviorTests.cs
- M src/AzureIoTShipyard.Desktop.UiTests/WorkspaceTests.cs
- M src/AzureIoTShipyard.Desktop/Components/Workspace.razor
- C src/AzureIoTShipyard.Desktop/Components/Workspace.razor.cs

## Report

Aggiornerò il workspace con inventario locale, selezione esplicita dei parametri compatibili e protezioni per modifiche non salvate ed esecuzioni distruttive. Manterrò i servizi invariati, aggiungendo validazione, dipendenze visibili e test bUnit per i flussi principali; verificherò build desktop e suite UI.
La build desktop/UI riesce e i 21 test bUnit passano, inclusi quelli esistenti. Ho anche verificato che `Program.cs`, che è fuori dal mio ambito di modifica, non registra ancora `IResourceInventory`: il coordinatore dovrà aggiungere quella registrazione per avviare il workspace nell’app reale.
**MET — scoped acceptance verified.**

Changed:
- `Workspace.razor`: local inventory panel, explicit compatible-parameter selection, local-only removal, searchable procedures, responsive wrapping, validation and confirmation dialogs.
- New `Workspace.razor.cs`: dirty-navigation guards, targeted context resets, secret filtering and captured execution snapshots.
- `WorkspaceTests.cs`: added inventory fake DI while retaining existing tests.
- New `WorkspaceBehaviorTests.cs`: coverage for guards, identical context, dependencies, destructive confirmation, inventory selection and empty catalog.

**Verification:** desktop/UI build succeeded; all **25 bUnit tests passed**, including existing tests. The existing WindowsBase warning was suppressed for the final build command.

**Coordinator must check:**
- Register a concrete `IResourceInventory` in `Program.cs`; the read-only version currently lacks it.
- Visually verify the WebView layout at 1100px and Azure browse/authentication flows.

No backend, contracts, project files, `Program.cs` or `wwwroot` files were changed.
