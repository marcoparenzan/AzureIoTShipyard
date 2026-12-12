# AzureIoT.Rest

Phase 3 of the [plan](../PLAN.md), first part. Typed IoT operations over `DotNetAzureHarness.RestCore`: no SDK, no CLI. Resource groups and role assignments are general ARM and live in
[DotNetAzureHarness.Rest](https://github.com/marcoparenzan/DotNetAzureHarness/blob/master/docs/REST.md) (moved on 2026-12-12).

- Project: `src/AzureIoT/AzureIoT.Rest` · tests: `src/AzureIoT/AzureIoT.Rest.Tests`
- Every class takes an `ArmClient` and the scope ids. Bodies and results are `JsonNode`, so nothing hides the REST shape.
- `Ensure*` reads first and creates only when missing; an existing resource is returned unchanged, never overwritten.
- Long-running operations are awaited by `ArmClient` (`Azure-AsyncOperation`, `Location`, `provisioningState`).

```csharp
var tokens = new AzureCliTokenProvider().WithCache();   // or DeviceCodeTokenProvider
using var rest = new RestClient();
var arm = new ArmClient(rest, tokens);

var hubs = new IotHubs(arm, subscriptionId, "rg-iot");
var hub = await hubs.EnsureAsync("hub-demo-001", "uksouth");
var adr = new Adr(arm, subscriptionId, "rg-iot", "adrns-demo");
await adr.CreateDeviceAsync("robot-01", "uksouth");
```

## Classes

| Class | Operations | REST (after `https://management.azure.com`) | api-version |
|---|---|---|---|
| `IotHubs` | Get, List, Ensure (sku, capacity, tags, system identity), Delete, `HostName`, SetEventHubRoute, RemoveEventHubRoute | `…/providers/Microsoft.Devices/IotHubs/{name}` | `2023-06-30` |
| `ProvisioningServices` | Get, Ensure (with or without linked hubs), Delete, `IdScope` | `…/providers/Microsoft.Devices/provisioningServices/{name}` | `2025-02-01-preview` |
| `ProvisioningServices` certificates | Get, Upload, GenerateVerificationCode, Verify, Delete, `EnsureVerifiedCaAsync` (all changes with `If-Match`) | `…/provisioningServices/{dps}/certificates/{name}[/generateVerificationCode\|/verify]` | `2022-12-12` |
| `DpsEnrollments` (data plane) | GetGroup, EnsureX509CaGroup (optional ADR issuer and static hubs), DeleteGroup | `https://{serviceOperationsHostName}/enrollmentGroups/{id}` | `2026-11-02-preview` |
| `HubDevices` (data plane) | Get, GetTwin, Create (SAS), Delete | `https://{hub}.azure-devices.net/devices/{id}`, `/twins/{id}` | `2021-04-12` |
| `Adr` namespace | Get, Ensure, Delete | `…/providers/Microsoft.DeviceRegistry/namespaces/{ns}` | `2026-11-01` |
| `Adr` devices | List, Get, FindByExternalId, Create, SetEnabled, Update, Delete | `…/namespaces/{ns}/registryDevices/{d}` | `2026-11-01` |
| `Adr` profiles | ListAuthenticationProfiles, RevokeCertificates | `…/registryDevices/{d}/authenticationProfiles[/{p}/revokeCertificates]` | `2026-11-02-preview` |
| `Adr` links | LinkDps, LinkHub (waits for `linkingState` Succeeded) | PATCH `…/namespaces/{ns}` | `2026-11-02-preview` |
| `Adr` certificates | EnsureRootCa, EnsureIssuingCa, EnsureCertificatePolicy, Delete policy and CA | `…/namespaces/{ns}/certificateAuthorities/{ca}[/certificatePolicies/{p}]` | `2026-11-02-preview` |
| `Adr` groups | EnsureGroup, ListGroupMembers, DeleteGroup | `…/namespaces/{ns}/groups/{g}` | `2026-11-02-preview` |
| `EventGrid` | Get, EnsureMqttNamespace, SetThumbprintClient, Delete, `MqttHostName` | `…/providers/Microsoft.EventGrid/namespaces/{n}[/clients/{c}]` | `2025-02-15` |
| `IotRoles` | role definition ids: IoT Hub Data Contributor, DPS Data Contributor, Azure Device Registry Administrator | | |

All api-versions are in [`ApiVersions`](../../src/AzureIoT/AzureIoT.Rest/ApiVersions.cs).

## Data plane roles

`DpsEnrollments` needs a DPS data role and `HubDevices` a hub data role: Owner on the subscription is not enough. Token resources: `https://azure-devices-provisioning.net` and `https://iothubs.azure.net`.

## Refused writes (MFA)

When the tenant wants MFA, ARM answers 401 with `WWW-Authenticate: … claims="…"`. `AzureRestException.Claims` holds that value; sign in again with it (`az login --claims-challenge …`). Exception messages never contain subscription ids.

## Observed live (2026-12-12)

- ADR **authentication profiles** (and groups) are not served at `2026-11-01`: ARM answers `NoRegisteredProviderFound` / `InvalidResourceType` with *"supported api-versions are '2026-11-02-preview'"*. `registryDevices` and `namespaces` are served at `2026-11-01`. This is why `ApiVersions.Adr` and `ApiVersions.AdrPreview` are two constants.

## What is verified

| What | Result |
|---|---|
| Paths, api-versions, bodies, LRO wait, paging, Ensure-without-overwrite, `If-Match`, claims challenge | offline tests, passed |
| Infrastructure from nothing: ADR namespace, DPS, hub, roles, links, CAs, policy, group, route, Event Grid (scenarios S0 to S15) | passed (2026-12-12) |
| Against Azure, read-only (2026-12-12) | resource group, provider, resources, hubs, DPS, ADR namespace, devices, authentication profile: passed |
| Against Azure, writes (2026-12-12) | ADR registry device create, disable, get, delete: passed (needs a token with MFA, see OPENPOINTS). Hub, DPS and namespace writes: passed with scenario S0 |
| DPS CA upload, proof of possession with `AzureIoT.Pki`, second run unchanged, X.509 enrollment group, delete of both (`shy-ca-test`, `shy-group-test`) | passed (2026-12-12) |
| IoT Hub device identity create (SAS), get, twin, delete (`shy-test-01`) | passed (2026-12-12) |

Not yet implemented: hub certificates and device acceptance check, ADR jobs. The device side (registration, telemetry) is in [AzureIoT.Device](DEVICE.md).
