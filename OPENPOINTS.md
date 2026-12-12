# Open points

Items that are not finished, not verified, or waiting for a decision. Plan decisions D1–D10 are tracked in [docs/PLAN.md](docs/PLAN.md).

## REST library — phase 3, first part (`AzureIoT.Rest`, 2026-12-12)

- **Not run against Azure**: the Azure CLI (2.93.0, `auto-upgrade.enable = yes`) stops on its own upgrade prompt and prints it on stdout, so `AzureCliTokenProvider` got no token. `AzureCliTokenProvider` now skips notices before the JSON and explains the problem. To unblock live runs: `az upgrade`, or `az config set auto-upgrade.enable=no`, or a device code sign-in (`DeviceCodeTokenProvider`).
- **Test environment (D9)**: resource group `rg-iot26-dev-uks-001` (uksouth). It is **not empty**: it holds the WPC demo resources. The user allowed destroying everything in it (2026-12-12). Even so, live tests use their own name prefix and delete only what they created, unless a full cleanup is asked for. Ids are kept in `D:\Configurations\AzureIoTShipyard\live.json`, outside the repos.
- **ADR namespace body** in `Adr.EnsureNamespaceAsync` (SystemAssigned identity, empty properties) is a guess from the CLI source: verify before relying on it.
- **`revokeCertificates` body and result** not verified (preview api-version).
- **api-versions to pin live**: DPS `2025-02-01-preview` and hub `2023-06-30` are from knowledge, not yet read from the live service.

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
