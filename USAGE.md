# Using Azure IoT Shipyard

## Installation

Requirements:

- Windows with the WebView2 runtime;
- .NET 11 SDK;
- an Azure subscription where you can create resources and role assignments (Owner, or Contributor plus User Access Administrator);
- Azure CLI: optional for sign-in, required by the edge steps 4 and 8-11.

```powershell
git clone https://github.com/marcoparenzan/AzureIoTShipyard
cd AzureIoTShipyard
dotnet run --project src/AzureIoT/Shipyard.App
```

The `DotNetAzureHarness` and `Fabric` packages come from the public feed `https://nuget.marcoparenzan.com/v3/index.json`,
already set in `nuget.config`: there is nothing else to build or install. For a sign-in that needs MFA with the Azure
CLI, you can point `AZURE_CONFIG_DIR` to a separate profile before starting.

## The application (`src/AzureIoT/Shipyard.App`)

1. Sign in (device code or Azure CLI session) and choose the subscription. When Azure refuses an operation because it wants MFA, use *Sign in with MFA*
   (device code with the challenge, or `az login --claims-challenge` in the browser) and run the operation again.
2. **IoT project**: a folder under `{configuration root}/scenarios`, with the Azure names in `settings.json`.
   *Save project settings* creates it or changes the fields you fill in; *Show project settings* lists them.
3. Run the scenarios `S0`-`S100` ([docs/SCENARIOS.md](docs/SCENARIOS.md)). Those that cost money or delete something ask first.
   A project of another subscription than the chosen one is refused. `S0` registers the resource providers it needs.
4. **IoT Hub devices**: the identities of the project's hub. *Give myself access to the devices* assigns IoT Hub Data Contributor (once);
   then list, show, enable, disable, delete, and create with a self-signed certificate or through DPS with an ADR certificate (after `S2` and `S3`).
   Keys and certificates stay in the project folder. Classic DPS without ADR has its own group, below.
5. **DPS without ADR** (the path of a migration from IoT Central), on a project of its own (default `shy-classic`, with resource group, hub and DPS names):
   create hub and DPS linked, CA and enrollment group, register a device (it also sends one message), optionally register the CA on the hub,
   check, delete. Hub and DPS are billed until deleted.
6. **Resource names**: a form with names of resources shows **Names from** (project and environment), and offers **Use {name}** under each
   empty name field (IoT project, edge and network). **Suggest resource names** fills all the empty names of an IoT project at once.
   To change the patterns, write `naming.json` in the configuration root, for example `{ "hubName": "iot-{project}-{env}-{region}" }`;
   tokens `{project}`, `{env}`, `{region}`. Kinds: `resourceGroup`, `hubName`, `dpsName`, `adrNamespace`, `issuingCa`,
   `certificatePolicy`; edge `edgeResourceGroup`, `arcCluster`, `iotOperationsInstance`, `customLocation`, `keyVault`, `secretsIdentity`,
   `instanceIdentity`, `storageAccount`, `schemaRegistry`, `edgeNamespace`; network `virtualNetwork`, `subnet`, `networkInterface`,
   `publicIp`, `virtualMachine`, `bastion`, `vpnGateway`, `localNetworkGateway`, `vpnConnection`. Another convention in code implements
   `INamingConvention` (DotNetAzureHarness).

**Guidance**, under the description of an operation, says what to expect and what is worth knowing; its text is [docs/GUIDE.md](docs/GUIDE.md).

### Edge: k3s, Azure Arc, IoT Operations

The **Edge** module goes from a Windows machine to Azure IoT Operations. Run the numbered operations in order:

| Step | Does | Needs |
|---|---|---|
| 1. Distribution and Linux user | `wsl --install` when missing, a default user with sudo | administrator only when WSL itself is missing |
| 2. Install k3s | k3s, the Linux limits IoT Operations asks for, a kubeconfig in `~/.kube/k3s-{distro}.yaml`, a scheduled task that keeps WSL on, without a window | |
| 3. Providers and resource group | REST | |
| 4. Connect the cluster | `az connectedk8s connect` from Windows, agents upgraded by hand; k3s restarted with the Arc OIDC issuer; `cluster-connect` and `custom-locations` enabled | Azure CLI, `az login` |
| 5-6. Key Vault, managed identities | REST | |
| 7. Schema registry and namespace | REST: storage account (hierarchical namespace), container, schema registry and its role on the container, Device Registry namespace | |
| 8-11. Prepare, create, secret sync, identity | `az iot ops ...` | Azure CLI |

Devices of the instance (list, create, endpoint, enable, disable, delete) are REST calls. **Edge removal** deletes the
instance, disconnects Arc, and uninstalls k3s with its scheduled task. Your `~/.kube/config` is never touched.
The Key Vault, identities, storage account, schema registry and namespace stay: delete the edge resource group to remove them.

The Azure CLI is the one of Windows: nothing is installed or signed in inside WSL.

The configuration root is `AZURE_IOT_SHIPYARD_CONFIG_PATH`, else `S:\`, else `%LOCALAPPDATA%\AzureIoTShipyard`. The typed values
are in `app-settings.json` there; passwords are never saved.

## Notebooks

The scenarios also run as JupyterSharp notebooks, on the same project folders as the application: [samples/](samples/README.md).

## Libraries and tests

```powershell
dotnet build src/AzureIoTShipyard.slnx
dotnet test  src/AzureIoT/AzureIoT.Pki.Tests
dotnet test  src/AzureIoT/AzureIoT.Rest.Tests
dotnet test  src/AzureIoT/AzureIoT.Device.Tests
dotnet test  src/AzureIoT/Shipyard.Scenarios.Tests
dotnet test  src/AzureIoT/Shipyard.Module.Tests
dotnet test  src/AzureIoT/Shipyard.Edge.Tests
```

The tests do not call Azure. The solution still contains the old projects, until they are removed. Build output of the
new projects goes to `D:\Dev\BuildArtifacts\AzureIoTShipyard` (`src/AzureIoT/Directory.Build.props`).

To try a change of [DotNetAzureHarness](https://github.com/marcoparenzan/DotNetAzureHarness) or
[FabricShipyard](https://github.com/marcoparenzan/FabricShipyard), `dotnet pack` it with a new version into a local feed.
Library reference: [PKI](docs/api/PKI.md), [REST](docs/api/REST.md), [device](docs/api/DEVICE.md).

## More

[Scenarios](docs/SCENARIOS.md), [certificates and roles](docs/CERTIFICATE-FLOW.md), [resource names](docs/NAMING.md),
[troubleshooting](docs/TROUBLESHOOTING.md). The old desktop application and console are being removed
([docs/REMOVAL.md](docs/REMOVAL.md)).
