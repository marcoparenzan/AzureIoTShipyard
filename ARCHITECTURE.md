# Architecture

```text
Shipyard.App            Windows host (WinForms + BlazorWebView) of the Harness shell
 |- Shipyard.Module     IoT project, scenarios, hub devices, DPS without ADR
 |   '- Shipyard.Scenarios    named scenarios with verification and teardown
 |       |- AzureIoT.Device   device side: DPS registration, telemetry, MQTT check
 |       |- AzureIoT.Rest     IoT Hub, DPS, ADR, Event Grid
 |       |- AzureIoT.Pki      what IoT adds to the generic PKI
 |       '- Fabric.Pipelines  package of AzureDataHarness (S15, S98)
 |- Shipyard.Edge       k3s, Azure Arc, IoT Operations and its devices
 '- NetworkModule       package DotNetAzureHarness.Modules.Network
```

All under `src/AzureIoT/`, each library with its `.Tests` project.

## Rules

- **One logic, several front ends.** `ScenarioRunner` is the way to run a scenario. The application calls it through
  `Shipyard.Module`; the notebooks call the scenarios of the same library.
- **A module has no Azure logic of its own.** It declares operations (`IHarnessModule`): parameters, confirmation text,
  and what to call. The shell of DotNetAzureHarness draws the form, signs in, runs and logs.
- **REST first.** Azure is called through its REST APIs. The exceptions are in `Shipyard.Edge`: Linux commands through
  `wsl.exe`, the cluster through the `KubernetesClient` library (no kubectl), the scheduled task through `schtasks.exe`,
  and `az` (its Python, without `cmd.exe`) only for the Arc connection, one Microsoft Entra lookup and `az iot ops`.
- **Dependencies go one way**: IoT depends on Data and on the Harness, never the reverse.
- **Projects and keys stay outside the repository**, in the configuration root.
- The projects share `src/AzureIoT/Directory.Build.props`: `net11.0`, warnings as errors, MIT, build output in
  `D:\Dev\BuildArtifacts\AzureIoTShipyard\`.

The Azure base is the packages `DotNetAzureHarness.RestCore`, `.Rest`, `.Pki`, `.Operations`, `.UI` and
`.Modules.Network`, from [DotNetAzureHarness](https://github.com/marcoparenzan/DotNetAzureHarness).

More detail: [design notes](docs/ARCHITECTURE.md). The projects `src/AzureIoTShipyard.*` and the folder `procedures/` are
the old applications, being removed ([docs/REMOVAL.md](docs/REMOVAL.md)).
