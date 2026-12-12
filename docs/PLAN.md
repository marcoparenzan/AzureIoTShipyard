# AzureIoTHarness — plan: Shipyard as the reference, REST libraries, Fabric RTI

Status (2026-12-12): **Phases 0–2 done; phases 3, 4 and 5 in progress** (resource groups, hub, DPS, ADR devices, enrollment groups; a device registration with ADR certificate and telemetry verified live). Verification details in [`OPENPOINTS.md`](../OPENPOINTS.md); inventory in [`api/INVENTORY.md`](api/INVENTORY.md). Decisions still open are listed in [§9](#9-open-decisions).

## 1. Goal

Today the same Azure IoT knowledge lives in three places that drifted apart:

| Where | Technology | State |
|---|---|---|
| `WPC2026/AzureADRIoTHubLib` + 29 notebooks | PowerShell on `az` CLI + a few `az rest` calls | **Most complete, verified live on Azure** (ADR, DPS, certificates, renewal, revocation, disable, Event Grid, Device Update, Fabric) |
| `AzureIoTShipyard/procedures` | PowerShell on `az` CLI (~5,600 lines), run by a .NET 11 Desktop/Console | Older; the IoT Hub/ADR part predates WPC |
| `AzureIoTForge/src/AzureIoTForge.Azure` | C# on `Azure.Devices`, `Provisioning.Service`, ARM over `HttpClient` | Written independently |

Target:

1. **AzureIoTShipyard becomes the reference project**: one C# library that calls Azure **only through REST** (no Azure SDK, no `az` CLI, no MSAL), fully documented per operation, plus **scenarios** built on it, driven by a **CLI**, a **Blazor UI** and **JupyterSharp samples**.
2. **Fabric Real-Time Intelligence (RTI)** becomes a **separate project** with its own REST library: strategic, reusable outside IoT Hub.
3. **WPC2026 stays frozen** as history and as the live-verified source the new code is checked against.
4. **AzureIoTForge adapts afterwards** (not touched until the library is stable).

## 2. Principles

- **REST only.** `HttpClient` + `System.Text.Json` + `System.Security.Cryptography`. Every call has an explicit `api-version`. No package dependency outside the BCL (exception to decide: test libraries).
- **The documentation is a product.** Each operation is documented once, in a fixed format ([§5](#5-documentation-format)), and the code links to it. The REST-only choice is what makes this documentation complete: nothing is hidden behind a CLI or SDK.
- **Evidence labels from WPC `CONCEPTS.md`** are reused everywhere: **Observed** / **Documented** / **Practice** / **Not proven**.
- **Idempotent operations.** Every "create" is "ensure": it reads first, creates or reuses, reports which. Every operation that starts an LRO can wait or return the operation handle.
- **One source per fact.** Scenarios compose library operations; CLI, UI and notebooks call scenarios or operations, never REST directly.
- Suite rules: `net11.0` only, MIT (c) 2026 Marco Parenzan, packages to `D:\Dev\NuGetLocalFeed` with `x.y.z-net11-preview.n`, build output and logs in `D:\Dev\BuildArtifacts`, docs README / USAGE (installation first) / ARCHITECTURE / ROADMAP / OPENPOINTS per project.

## 3. Projects and boundaries

```text
                 ┌───────────────────────── AzureIoTShipyard (reference) ─────────────────────────┐
                 │                                                                                │
 JupyterSharp ──►│  Shipyard.Cli      Shipyard.Ui (Blazor)      samples/*.ipynb                   │
  samples        │        │                  │                       │                            │
                 │        └──────────► Shipyard.Scenarios ◄──────────┘                            │
                 │                          │                                                     │
                 │        ┌─────────────────┼──────────────────────┐                              │
                 │        ▼                 ▼                      ▼                              │
                 │  AzureIoT.Rest      AzureIoT.Pki         AzureIoT.Device (HTTPS/MQTT device)   │
                 │  (ARM + Hub + DPS   (CA, CSR, chains,    (registration, renewal, telemetry)    │
                 │   + ADR + EG + DU)   PEM, verification)                                        │
                 │        └──────────────┬──────────────────────┘                                │
                 │                       ▼                                                        │
                 │                DotNetAzureHarness.RestCore (auth, HTTP, LRO, paging, errors)  │
                 └───────────────────────┬────────────────────────────────────────────────────────┘
                                         │ package (local feed)
                 ┌───────────────────────┴──────── FabricShipyard (new project) ──────────────────┐
                 │  Fabric.Rest    (workspaces, Eventhouse, KQL DB, Eventstream, Kusto mgmt/query) │
                 │  Fabric.Pipelines    (IoT Hub → Eventstream → Eventhouse, contracts, verify)    │
                 │  CLI + samples                                                                  │
                 └────────────────────────────────────────────────────────────────────────────────┘

 AzureIoTForge (later) ──► consumes AzureIoT.Rest / AzureIoT.Pki packages instead of Azure SDKs
 WPC2026 (frozen)      ──► reference behaviour; nothing depends on it
```

Names are placeholders ([§9](#9-open-decisions), D1).

`DotNetAzureHarness.RestCore` is shared by both projects: a package in its own repository, consumed from the local feed (D2).

## 4. Library scope

### 4.1 `DotNetAzureHarness.RestCore`

| Area | Content |
|---|---|
| Authentication (all REST, no MSAL) | `ITokenProvider`; providers: Azure CLI token cache (reads `az account get-access-token` output — optional, the only process call, D3), OAuth2 **device code**, **client secret**, **client certificate** (signed JWT assertion), **managed identity** (IMDS). Token per audience: ARM, IoT Hub, Fabric, Kusto, Event Grid, Device Update. |
| SAS | IoT Hub and DPS shared access signature generation (service and device). |
| HTTP | Retries with `Retry-After`, throttling (429), correlation id, request/response logging with redaction of secrets, dry-run that prints the request instead of sending it. |
| ARM | Resource id parsing/building, LRO (`Azure-AsyncOperation`, `Location`, `provisioningState`), `nextLink` paging (already solved in Shipyard Desktop browse), error model. |
| Recording | Optional request/response recorder used to produce documentation examples and test fixtures. |

### 4.2 `AzureIoT.Rest` — derived from WPC first, then Shipyard

| Area | Operations (from WPC functions / notebooks unless noted) |
|---|---|
| Resource group, providers | ensure RG, register providers (Shipyard `azure-resource-group`) |
| IoT Hub (ARM) | create in three modes (Hub only, Hub + classic DPS, Hub + DPS + ADR — Shipyard Nov 2026 simplification), show, routes/endpoints (Event Hub-compatible custom endpoint for Fabric, notebook 17b), message counts (`Get-HubMessageCounts`), role assignment for data access (`Grant-HubDataAccess`) |
| IoT Hub (data plane) | device identities, twins, direct methods, jobs, certificate acceptance check (`Test-HubAcceptsCertificate`) |
| DPS (ARM + service) | create/link Hub, CA certificate upload and proof of possession (`Register-DemoDpsCa`, `New-DemoVerificationCert`), enrollment groups with X.509 attestation, registrations status |
| ADR | namespace (+ wait: `Wait-AdrNamespace`), Root/Issuing CA and certificate policy, export CA certificates (`Export-AdrCaCertificates`), devices (create, properties, enable/disable, state: `Set-AdrDevice*`, `Get-AdrDeviceState`), groups (`New/Update/Remove-AdrGroup`, members), revocation (`Revoke-AdrDeviceCertificates`), autonomous devices (notebook 06) |
| Event Grid namespace (MQTT broker) | namespace, clients (by thumbprint and by certificate), client groups, permission bindings, topic spaces; MQTT acceptance check (notebooks 20–21, `Test-MqttBrokerAcceptsCertificate`) |
| Azure Update Service + ADR jobs | update instance (`Microsoft.DeviceUpdate/updateInstances`) linked to the ADR namespace, storage staging, import, ADR groups/jobs/runs, faulty-update rollback (notebooks 14a–14d, 15). Not the older Device Update for IoT Hub |
| Teardown | ordered deletion of everything a scenario created (notebook 99) |
| Later, from Shipyard | network foundation, VM, AKS (REST is fine); **AIO and Arc see D6** |

### 4.3 `AzureIoT.Pki`

From WPC `Certificates` area: local CA, bootstrap CA per fleet, CSR, leaf, verification certificate, issued chain export, certificate summary, PEM read/write. Pure .NET (`CertificateRequest`, `X509Certificate2`), no openssl. Signed payloads (WPC `Payload` area, notebook 16) go here too.

### 4.4 `AzureIoT.Device`

The device side the WPC PowerShell device implements (`Device` area, `device/su-agent`): DPS registration over HTTPS with X.509, ADR CSR / operational certificate renewal, telemetry, update check. Transport: HTTPS first (no dependency); MQTT 3.1.1 hand-written minimal client second (WPC already builds the CONNECT packet: `New-MqttConnectPacket`). Must respect `AzureIoTForge/docs/DEVICE-CONTRACT.md` so PyGate and this device stay interchangeable.

### 4.5 FabricShipyard: `Fabric.Rest` and `Fabric.Pipelines` (separate project)

| Area | Content | Source |
|---|---|---|
| Fabric REST | workspaces, Eventhouse, KQL database, Eventstream (create with definition, topology read), Lakehouse (later) | WPC 17a, 19 |
| Kusto REST | management commands (tables, ingestion mappings, functions, policies), queries | WPC 17a, Ontly `fabric/*.kql` |
| Pipelines | IoT Hub → Eventstream custom endpoint → Eventhouse; Event Grid MQTT → Eventstream (to evaluate); event contract versioning (Ontly `09-eventstream-contract.json`); end-to-end verification (WPC 19: Hub counts, route, topology, rows in table, fields) | WPC 17a–19, OntlyIndustrial |
| Manual step | Hub identity enablement in Fabric is manual today (17b "Un passo a mano"): document it, check whether a REST path exists | WPC 17b |

## 5. Documentation format

One page per operation, `docs/api/<area>/<operation>.md`:

```text
# Ensure IoT Hub (mode: Hub + DPS + ADR)
Purpose            one sentence
REST               PUT https://management.azure.com/subscriptions/{sub}/resourceGroups/{rg}/providers/Microsoft.Devices/IotHubs/{name}?api-version=…
Auth               ARM token (audience …), required role …
Request            body with every field explained; minimal and full example
Response           fields used by the library
Long-running       how completion is detected; typical duration (Observed)
Idempotency        what happens on re-run
Errors             codes seen live, cause, fix (Observed / Documented)
az equivalent      the CLI command, for teaching
C#                 the library call
Used by scenarios  links
Evidence           label + date + where it was observed (WPC notebook n)
```

Plus per area a concept page (re-using WPC `CONCEPTS.md` and Shipyard `CERTIFICATE-FLOW.md` / `TEACHING-GUIDE.md`) and one page per scenario. The examples are produced by the recorder (§4.1), with ids and secrets redacted (the subscription id incident on WPC2026 is the reason).

## 6. Scenarios

A scenario is a named, parameterised sequence of library operations with preconditions, outputs saved in the Shipyard project folder, verification steps and teardown. The initial catalogue mirrors the WPC notebooks:

| # | Scenario | WPC source |
|---|---|---|
| S1 | Infrastructure: RG, Hub (3 modes), DPS, ADR namespace and PKI | 01 |
| S2 | Bootstrap CA per fleet, upload and verify in DPS | 02a |
| S3 | Enrollment group with X.509 attestation | 02b |
| S4 | Device first registration and verification | 02c, 03, 04 |
| S5 | Credentials inventory | 05 |
| S6 | Renewal and verification | 07, 08 |
| S7 | Revocation and verification | 09, 10 |
| S8 | New registration after revocation | 11 |
| S9 | Disable / re-enable and verification | 12, 13 |
| S10 | Autonomous ADR device | 06 |
| S11 | Event Grid MQTT broker with ADR certificates | 20, 21 |
| S12 | Certificate API | 22 |
| S13 | Azure Update Service: instance, import, ADR job, faulty update | 14a–14d, 15 |
| S14 | Signed payload | 16 |
| S15 | Fabric RTI pipeline (uses FabricShipyard) | 17a, 17b, 18, 19 |
| S99 | Teardown | 99 |
| later | Network, VM, AKS, AIO from current Shipyard procedures | Shipyard |

## 7. Front ends

| Front end | Plan |
|---|---|
| **CLI** | Replace/extend `AzureIoTShipyard.Console` (Spectre.Console, already .NET 11): `shipyard scenario run S6 --project <name>`, `shipyard op iothub ensure …`, `--dry-run` printing REST requests, `--json` output. Non-interactive first, interactive menus kept. |
| **Blazor UI** | Evolve `AzureIoTShipyard.Desktop` (WinForms + BlazorWebView): scenario catalogue, parameters, run with live log, project resource inventory (already exists), per-operation doc page shown next to the step. Hosting choice: D5. |
| **JupyterSharp samples** | `samples/` in Shipyard (and in FabricShipyard): one notebook per scenario, C# cells calling the library, Italian/English choice D7. They take the role the WPC PowerShell notebooks had, on the new code. Run only with `jupytersharp`. |

## 8. Phases

Each phase ends with build 0 warnings, tests green, docs updated, and an explicit statement of what was verified live and what was not.

| Phase | Content | Done when |
|---|---|---|
| **0. Inventory** | Extract from WPC every Azure call (CLI and REST) with api-version, body and observed result; map each to a library operation; map Shipyard procedures to the same list; note what Forge already does in C#. Output: `docs/api/INVENTORY.md` in Shipyard. | Every WPC function and notebook cell that touches Azure is mapped |
| **1. RestCore** | Auth providers, SAS, HTTP pipeline, LRO, paging, errors, recorder, dry-run. | Unit tests on fixtures; live: get a token and list resource groups |
| **2. Pki** | Port WPC `Certificates` + `Payload`. | Byte-level compatibility checked against certificates produced by WPC (chains accepted by the same verification) |
| **3. AzureIoT.Rest — core path** | RG, Hub (3 modes), DPS, ADR, enrollment groups, device identities; docs pages in the §5 format. | Scenarios S1–S4 run live end-to-end from a test harness, results compared with WPC Observed notes |
| **4. Device** | HTTPS registration, renewal, telemetry; contract tests against DEVICE-CONTRACT. | S4, S6–S9 live with the C# device |
| **5. Scenarios + CLI** | Scenario engine, S1–S14, S99; CLI. | All scenarios runnable from CLI with `--dry-run` and live |
| **6. FabricShipyard** | New repository, Fabric + Kusto REST, IoT Hub pipeline, verification; S15. | Messages from S4 devices visible in the Eventhouse table, verified by the library |
| **7. Blazor UI** | Desktop rewired on scenarios; old PowerShell runner kept only for procedures not yet ported. | UI opened and every scenario started from it (stated explicitly, not assumed) |
| **8. JupyterSharp samples** | One notebook per scenario, both projects. | Each notebook executed in `jupytersharp` |
| **9. Shipyard legacy procedures** | Network, VM, AKS to REST; AIO/Arc per D6; remove PowerShell procedures replaced. | No procedure left in PowerShell except those D6 keeps |
| **10. Forge adaptation** | Replace `Azure.Devices` / `Provisioning.Service` / ARM code with the packages; credential census on the new PKI. | Forge tests green, live preflight unchanged |

Phases 2 and 6 can run in parallel with 3–5 once phase 1 is done.

## 9. Open decisions

| # | Decision | Proposal |
|---|---|---|
| D1 | Names | **Decided 2026-12-11:** Fabric project = FabricShipyard; libraries `AzureIoT.RestCore` / `AzureIoT.Rest` / `AzureIoT.Pki` / `AzureIoT.Device`, `Fabric.Rest` / `Fabric.Pipelines` |
| D2 | Where `RestCore` lives | **Changed 2026-12-12:** in `DotNetAzureHarness` (`DotNetAzureHarness.RestCore`), consumed as a package. FabricShipyard lives in the new `AzureDataHarness` and has nothing about IoT; IoT depends on Data, never the reverse |
| D3 | Authentication providers | **Decided 2026-12-11:** device code is the dependency-free default; Azure CLI token as optional convenience; client secret, client certificate, managed identity |
| D4 | Hub data plane auth: SAS keys or Entra only | Both; Entra default, SAS for compatibility (WPC used `iothubowner` connection strings in places) |
| D5 | Blazor hosting | Keep WinForms + BlazorWebView desktop (exists, tested); a Blazor Server host could be added later from the same components |
| D6 | AIO and Arc: `az iot ops init/create` and `connectedk8s` install agents and Helm charts on the cluster — not plain REST | Keep them as PowerShell procedures, out of the REST library, documented as the exception |
| D7 | Language of samples and docs | Docs in English (global rule); samples English, Italian copies only for talks |
| D8 | Repository layout | Libraries inside the Shipyard repo (one solution); FabricShipyard new repo under `AzureIoTHarness` |
| D9 | Live test environment | A dedicated resource group / subscription for live tests, ids kept outside the repos (`D:\Configurations\…`) |
| D10 | Device MQTT client | HTTPS first; minimal MQTT 3.1.1 later, only if a scenario needs it |

## 10. Risks

- **ADR and Event Grid MQTT are preview**: api-versions change. Mitigation: api-version per area in one place, live smoke tests per phase, Observed dates in docs.
- **Scope**: a full REST surface is large. Mitigation: only operations used by a scenario get implemented and documented.
- **Losing the teaching value of the CLI**: mitigated by the "az equivalent" line in every doc page and `--dry-run`.
- **Secrets and ids leaking into public repos** (already happened in WPC2026): recorder redaction on by default, a pre-commit check for GUID-like subscription ids and keys.
- **Forge drift** while Shipyard is rebuilt: Forge stays frozen until phase 10.

## 11. Next step

Phase 0 done. Phase 1 (`AzureIoT.RestCore`) started 2026-12-11 with D1 (library names), D2 (RestCore in the Shipyard repo) and D3 (device code default, Azure CLI token optional) accepted as proposed.
