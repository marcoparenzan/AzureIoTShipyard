# Scenarios

Phase 5 of the [plan](PLAN.md). A scenario is a named, rerunnable sequence of library operations with its own verification. Code: `src/AzureIoT/Shipyard.Scenarios`; command: `scenario` in `src/AzureIoTShipyard.Console`.

## Prerequisites

- .NET 11 SDK, Azure CLI signed in. If the tenant requires MFA for changes, use an `az` configuration folder whose token has it (setting `azureConfigDir`).
- A subscription with `Microsoft.Devices` and `Microsoft.DeviceRegistry` registered, and the right to create resources and role assignments (Owner, or Contributor plus User Access Administrator).
- Infrastructure: run S0 to create it, or point the settings at an existing hub, DPS and linked ADR namespace (then you also need the data roles on DPS and hub).

## Run

```powershell
cd src
dotnet run --project AzureIoTShipyard.Console -- scenario list
dotnet run --project AzureIoTShipyard.Console -- scenario show S7

dotnet run --project AzureIoTShipyard.Console -- scenario init --project demo `
  --set subscriptionId=<id> --set resourceGroup=<rg> --set hubName=<hub> --set dpsName=<dps> `
  --set adrNamespace=<ns> --set issuingCa=<ca> --set certificatePolicy=<policy>

dotnet run --project AzureIoTShipyard.Console -- scenario run S1 S2 S3 S4 S6 S7 S8 S9 S99 --project demo
```

`--trace` prints every REST request (secrets redacted). `--config-path` changes the configuration root (default: `AZURE_IOT_SHIPYARD_CONFIG_PATH`). Exit code: 0 all verifications passed, 1 a verification or a call failed, 2 wrong usage or incomplete settings. A failed verification stops the run.

## Catalogue

| Id | What it does | Needs | Verifies |
|---|---|---|---|
| S0 | Creates resource group, ADR namespace, DPS, hub, roles, ADR links, root and issuing CA, policy (`location` setting, default `uksouth`); keeps what exists | — | — |
| S1 | Reads resource group, hub, DPS, ADR namespace | — | they exist |
| S2 | Creates the fleet's bootstrap CA (once) and verifies it on DPS | S1 | CA verified |
| S3 | Enrollment group on that CA, ADR issuer, static hub | S2 | group issues from the CA |
| S4 | Registers the device with a CSR | S3 | hub accepts |
| S6 | Registers again (renewal) | S4 | new accepted, previous still accepted |
| S7 | Revokes the device certificates in ADR | S4 | current and previous refused |
| S8 | Registers after revocation | S7 | new accepted, revoked refused |
| S9 | Disables, then enables again and registers | S4 | refused while disabled, accepted afterwards |
| S15 | Eventhouse, table and Eventstream in the Fabric workspace `fabricWorkspace`; hub custom endpoint and route to the Eventstream; one device message | S4 | the message is in the table |
| S98 | Deletes the hub route, the Eventstream and the Eventhouse with its data | — | — |
| S99 | Deletes hub identity, ADR device, DPS registration, group, CA | — | — |
| S100 | Deletes hub, DPS and ADR namespace that S0 created (tag `shipyardOwner`); the resource group stays | — | — |

## What a project stores

`{configRoot}/scenarios/{project}/`: `settings.json`, `state.json`, the bootstrap CA and one folder per registration with keys and certificates. **It contains private keys**: keep it out of repositories. S99 removes the Azure objects and leaves the files.

Created names start with `namePrefix` (default `shy`): CA `shy-ca-robots`, group `shy-group-robots`, device `shy-robots-01`.

## Verification

S0 (from nothing, new names) followed by S1–S4 and S6–S9 passed against Azure on 2026-12-12. Offline tests cover the catalogue, the settings, role assignment, ADR link and caller claims, not the scenario flows.

Not verified: S0 repeated over a half-created or failed link; S0 run by a service principal.

S15 and S98 passed on 2026-12-12 on the same infrastructure and a workspace with an active capacity. S15 needs no manual step in Fabric: the route authenticates with the connection string of the Eventstream custom endpoint, which the scenario passes from Fabric to the hub resource without storing it. The hub keeps that key: run S98 to remove it.

Not implemented: S5, S10–S14, `--dry-run`, `--json`, the interactive menu, the desktop UI.
