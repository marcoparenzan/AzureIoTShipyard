# Open points

Items that are not finished, not verified, or waiting for a decision. Plan decisions D1–D10 are tracked in [docs/PLAN.md](docs/PLAN.md).

## REST library — phase 2 (`AzureIoT.Pki`, 2026-12-11)

- **Not verified with Azure**: whether DPS / IoT Hub accept the CAs, verification certificates and bootstrap credentials of this library. The extensions are identical to WPC's, which were accepted; the live proof comes with phase 3.
- **PEM wrapping** is 64 columns (RFC 7468) instead of WPC's 76: read correctly by .NET; not yet sent to DPS/Event Grid.
- **ADR critical extension** `1.3.6.1.4.1.311.133.1.1.1`: tolerated by name on the leaf with `ChainValidationOptions.AdrDevice`. Its meaning is not documented by Microsoft (as far as checked); it should be revisited if Microsoft documents it or drops the critical flag.
- **CA keys on disk** (`ca-key.pem`) as in WPC: lab only. Key Vault / HSM custody is "Practice" in WPC `CONCEPTS.md` and is not implemented.

## REST library — phase 1 (`AzureIoT.RestCore`, 2026-12-11)

- **Not verified live**: `DeviceCodeTokenProvider` (needs an interactive sign-in), `ClientSecretTokenProvider` and `ClientCertificateTokenProvider` (need an app registration; the PS256 + `x5t#S256` client assertion has not yet been accepted by a real tenant here), `ManagedIdentityTokenProvider` (needs code running in Azure).
- **Not verified live**: PUT/PATCH/DELETE and the three long-running-operation paths. They need a test resource group or subscription, with ids kept outside the repositories (plan decision **D9**, open).
- **Verified live, read-only**: Azure CLI token, ARM list of subscriptions and resource groups with paging, GET of a missing resource group returning null.
- **Refresh token in memory only**: a device code sign-in lasts as long as the process. A persisted, protected token cache (DPAPI on Windows) is to be decided.
- **Not packed yet**: `AzureIoT.RestCore` will be packed to `D:\Dev\NuGetLocalFeed` when FabricShipyard starts using it.
- **Build output**: the new `src/AzureIoT/*` projects build into `D:\Dev\BuildArtifacts\AzureIoTShipyard\`. The older projects (Console, Desktop, Desktop.Core, tests) still build into `bin/obj` inside the repository; moving them is a separate change, because Desktop copies `procedures/` next to its executable.
- **Tooling**: `dotnet sln add` fails with `.slnx` for these projects ("Solution folder 'AzureIoT' already contains a project…") and does not save; `src/AzureIoTShipyard.slnx` was edited by hand.
- **Restore warnings `NU1900`** on the Desktop projects on 2026-12-11: `api.nuget.org` was not resolvable at that moment (vulnerability check only, the build succeeded).
