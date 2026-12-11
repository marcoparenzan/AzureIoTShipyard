# Azure IoT REST inventory

Phase 0 of [`../../../PLAN.md`](../../../PLAN.md) (`D:\Dev\AzureIoTHarness\PLAN.md`).

This page lists every Azure operation the WPC2026 demo performs, the REST call behind it, and where the same operation already exists in Shipyard and Forge. It is the work list for the REST library: **an operation is implemented and documented only if a row here needs it.**

Status: **inventory only**. No code was written and nothing was run against Azure to build this page.

## How this page was built (2026-12-11)

| Source | What was read |
|---|---|
| `WPC2026/AzureADRIoTHubLib/lib/**` | 51 functions: every `az` command, `az rest` and `Invoke-RestMethod` call |
| `WPC2026/notebooks/**` | 29 notebooks, every code cell that touches Azure |
| `WPC2026/device/su-agent/su-agent.cs`, `WPC2026/api/cert-api.cs` | Device-side Update Service protocol, certificate-authenticated API |
| Azure CLI extension `azure-iot` **1.0.0b2** (installed locally, `~/.azure/cliextensions/azure-iot`) | The REST path and default api-version behind each `az iot adr` / `az iot dps` command, from its generated SDK and providers |
| `AzureIoTShipyard/procedures/**` | Procedures, operations and steps (read only) |
| `AzureIoTForge/src`, `AzureIoTForge/device` | Read only, to note what already exists in C# / Python (Forge is not modified) |

### Labels

| Label | Meaning |
|---|---|
| **WPC-observed** | The call was made by WPC against real Azure resources (see WPC `CONCEPTS.md`, `OPENPOINTS.md`) |
| **Forge-live** | Verified live by Forge/PyGate (Forge `ROADMAP.md` step 11) |
| **CLI-source** | Path and api-version read from the CLI extension source; WPC used the CLI command, never the raw REST call |
| **Standard** | Well-known ARM/data-plane path; api-version **to pin in Phase 1** against Microsoft Learn |
| **Gap** | Something not yet known, or a manual step |

The library will use REST everywhere; the `az` column is kept for the documentation ("az equivalent").

---

## 1. API versions

| Surface | Host | api-version | Label |
|---|---|---|---|
| ADR (`Microsoft.DeviceRegistry`) | `management.azure.com` | `2026-11-01` used by WPC (`Wait-AdrNamespace`) and Forge; CLI default `2026-11-02-preview` | WPC-observed / CLI-source |
| Azure Update Service (`Microsoft.DeviceUpdate/updateInstances`) | `management.azure.com` | CLI default `2026-11-02-preview` | CLI-source |
| Update Service data plane (`/updates…`) | instance endpoint | from CLI SDK `duregistrydata`, to pin | CLI-source |
| DPS service API (enrollment groups, registrations) | `{dps}.azure-devices-provisioning.net` | CLI SDK lists `2026-06-01-preview` and `2026-11-02-preview`, to pin | CLI-source |
| DPS device registration with ADR CSR | `global.azure-devices-provisioning.net` (HTTPS) or MQTT | `2026-11-01` (Forge agent `dps.py`); CLI device registration `2026-10-01-preview` | Forge-live / CLI-source |
| DPS device registration, classic | same | `2019-03-31` (Forge agent) | Forge-live |
| IoT Hub device telemetry over HTTPS (mTLS) | `{hub}.azure-devices.net` | `2021-04-12` | WPC-observed |
| IoT Hub service data plane (identities, twins) | `{hub}.azure-devices.net` | CLI SDK `2026-11-01-preview` / `2026-10-01-preview`, to pin | CLI-source |
| IoT Hub, DPS, Event Grid, Storage, Monitor, Authorization (ARM) | `management.azure.com` | to pin | Standard |
| ARM role-assignment permissions check | `management.azure.com` | `2022-04-01` (CLI `adr/rbac.py`) | CLI-source |
| Fabric REST | `api.fabric.microsoft.com/v1` | path-versioned (`v1`) | WPC-observed |
| Kusto (Eventhouse KQL database) | `{queryServiceUri}/v1/rest/mgmt`, `/v1/rest/query` | path-versioned | WPC-observed |

## 2. Token audiences

| Audience (`resource` / scope) | Used for | WPC got it from |
|---|---|---|
| `https://management.azure.com` | All ARM operations | `az login` session |
| `https://iothubs.azure.net` | IoT Hub data plane with Entra (`--auth-type login`) | `az` |
| `https://azure-devices-provisioning.net` | DPS service API with Entra | `az` (Forge uses `azure-devices-provisioning.net/.default`) |
| `https://api.fabric.microsoft.com` | Fabric REST | `az rest --resource …` |
| `{queryServiceUri}` of the KQL database | Kusto mgmt/query | `az account get-access-token --resource $q` |
| `https://graph.microsoft.com` | Signed-in user object id (role assignments) | `az ad signed-in-user show` |
| none (X.509 mutual TLS) | Device → DPS, device → Hub, device → Event Grid MQTT, device → certificate API | local PEM files |

Data-plane roles the demo needed (WPC-observed): **IoT Hub Data Contributor** on each Hub (`Grant-HubDataAccess`, Owner of the subscription is not enough, propagation up to minutes), a DPS data role for enrollment groups (02a §2), an Update Service import role and Storage roles (14a §4–5).

---

## 3. Operations

Columns: **Op** = proposed library operation · **REST** = method and path (ARM paths start after `/subscriptions/{sub}/resourceGroups/{rg}/providers/`) · **WPC** = function or notebook § · **az** = command WPC ran · **Shipyard / Forge** = where it exists today.

### 3.1 Subscription, resource group, providers, RBAC

| Op | REST | WPC | az | Shipyard / Forge | Label |
|---|---|---|---|---|---|
| Account / subscription info | `GET /subscriptions/{sub}` | 01 §controls | `az account show` | Shipyard preflight | Standard |
| Ensure resource group | `PUT /subscriptions/{sub}/resourcegroups/{rg}` | `Assert-Az`, 01 §1 | `az group create` | `azure-resource-group` create | Standard |
| Delete resource group (teardown) | `DELETE /subscriptions/{sub}/resourcegroups/{rg}` (LRO) | 99 | `az group delete` | `azure-resource-group` delete | Standard |
| Provider state / register | `GET`, `POST …/providers/{ns}/register` | 01, 14a | `az provider show/register` | Shipyard preamble | Standard |
| Signed-in user object id | `GET https://graph.microsoft.com/v1.0/me` | `Grant-HubDataAccess`, 02a, 14a | `az ad signed-in-user show` | — | Standard |
| Ensure role assignment | `PUT {scope}/providers/Microsoft.Authorization/roleAssignments/{guid}` | `Grant-HubDataAccess`, 02a §2, 14a §4–5 | `az role assignment create/list` | — | Standard |

### 3.2 ADR namespace and links

| Op | REST (`Microsoft.DeviceRegistry/…`) | WPC | az | Shipyard / Forge | Label |
|---|---|---|---|---|---|
| Ensure namespace | `PUT namespaces/{ns}` (LRO) | 01 §1 | `az rest` | `azure-iot-adr` create | WPC-observed |
| Wait namespace provisioned | `GET namespaces/{ns}` → `properties.provisioningState` | `Wait-AdrNamespace` | `az rest` | — | WPC-observed |
| Assign namespace managed identity | `PATCH namespaces/{ns}` (identity) | 14a §1 | `az iot adr ns identity assign` | — | CLI-source |
| Link DPS / Hub / Update instance | `PUT namespaces/{ns}` (links are namespace properties; CLI `link.py` does get + create-or-replace) | 01 §2–3, 14a §3 | `az iot adr ns link dps/hub/su add/list/update/wait` | `azure-iot-hub` adr | CLI-source |
| Update instance link handshake | `POST updateInstances/{u}/linkPreflight`, `/linkInitiate`, `/linkNotify`, `/linkUpdate` (`Microsoft.DeviceUpdate`) | 14a §3, §6 | `az iot adr ns link su …` | — | CLI-source, **Gap**: order of calls to read from CLI `link_*.py` |

### 3.3 ADR PKI

| Op | REST | WPC | az | Shipyard / Forge | Label |
|---|---|---|---|---|---|
| Ensure CA (Root / Issuing) | `PUT namespaces/{ns}/certificateAuthorities/{ca}` (LRO) | 01 §4 | `az iot adr ns ca create/show` | `azure-iot-hub` adr | CLI-source |
| Activate / revoke-and-rotate CA | `POST …/certificateAuthorities/{ca}/activate`, `/revokeAndRotate` | not used | — | — | CLI-source |
| Ensure certificate policy | `PUT …/certificateAuthorities/{ca}/certificatePolicies/{p}` (LRO) | 01 §4 | `az iot adr ns ca policy create/show` | `azure-iot-hub` adr | CLI-source |
| Export ADR CA certificates | from the issued chain (local) | `Export-AdrCaCertificates` | — | — | local |

### 3.4 ADR devices (`az iot adr ns device` = `registryDevices`)

| Op | REST | WPC | az | Shipyard / Forge | Label |
|---|---|---|---|---|---|
| List / get device | `GET namespaces/{ns}/registryDevices[/{d}]` | `Get-AdrDeviceState`, 02c §7, 05 §7, 06 | `az iot adr ns device list/show` | Forge census (ADR) | CLI-source |
| Create device (autonomous, no credential) | `PUT …/registryDevices/{d}` (LRO) | 06 §1 | `az iot adr ns device create` | — | CLI-source |
| Update properties (manufacturer, model, software revision, attributes) | `PATCH …/registryDevices/{d}` (LRO) | `Set-AdrDeviceProperties`, `Initialize-DemoDevice`, 02c §6 | `az iot adr ns device update` | — | CLI-source |
| Enable / disable | `PATCH …/registryDevices/{d}` (`enabled`) | `Set-AdrDeviceEnablement`, 12, 13 | `az iot adr ns device update` | `azure-aio-device` enable/disable (AIO namespace) | CLI-source |
| Delete device | `DELETE …/registryDevices/{d}` (LRO) | 06 cleanup | `az iot adr ns device delete` | — | CLI-source |
| List authentication profiles | `GET …/registryDevices/{d}/authenticationProfiles` | 06 §3, 09 §3 | `az iot adr ns device auth list` | — | CLI-source |
| Revoke device certificates | `POST …/authenticationProfiles/{p}/revokeCertificates` (LRO) | `Revoke-AdrDeviceCertificates`, 09 | `az iot adr ns device auth revoke-certs` | — | CLI-source |
| Attributes, capabilities | `…/attributes/{a}`, `…/capabilities/{c}` | not used | — | — | CLI-source |

Note: the namespace also exposes `namespaces/{ns}/devices/{d}` (the AIO/asset device type). WPC uses only `registryDevices`. **Gap**: document the difference in the ADR concept page.

### 3.5 ADR groups and jobs

| Op | REST | WPC | az | Label |
|---|---|---|---|---|
| Ensure group (query-based) | `PUT namespaces/{ns}/groups/{g}` | `New-AdrGroup`, 06, 14c §2, 15 | `az iot adr ns group create/wait` | CLI-source |
| List / count members | `POST …/groups/{g}/listMembers`, `/countMembers` | `Get-AdrGroupMembers`, 15 §3 | `az iot adr ns group list-members/count` | CLI-source |
| Refresh members | `POST …/groups/{g}/refreshMembers` (LRO) | `Update-AdrGroup`, 15 §4 | `az iot adr ns group refresh` | CLI-source |
| Delete group | `DELETE …/groups/{g}` | `Remove-AdrGroup` | `az iot adr ns group delete` | CLI-source |
| Ensure job | `PUT namespaces/{ns}/jobs/{j}` (LRO) | 14c §3, 14d §2 | `az iot adr ns job create` | CLI-source |
| Delete job | `DELETE …/jobs/{j}` (LRO) | 14c §1, 14d | `az iot adr ns job delete` | CLI-source |
| Schedule run | `PUT …/jobs/{j}/runs/{r}` (LRO) | 14c §4, 14d §2 | `az iot adr ns job schedule` | CLI-source |
| Run status, summary, results | `GET …/runs/{r}`, `POST …/runs/{r}/getSummary`, `/listResults` | 14c §5, §7, 14d §4 | `az iot adr ns job run show/summary/results` | CLI-source |
| List runs | `GET …/jobs/{j}/runs`, `GET namespaces/{ns}/jobRuns` | 14c §1 | `az iot adr ns job run list` | CLI-source |
| Cancel / delete run | `POST …/runs/{r}/cancel` (LRO), `DELETE …/runs/{r}` | 14c §9, 14d | `az iot adr ns job run cancel/delete` | CLI-source |

Observed behaviour to carry into the docs (WPC-observed, 14c §4): a run fails immediately if no device has ever asked for updates.

### 3.6 Azure Update Service

| Op | REST | WPC | az | Label |
|---|---|---|---|---|
| Ensure update instance | `PUT Microsoft.DeviceUpdate/updateInstances/{u}` (LRO) | 14a §2 | `az iot adr ns su instance create/show` | CLI-source |
| Storage account + container for update files | `PUT Microsoft.Storage/storageAccounts/{s}`, `…/blobServices/default/containers/{c}` | 14a §5 | `az storage account/container create` | Standard |
| Init import manifest (v5) | local (manifest generation) | 14b §2 | `az iot adr ns su software-update init v5` | local |
| Stage files | blob upload `PUT https://{s}.blob.core.windows.net/{c}/{blob}` | 14b §3 | `az iot adr ns su software-update stage` | CLI-source (uses `azure-storage-blob`) |
| Import update | `POST {instance}/updates:import`, poll `GET /updates/operations/{id}` | 14b §3 | `stage` (same command) | CLI-source |
| List updates | `GET /updates/providers/{p}/names/{n}/versions` | 14b §4 | `az iot adr ns su software-update list` | CLI-source |
| Device asks for an update | MQTT to DPS, topic `iotdps-get-deviceupdate` | `Invoke-DeviceUpdateCheck` → `su-agent.cs` | — | WPC-observed |
| Device reports status | MQTT to DPS, topic `iotdps-report-deviceupdatestatus` | `su-agent.cs` | — | WPC-observed |

`su-agent.cs` is already C# with no packages (MQTT 3.1.1 on `SslStream`, RS256 manifest signature chain): direct input for `AzureIoT.Device`.

### 3.7 DPS

| Op | REST | WPC | az | Shipyard / Forge | Label |
|---|---|---|---|---|---|
| Ensure DPS | `PUT Microsoft.Devices/provisioningServices/{dps}` (LRO) | 01 §2 | `az iot dps create/show` | `azure-iot-hub` dps | Standard |
| Link Hub to DPS (classic mode) | in `PUT provisioningServices/{dps}` (`iotHubs[]`) | — | `az iot dps linked-hub create` | `azure-iot-hub` dps | Standard |
| Upload CA certificate | `PUT …/provisioningServices/{dps}/certificates/{name}` | `Register-DemoDpsCa`, 02a §3 | `az iot dps certificate create` | `azure-certificates` (parked), `azure-iot-hub` | Standard |
| Proof of possession | `POST …/certificates/{name}/generateVerificationCode`, `POST …/certificates/{name}/verify` | `Register-DemoDpsCa`, `New-DemoVerificationCert` | `az iot dps certificate generate-verification-code/verify` | `azure-certificates` verify | Standard |
| Certificate state | `GET …/certificates/{name}` (`properties.isVerified`) | `Register-DemoDpsCa` | `az iot dps certificate show/list` | — | Standard |
| Ensure enrollment group (X.509 CA) | `PUT https://{dps}.azure-devices-provisioning.net/enrollmentGroups/{id}` | 02b §4 | `az iot dps enrollment-group create/list` | `azure-iot-hub` (Nov 2026: X.509 attestation, rerunnable) | CLI-source |
| Registration state | `GET …/registrations/{id}` | — | — | Forge provisioning | CLI-source |
| **Device** registers with ADR CSR (gets operational certificate) | `PUT https://global.azure-devices-provisioning.net/{idScope}/registrations/{regId}/register` with `csr`, poll `…/operations/{opId}`; or MQTT `$dps/registrations/PUT/iotdps-register/` | `Register-DemoDevice`, `Invoke-DeviceRegistration`, `Export-IssuedChain` (all via `az iot device registration create --csr`) | `az iot device registration create` | Forge agent `dps.py` (MQTT), PyGate | Forge-live (MQTT) / CLI-source (HTTPS) |

### 3.8 IoT Hub

| Op | REST | WPC | az | Shipyard / Forge | Label |
|---|---|---|---|---|---|
| Ensure IoT Hub | `PUT Microsoft.Devices/IotHubs/{hub}` (LRO) | 01 §3 | `az iot hub create/show` | `azure-iot-hub` (three modes) | Standard |
| Event Hub-compatible custom endpoint to Fabric Eventstream | `PUT IotHubs/{hub}` (`routing.endpoints.eventStreams[]`) | 17b | `az iot hub message-endpoint create/update fabric-eventstream` | — | Standard, **Gap**: exact body to confirm |
| Ensure route | `PUT IotHubs/{hub}` (`routing.routes[]`) | 17b, 19 | `az iot hub message-route create/list` | — | Standard |
| Hub CA certificate (direct mode, no DPS) | `PUT IotHubs/{hub}/certificates/{name}`, `generateVerificationCode`, `verify` | — | `az iot hub certificate …` | `azure-iot-hub` direct | Standard (Shipyard only) |
| Device identity: list / create / show / delete | `GET/PUT/DELETE https://{hub}.azure-devices.net/devices/{id}` | 02c §7, 05 §6 (SAS, thumbprint, CA), `Grant-HubDataAccess` | `az iot hub device-identity …` | `azure-iot-hub-device`, Forge census | CLI-source |
| Certificate acceptance check (device telemetry over HTTPS with mTLS) | `POST https://{hub}/devices/{id}/messages/events?api-version=2021-04-12` → 204 accepted / 401 refused | `Test-HubAcceptsCertificate`, `Show-HubAcceptance`, 04, 08, 10, 11, 13 | — | — | WPC-observed |
| Device telemetry | same endpoint | `Send-DeviceTelemetry`, 18 | — | PyGate (MQTT) | WPC-observed |
| Message counts | `GET {hubId}/providers/Microsoft.Insights/metrics?metricnames=d2c.telemetry.ingress.success,…&aggregation=Total` | `Get-HubMessageCounts`, 19 | `az monitor metrics list` | — | Standard (metrics arrive minutes late, WPC-observed) |

### 3.9 Event Grid namespace (MQTT broker)

| Op | REST (`Microsoft.EventGrid/…`) | WPC | az | Label |
|---|---|---|---|---|
| Ensure namespace with MQTT | `PUT namespaces/{ns}` (LRO) | 20 §1 | `az eventgrid namespace create/show` | Standard |
| Upload CA certificate (ADR CA) | `PUT namespaces/{ns}/caCertificates/{name}` | 20 §2 | `az eventgrid namespace ca-certificate create` | Standard |
| Ensure client (by CA chain / by thumbprint) | `PUT namespaces/{ns}/clients/{name}` | 20 §3–4 | `az eventgrid namespace client create/list` | Standard |
| MQTT acceptance check | MQTT 3.1.1 CONNECT over TLS 8883 with client certificate | `Test-MqttBrokerAcceptsCertificate`, `New-MqttConnectPacket`, 21 | — | WPC-observed |

WPC-observed (notebooks 20–21, 2026-11-22, details in WPC `OPENPOINTS.md`):

- client registered **by thumbprint**: ADR certificate **accepted** (CONNACK 0, MQTT 3.1.1 and 5);
- client registered **by CA** (ADR Issuing CA uploaded): **refused** (CONNACK 5). A control chain with the same properties is accepted, and refused once the critical extension `1.3.6.1.4.1.311.133.1.1.1` is added: likely cause, not confirmed by Microsoft;
- Event Grid answers CONNACK 5 for every refusal reason and does not refuse at the TLS handshake;
- a new client or CA becomes active after seconds to minutes.

### 3.10 Fabric Real-Time Intelligence → **FabricShipyard**

| Op | REST | WPC | Label |
|---|---|---|---|
| Ensure Eventhouse | `GET/POST /v1/workspaces/{ws}/eventhouses` | 17a §1 | WPC-observed |
| Find KQL database, query URI | `GET /v1/workspaces/{ws}/kqlDatabases[/{id}]` (`properties.queryServiceUri`) | 17a §1, 19 | WPC-observed |
| Ensure table | `POST {queryUri}/v1/rest/mgmt` `.create-merge table …` | 17a §2 | WPC-observed |
| Table schema, list tables | `.show table T cslschema`, `.show tables` | 17a §2, 19 | WPC-observed |
| Query | `POST {queryUri}/v1/rest/query` (`T \| count`, `T \| take 5`) | 19 | WPC-observed |
| Ensure Eventstream with definition (Custom endpoint source → Eventhouse destination) | `POST /v1/workspaces/{ws}/eventstreams` with `definition.parts[]`; poll list until present | 17a §3 | WPC-observed |
| Topology | `GET /v1/workspaces/{ws}/eventstreams/{id}/topology` | 17a §4, 19 | WPC-observed |
| Source connection (Event Hub-compatible namespace + entity) | `GET …/eventstreams/{id}/sources/{srcId}/connection` | 17a §5 | WPC-observed, **Gap**: notebook keeps a manual fallback when it does not answer |
| Hub identities allowed in Fabric | — | 17b "Un passo a mano" | **Gap**: manual in the Fabric portal |
| IoT Hub endpoint + route to the Eventstream | see §3.8 | 17b | — |
| End-to-end verification | Hub metrics + routes + topology + row count + fields | 19 | WPC-observed |

Additional input for FabricShipyard: OntlyIndustrial `fabric/*.kql`, `*.sql`, `08-graph.gql`, `09-eventstream-contract.json` (Eventhouse, functions, Lakehouse, Graph, event contract).

### 3.11 Local only (no Azure call) → `AzureIoT.Pki` / `AzureIoT.Device`

| Area | WPC functions |
|---|---|
| PKI | `New-LocalCa`, `New-DpsBootstrapCa`, `New-DemoCsr`, `New-DemoLeaf`, `New-DemoVerificationCert`, `Export-IssuedChain` (chain part), `Export-AdrCaCertificates`, `Get-CertSummary`, `Write-Pem` |
| Signed payload | `Publish-Payload`, `Install-Payload`, `Test-PayloadSignature`, `Get-DevicePayloadTelemetry` (notebook 16) |
| Device simulation | `Initialize-Sim`, `New-SimDevice`, `New-SimBootstrap`, `Get-SimNow`, `Invoke-DeviceTick`, `Add-DeviceEvent`, `Get-DeviceCertStatus`, `Get-FleetCertTable`, `New-DeviceTelemetry`, `New-DeviceClientCertificate` |
| Certificate-authenticated API | `Start-DemoCertApi` + `api/cert-api.cs` (notebook 22, localhost:8443) |
| Scenario plumbing | `Get-DemoConfig`, `Get-ScenarioDir`, `Open-ScenarioDevice`, `Format-Arg`, `Start-DemoDevice`, `Assert-Az` |

---

## 4. Coverage by project

| Area | WPC2026 | Shipyard today | Forge today |
|---|---|---|---|
| RG, providers, RBAC | yes (CLI) | yes (PowerShell) | — |
| ADR namespace, links, PKI | yes | yes (older) | read-only census |
| ADR devices, auth profiles, revoke | yes | AIO namespace devices only | read-only census |
| ADR groups, jobs | yes | — | — |
| Update Service | yes | — | — |
| DPS ARM, CA verification | yes | yes | — |
| DPS enrollment groups | yes | yes (Nov 2026) | yes (SDK) |
| DPS device registration with ADR CSR | yes (CLI) | — | yes (Python agent, MQTT, live) |
| IoT Hub ARM, routes | yes | yes (no Fabric route) | — |
| IoT Hub direct-mode CA | — | yes | — |
| IoT Hub identities | yes | yes | yes (SDK) |
| Event Grid MQTT | yes | — | — |
| Fabric RTI | yes | — | — |
| Network, VM, AKS, AIO, Arc | — | yes | — |

## 5. Open items found while building the inventory

1. **Pin api-versions** for every "Standard" row (Phase 1). Decide ADR `2026-11-01` (GA, used live) vs `2026-11-02-preview` (CLI default): proposal `2026-11-01` unless a needed field is preview-only.
2. **Update instance link handshake** (`linkPreflight/Initiate/Notify/Update`): read the order from the CLI `adr/providers/link_*.py` before implementing.
3. **IoT Hub → Eventstream endpoint body** (`routing.endpoints.eventStreams[]`): confirm fields; WPC used the CLI.
4. **Fabric manual step** (Hub identities) and the source-connection fallback: check whether the Fabric REST API now covers both.
5. **`devices` vs `registryDevices`** in ADR: write the concept page.
6. **DPS device registration over HTTPS** has not been exercised by WPC or Forge (both used the CLI or MQTT): to verify live in Phase 4.
7. **Secrets and ids in recorded examples**: redaction is mandatory (WPC2026 subscription id incident, 2026-12-11).
