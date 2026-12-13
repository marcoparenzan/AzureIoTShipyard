# Azure IoT Shipyard

A Windows application to build, run and teach Azure IoT scenarios: IoT Hub, Device Provisioning Service, Azure Device
Registry certificates, devices, and Azure IoT Operations on k3s. It is written in C# and calls Azure through its REST
APIs, without PowerShell. It is built on [DotNetAzureHarness](https://github.com/marcoparenzan/DotNetAzureHarness),
which gives the window, the sign-in, the network module and the Azure base libraries.

## Start

Requirements: Windows with the WebView2 runtime and the .NET 11 SDK.

```powershell
dotnet run --project src/AzureIoT/Shipyard.App
```

Installation and use: [USAGE.md](USAGE.md).

## What it does

| Group | Content |
|---|---|
| IoT project | the Azure names a set of scenarios works on, with proposed names |
| Scenarios S0-S100 | infrastructure, X.509 provisioning, renewal and revocation, devices, MQTT, telemetry into Microsoft Fabric, teardown |
| IoT Hub devices | list, create, show, enable, disable, delete |
| DPS without ADR | the path of a migration from IoT Central |
| Edge | k3s on WSL, Azure Arc, IoT Operations and its devices |
| Network | virtual networks, VPN, Bastion and virtual machines (from DotNetAzureHarness) |

Operations that cost money or delete something ask first. Each operation has a **Guidance** box: what to expect and what
is worth knowing.

## Documentation

- [USAGE.md](USAGE.md): installation, the application, notebooks, tests.
- [ARCHITECTURE.md](ARCHITECTURE.md): the projects and how they depend on each other; [design notes](docs/ARCHITECTURE.md).
- [Scenarios](docs/SCENARIOS.md) and their [notebooks](samples/README.md).
- [Guidance of the operations](docs/GUIDE.md).
- [Certificates, provisioning and roles](docs/CERTIFICATE-FLOW.md).
- [Resource names](docs/NAMING.md).
- [Troubleshooting](docs/TROUBLESHOOTING.md).
- [Teaching and demos](docs/TEACHING-GUIDE.md).
- Libraries: [AzureIoT.Pki](docs/api/PKI.md), [AzureIoT.Rest](docs/api/REST.md), [AzureIoT.Device](docs/api/DEVICE.md).
- [REST library plan](docs/PLAN.md) and [inventory of the REST calls](docs/api/INVENTORY.md).
- [ROADMAP.md](ROADMAP.md), [OPENPOINTS.md](OPENPOINTS.md).

The `DotNetAzureHarness` and `Fabric` packages come from the public feed `https://nuget.marcoparenzan.com/v3/index.json`,
set in `nuget.config`.

## The old applications

The first desktop application, the console and the PowerShell procedures (`src/AzureIoTShipyard.*`, `procedures/`,
`scripts/`, `packaging/`, `tools/`) are still in the repository and are going to be removed: see
[docs/REMOVAL.md](docs/REMOVAL.md). The documents describe the new application only; the earlier text, which covers the
old ones, is in the history of the repository (up to commit `1de999a`).

## Security

- The configuration root holds private keys: keep it out of repositories, slides and handouts.
- Passwords and keys are not saved in the settings and are not written to the log.
- Repositories carry no tenant, subscription or object ids.

## Licence

MIT, Copyright (c) 2026 Marco Parenzan.
