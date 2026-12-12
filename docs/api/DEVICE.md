# AzureIoT.Device

Phase 4 of the [plan](../PLAN.md), first part: the device side over HTTPS with X.509. No SDK, no MQTT library.

- Project: `src/AzureIoT/AzureIoT.Device` · tests: `src/AzureIoT/AzureIoT.Device.Tests`
- Uses `AzureIoT.RestCore` (HTTP pipeline) and `AzureIoT.Pki` (keys, CSR, certificates).

```csharp
using var boot = fleetCa.IssueBootstrapCredential("robot-01");    // done by the factory
using var csr  = SigningRequest.Create("robot-01");              // the operational key stays on the device

using var bootCert = boot.WithPrivateKey();
using var bootHttp = DeviceHttp.Create(bootCert);
using var bootRest = new RestClient(bootHttp);
var reg = await new ProvisioningClient(bootRest, idScope).RegisterAsync("robot-01", csr.Base64Der);

using var operational = csr.Bind(reg.IssuedChain[0]);             // issued by ADR
using var http = DeviceHttp.Create(operational);
using var rest = new RestClient(http);
bool accepted = await new HubTelemetry(rest, reg.AssignedHub, reg.DeviceId).SendAsync(new JsonObject { ["t"] = 21.5 });
```

| Class | What it does | Endpoint | api-version |
|---|---|---|---|
| `DeviceHttp` | `HttpClient` with the client certificate (mutual TLS) | — | — |
| `ProvisioningClient` | Register with a CSR, poll the operation, read the issued chain | `https://global.azure-devices-provisioning.net/{idScope}/registrations/{id}` | `2026-11-01` |
| `HubTelemetry` | Send a message; `false` when the hub refuses the credential | `https://{hub}/devices/{id}/messages/events` | `2021-04-12` |

## What the group needs

The enrollment group must name the ADR issuer, or no certificate comes back:

```csharp
await enrollments.EnsureX509CaGroupAsync("eg-robots", "ca-robots",
    new AdrIssuer("adrns-demo", "ica-demo", "cp-demo"), ["hub-demo.azure-devices.net"]);
```

## Observed live (2026-12-12)

- Registration over HTTPS with the bootstrap certificate alone (no chain) is accepted: DPS knows the CA.
- ADR returns 3 certificates (device, Issuing CA, Root CA). The device certificate expires 30 days later.
- The hub accepts the **leaf alone** over HTTPS.
- ADR creates the registry device as `{registrationId}-{suffix}`; the registration id is in `properties.externalDeviceId`. Use `Adr.FindByExternalIdAsync`.
- Deleting what one registration leaves behind takes: hub identity, ADR registry device, DPS registration record (`DELETE https://{dps}/registrations/{id}`), and, for a test, the enrollment group and the CA.

## Windows note

TLS cannot use a key that exists only in memory: `DeviceHttp` reloads certificate and key through PKCS#12. Passing intermediate certificates to it may copy them into the current user's intermediate store.

## Verification

5 offline tests; live: registration with CSR, operational certificate and accepted telemetry (2026-12-12). **Not done:** renewal, revocation, disable, symmetric key, MQTT, Update Service, and the check against Forge's `DEVICE-CONTRACT.md`.
