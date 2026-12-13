# Open points

Items that are not finished, not verified, or waiting for a decision. Plan decisions D1–D10 are tracked in [docs/PLAN.md](docs/PLAN.md).

## Scenarios — phase 5, first part (2026-12-12)

- **Verified live in one CLI run**: S1–S4, S6–S9, S99.
- **Revocation seen by your own services (S12)**: right after a revocation the CRL does not yet list the certificate. On 2026-12-13, run a few minutes after S7, the revoked certificate was refused. The delay was not measured.
- S13 (Azure Update Service) and `--dry-run` / `--json` are not implemented. S0 was not tried over a half-created or failed ADR link, nor by a service principal.
- No offline test of the scenario flows (only catalogue and settings).
- The console project now references the libraries, so `AzureIoTShipyard.Desktop.Core` gets them transitively.


## REST library — phase 4, first part (`AzureIoT.Device`, 2026-12-12)

- **Verified live**: CA upload and verification, enrollment group with the ADR issuer, HTTPS registration with CSR, operational certificate, telemetry accepted by the hub; all removed afterwards. This closes the point about a device registering with the `AzureIoT.Pki` PKI and the INVENTORY point about DPS registration over HTTPS.
- **Lifecycle verified live (2026-12-12)**: renewal, revocation, registration after revocation, disable, registration while disabled (409000), re-enable. Results in [docs/api/DEVICE.md](docs/api/DEVICE.md). After a re-enable the hub did not accept the previous certificate within 95 s; only a new registration restored access. One run, HTTPS only.
- **Not done**: MQTT, comparison with Forge's `DEVICE-CONTRACT.md`.
- **Lookup by external id** reads the whole device list: fine for a lab, not for a large fleet.
- `AzureIoT.Device` has no retry policy of its own for throttling beyond the one of `RestClient`.

## REST library — phase 3, first part (`AzureIoT.Rest`, 2026-12-12)

- **Live, read-only, verified 2026-12-12** (after `az config set auto-upgrade.enable=no`): resource group, provider state, resource list (27), hubs (2), DPS (id scope present), ADR namespace (identity, linked DPS/hubs, `outboundIdentity`), ADR devices (14), authentication profile of a device (type `CertificateAuthoritySignedX509Certificate`). Hub `2023-06-30`, DPS `2025-02-01-preview` and ADR `2026-11-01` / `2026-11-02-preview` were accepted.
- **Writes need an MFA token** (tenant policy: 401 `RequestDisallowedByAzure`, `WWW-Authenticate: ... error="insufficient_claims", claims=...` asking for `acrs: p1`). The default `az` session never carried MFA: sign-ins reused the Windows broker (WAM) session. **What worked (2026-12-12):** a separate `AZURE_CONFIG_DIR` (`D:\Configurations\AzureIoTShipyard\azcli`) with `core.enable_broker_on_windows=false`, then `az login --tenant <id> --scope https://management.core.windows.net//.default --claims-challenge <claims from the header>` in the browser.
- **Writes verified live (2026-12-12)** with that token: ADR registry device create, disable (PATCH), get, delete, delete again returns false (`shy-test-01`, removed afterwards).
- **Ids in errors**: request and long-running-operation errors replace the subscription id with a placeholder (long-running ones since `DotNetAzureHarness.RestCore` `preview.2`, 2026-12-13). Error texts from Azure are otherwise shown as received: an `AuthorizationFailed` message can name the signed-in account and its object id.
- **Test environment (D9)**: resource group `rg-iot26-dev-uks-001` (uksouth). It is **not empty**: it holds the WPC demo resources. The user allowed destroying everything in it (2026-12-12). Even so, live tests use their own name prefix and delete only what they created, unless a full cleanup is asked for. Ids are kept in `D:\Configurations\AzureIoTShipyard\live.json`, outside the repos.
- **DPS and hub data plane verified live (2026-12-12)**: CA verification with the certificates of `AzureIoT.Pki` (this also closes the phase 2 point about DPS accepting its CA and verification certificates), X.509 enrollment group, hub device identity. Everything created was deleted.
- **The library does not sign in again by itself on a claims challenge**: it only exposes `AzureRestException.Claims`.
- **ADR namespace body** of `Adr.EnsureNamespaceAsync` (SystemAssigned identity, empty properties) was accepted live by edge step 7 (2026-12-12).
- **`revokeCertificates` body and result** not verified (preview api-version).

## REST library — phase 2 (`AzureIoT.Pki`, 2026-12-11)

- **PEM wrapping** is 64 columns (RFC 7468) instead of WPC's 76: read by .NET and accepted by DPS; not sent to Event Grid.
- **ADR critical extension** `1.3.6.1.4.1.311.133.1.1.1`: tolerated by name on the leaf with `ChainValidationOptions.AdrDevice`. Its meaning is not documented by Microsoft (as far as checked); it should be revisited if Microsoft documents it or drops the critical flag.
- **CA keys on disk** (`ca-key.pem`) as in WPC: lab only. Key Vault / HSM custody is "Practice" in WPC `CONCEPTS.md` and is not implemented.

## REST library — phase 1 (`AzureIoT.RestCore`, 2026-12-11)

- **Not verified live**: `ClientSecretTokenProvider` and `ClientCertificateTokenProvider` (need an app registration; the PS256 + `x5t#S256` client assertion has not yet been accepted by a real tenant here), `ManagedIdentityTokenProvider` (needs code running in Azure).
- **Writes and long-running operations** were verified live later (registry devices, edge step 7). Which of the three long-running-operation paths were taken was not recorded.
- **Verified live, read-only**: Azure CLI token, ARM list of subscriptions and resource groups with paging, GET of a missing resource group returning null.
- **Refresh token in memory only**: a device code sign-in lasts as long as the process. A persisted, protected token cache (DPAPI on Windows) is to be decided.
- **Moved (2026-12-12)**: RestCore now is `DotNetAzureHarness.RestCore`, in its own repository, consumed from the local feed. The general ARM operations and the PKI followed (`DotNetAzureHarness.Rest`, `.Pki`). A fresh clone of this repository builds only after those packages have been packed; they are not on nuget.org.
- **Build output**: the new `src/AzureIoT/*` projects build into `D:\Dev\BuildArtifacts\AzureIoTShipyard\`. The older projects (Console, Desktop, Desktop.Core, tests) still build into `bin/obj` inside the repository; moving them is a separate change, because Desktop copies `procedures/` next to its executable.
- **Tooling**: `dotnet sln add` fails with `.slnx` for these projects ("Solution folder 'AzureIoT' already contains a project…") and does not save; `src/AzureIoTShipyard.slnx` was edited by hand.
- **Restore warnings `NU1900`** on the Desktop projects on 2026-12-11: `api.nuget.org` was not resolvable at that moment (vulnerability check only, the build succeeded).

## 2026-12-12: procedure di rete e VM rimosse

- Il desktop non crea più reti né VM: in DotNetAzureHarness ci sono libreria e notebook, non un'interfaccia.
- `DotNetAzureHarness.Rest` non compone i nomi: la convenzione `<progetto><ruolo><ambiente><region>` sta in `ResourceNaming` (vecchio desktop) e, per l'applicazione nuova, in `DotNetAzureHarness.Operations` (`TemplateNaming`).
- L'esplora risorse del desktop continua a mostrare VNet, subnet e VM esistenti.
- Dopo lo spostamento in DotNetAzureHarness (`0.1.0-net11-preview.2`) dei notebook in `samples` è stata rieseguita solo la prima cella; l'esecuzione completa contro Azure è precedente.

## 2026-12-12: new application (`Shipyard.App`)

- Tried on Azure from the application (Azure CLI session, existing resources): project settings, S1, S2, S3, S4, S5, S99. The confirmation of S0 was shown and declined.
- Tried from the application on 2026-12-13 on resources of its own, all verifications passed and everything removed afterwards: S0 to S12, S14, S99, S100, and Save project settings (on a throwaway project). S11 failed the first time because the new broker closed the connection; the probe now waits in that case, and in a second round S11 passed at the first run on a new broker. In that round S15 (one row in the Eventhouse) and S98 passed too.
- Not tried from the application: writes with a device code sign-in. Device code sign-in was completed on 2026-12-13, with the tenant filled in, and S1 passed with that token. S15 needs the Fabric capacity of the workspace to be running.
- The old desktop application, the console and the PowerShell procedures are still there and unchanged. Kubernetes, Arc and IoT Operations are now in `Shipyard.Edge` too (exceptions below); whether every IoT Hub device procedure has a counterpart in the new application has not been checked.

## 2026-12-12: edge module (`Shipyard.Edge`)

- The offline tests of Arc and IoT Operations use a fake machine, cluster and Azure.
- Verified live (2026-12-12/13): steps 1 to 11 (k3s with the Arc issuer, `cluster-connect` and `custom-locations` enabled, agent auto-upgrade off, Key Vault, identities, schema registry and namespace, `az iot ops init`, `create`, `secretsync enable`, `identity assign`) and on the devices: create, OPC UA endpoint, show, disable, enable, delete. With the `Low` broker profile the whole cluster used about 4 GB just after the deployment, with WSL limited to 12 GB.
- Devices need the api-version the cluster extension enables: `2026-11-01` was refused, `2026-04-01` is used. An extension upgrade may change this again.
- Not verified live: writing again a device left in `Failed`; the OPC UA endpoint was not connected to a server (no simulator in the cluster).
- Removal verified live (2026-12-13): delete the instance, disconnect from Arc, uninstall k3s; then the resource group was deleted. The Key Vault stays soft-deleted, so its name cannot be reused until it is purged.
- `connectivityStatus` appears in Azure some minutes after the agents connect or k3s restarts (5 to 6 in the runs here).
- On a machine where WSL is limited (`.wslconfig`, `memory=`), the module does not check that there is enough memory for Arc and IoT Operations.
- `az iot ops secretsync enable` and `identity assign` were kept in the CLI without checking whether plain ARM calls would do.
- Not carried over from the procedures: k9s and kubectl installation (WSL and Windows), the fixed tags of the Arc cluster, writing `~/.kube/config`.
- As before, the secret sync identity gets Contributor on the Key Vault; check whether it needs a data role too.
- Step 7 (schema registry and namespace) repeats over REST what `az iot ops schema registry create` does, read from the source of the extension; the storage account keeps public network access, as the registry needs it.
- Step 7 does not set the project tags that the old Azure IoT ADR procedure set.

## 2026-12-13: old procedures compared with `Shipyard.App`

Read from the sources; decides when the desktop application, the console and `procedures/` can be removed.

| Old procedure | In `Shipyard.App` |
|---|---|
| `azure-kubernetes` 01-07 | edge steps 1-4 |
| `azure-kubernetes` 08 (k9s, access from Windows) | missing |
| `azure-aio` | edge steps 5-11 |
| `azure-aio-device` | edge device operations |
| `azure-iot-adr` | S0 (namespace, CAs), edge step 7 (storage, schema registry); project tags not set |
| `azure-iot-hub` 01-08, 15 (ADR path) | S0, S2, S3 |
| `azure-iot-hub` 09-14 (classic DPS without ADR, CA registered on the hub) | "DPS without ADR" (2026-12-13), run live |
| `azure-iot-hub-device` (list, create, show, enable, disable, delete; ADR, classic DPS or thumbprint) | IoT Hub devices (2026-12-13): thumbprint and ADR; classic DPS devices in "DPS without ADR" |
| `azure-certificates` (parked, not shown in the old applications) | only S6-S8 (ADR); no primary/secondary thumbprint rotation |

The teaching notes of the procedures were rewritten in `docs/GUIDE.md` (2026-12-13), in English; they were not reviewed step by step on a live run, and what will disappear is listed in `docs/REMOVAL.md`. Also only in the old applications: the console `--dry-run`. The naming convention is in DotNetAzureHarness (`INamingConvention`, `naming.json`) and the application proposes names for IoT, edge and network resources; not verified by creating resources with them, and no hash suffix for globally unique names. The resource explorer of the old desktop was not compared.

Decisions (2026-12-13):

- Port: IoT Hub device operations, provider registration, sign-in again for MFA.
- Keep the classic DPS path: it is needed for the migration from IoT Central.
- Keep the naming convention, and make it pluggable.
- k9s: maybe integrated in the application; to be thought about.

Ported on 2026-12-13 (hub devices, provider registration, MFA):

- Run live on the hub of `shy-live`: list, show, create with a thumbprint, disable, enable, delete (test device, removed). **Not run live**: the access role, create through DPS with an ADR certificate, the provider registration (registered in the test subscription already), the MFA sign-in (no challenge was received), and the whole "DPS without ADR" group (hub, DPS and link creation, CA, enrollment group, device registration, CA on the hub, deletion). "Suggest resource names" was run from the application on a throwaway project.
- Classic DPS run live on 2026-12-13 (hub and DPS created, then deleted): steps 1 to 4, check and delete. It found a defect, now fixed: the test message used the device id of the scenarios instead of the one of the certificate, so any other device id was refused with 401. Not run: a migration of a real IoT Central device.

## 2026-12-13: documents moved to the new application

- The documents describe `Shipyard.App`; they were written from the sources. The steps were not followed again on a clean
  machine, and the links to the old applications are only in `docs/REMOVAL.md` and in short notes.
- The notebooks reference `Shipyard.Scenarios` `0.1.0-net11-preview.2`, packed on 2026-12-12 before the changes of
  2026-12-13 to the library: they do not get those changes until a new version is packed, published and referenced.
- Checked: that package and its dependencies restore from an empty cache with nuget.org and the public feed. The
  notebooks were not run again.
- `docs/lessons/IoT-Hub-ADR-Lezione.pptx` still follows the old procedures.
