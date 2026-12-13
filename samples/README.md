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
2. Give NuGet the public feed. JupyterSharp restores each `#r "nuget: ..."` in a temporary folder, so it uses the sources
   of your user `NuGet.Config`, not the `nuget.config` of this repository:

   ```powershell
   dotnet nuget add source https://nuget.marcoparenzan.com/v3/index.json --name marcoparenzan
   ```

   Skip this if you already have a source with the packages (for example a local feed where you packed them).
3. Create a project, which holds the names of the Azure resources, outside the repository: start the application
   (`dotnet run --project src/AzureIoT/Shipyard.App`), sign in, choose the subscription and run **Save project settings**
   with project `demo`, filling in resource group, region, IoT Hub, DPS, ADR namespace, issuing CA, certificate policy
   and, for `05-fabric`, the Fabric workspace. **Suggest resource names** fills the empty names.
4. Tell the notebooks where the projects are: set `AZURE_IOT_SHIPYARD_CONFIG_PATH` to the configuration root of the
   application (the field help of **Project** shows the folder; see [USAGE.md](../USAGE.md)).

   ```powershell
   $env:AZURE_IOT_SHIPYARD_CONFIG_PATH = '<the configuration root>'
   ```

## Run

A project name other than `demo` goes in `SHIPYARD_PROJECT`.

```powershell
jupytersharp run samples/01-infrastructure.ipynb --fail-fast --output <file outside the repository>
```

A failed verification raises an error, so the exit code is 1. Keep executed notebooks outside the repository: outputs
contain resource names.

The notebooks use the package version written in their first cell, which can be older than the source in this
repository. After a change in a library, pack with a new version and update the `#r` lines: NuGet keeps the first copy of
a version.
