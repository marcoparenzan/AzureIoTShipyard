# AzureIoT.Device

Phase 4 of the [plan](../PLAN.md), first part: the device side over HTTPS with X.509. No SDK, no MQTT library.

- Project: `src/AzureIoT/AzureIoT.Device` · tests: `src/AzureIoT/AzureIoT.Device.Tests`
- Uses `DotNetAzureHarness.RestCore` (HTTP pipeline) and `AzureIoT.Pki` (keys, CSR, certificates).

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

## Lifecycle: renewal, revocation, disable (observed live 2026-12-12, one run)

| Step | How | Observed on the hub (HTTPS telemetry) |
|---|---|---|
| Renewal | the device registers again with a new key and CSR | new certificate accepted; **the old one is still accepted** |
| Revocation | `Adr.RevokeCertificatesAsync(device, profile)` (`POST …/authenticationProfiles/{p}/revokeCertificates`, no body; 32 s) | all earlier certificates refused at once |
| Registration after revocation | same bootstrap credential | new certificate accepted; revoked ones stay refused |
| Disable | `Adr.SetEnabledAsync(device, false)` | a valid certificate is refused at once |
| Registration while disabled | — | fails: `RegistrationFailedException`, code `409000` (the message only says ADR communication error) |
| Re-enable | `Adr.SetEnabledAsync(device, true)` | the previous certificate was **still refused after 95 s**; no fixed time (WPC saw 90 s to more than 18 min) |
| Re-register after re-enable | same as renewal | accepted at once; revoked certificates stay refused |

So, for a compromised device: disable first (stops it at once and blocks new certificates), then revoke (renewal does not invalidate old certificates, only revocation does). To bring a device back, register it again rather than waiting.

The device name in ADR is found with `Adr.FindByExternalIdAsync`, the profile with `ListAuthenticationProfilesAsync`.

## Windows note

TLS cannot use a key that exists only in memory: `DeviceHttp` reloads certificate and key through PKCS#12. Passing intermediate certificates to it may copy them into the current user's intermediate store.

## Verification

5 offline tests; live (2026-12-12): registration with CSR, operational certificate, telemetry, renewal, revocation, disable and re-enable (scenarios S4 and S6–S9). **Not done:** symmetric key, MQTT, Update Service, and the check against Forge's `DEVICE-CONTRACT.md`.

## MqttProbe

`MqttProbe.ConnectAsync(host, clientId, username, certificate)` sends one MQTT 3.1.1 CONNECT over TLS and returns the CONNACK code (0 accepted, 5 not authorized). It is a check, not an MQTT client. Used live against the Event Grid broker (scenario S11).
