# JupyterSharp samples

The scenarios as notebooks, run with [JupyterSharp](https://github.com/marcoparenzan) (`jupytersharp`), C# cells.

| Notebook | Scenarios |
|---|---|
| `01-infrastructure.ipynb` | S0, S1 |
| `02-provisioning.ipynb` | S2, S3, S4, S5 |
| `03-lifecycle.ipynb` | S6, S7, S8, S9 |
| `04-devices-mqtt-files.ipynb` | S10, S11, S14 |
| `05-fabric.ipynb` | S15, S98 |
| `99-teardown.ipynb` | S99, S100 (deletes resources) |

## Installation

1. .NET 11 SDK, Azure CLI signed in, `jupytersharp` installed.
2. Pack the libraries into the local feed: `dotnet pack` in DotNetAzureHarness, in FabricShipyard, and here for `src/AzureIoT/AzureIoT.Pki`, `AzureIoT.Rest`, `AzureIoT.Device`, `Shipyard.Scenarios`.
3. Create a project (names of the Azure resources), outside the repository:

```powershell
$env:AZURE_IOT_SHIPYARD_CONFIG_PATH = '<a folder outside the repositories>'
dotnet run --project src/AzureIoTShipyard.Console -- scenario init --project demo `
  --set subscriptionId=<id> --set resourceGroup=<rg> --set location=uksouth `
  --set hubName=<unique> --set dpsName=<unique> --set adrNamespace=<ns> `
  --set issuingCa=shy-issuing-ca --set certificatePolicy=shy-policy --set fabricWorkspace=<workspace>
```

## Run

Another project name than `demo` goes in `SHIPYARD_PROJECT`.

```powershell
jupytersharp run samples/01-infrastructure.ipynb --fail-fast --output <file outside the repository>
```

A failed verification raises an error, so the exit code is 1. Keep executed notebooks outside the repository: outputs contain resource names.

The packages have the version written in each notebook. After a change in a library, pack with a new version and update the `#r` lines: NuGet keeps the first copy of a version.
