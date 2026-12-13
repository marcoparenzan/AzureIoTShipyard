# Removing the old applications and the PowerShell procedures

Inventory of 2026-12-13, read from the sources. **Nothing has been removed.** The operation-by-operation comparison is in
[OPENPOINTS](../OPENPOINTS.md).

## What would go

| Path | What it is |
|---|---|
| `src/AzureIoTShipyard.Desktop`, `.Desktop.Core`, `.Desktop.Tests`, `.Desktop.UiTests` | old desktop application and its tests (143 + 56 at the last run) |
| `src/AzureIoTShipyard.Console` | old console: procedures and the `scenario` command |
| `procedures/` | eight procedures in PowerShell (one parked) and the shared functions |
| `scripts/` (3 files), `tools/` | setup, AIO package publication, certificate rotation test, one-shot migration tool |
| `packaging/azure-aio-windows/` | portable package to install AIO on a Windows VM |
| `AzureIoTShipyard.slnx` (root) | solution of the old projects only |

## Lost unless ported

| # | Function | Today in | In `Shipyard.App` |
|---|---|---|---|
| 1 | Run scenarios from the command line (`scenario list/show/init/run`) | console | no; the notebooks in `samples/` run the scenarios |
| 2 | Dry run | desktop, console | no |
| 3 | Guidance for each step (goal, expected result, teacher notes) | procedure manifests and READMEs | **ported** (2026-12-13): [GUIDE.md](GUIDE.md), shown in **Guidance**; rewritten in English for what the application does |
| 4 | Overview and explorer of the Azure resources, settings deduced from tags | desktop | only suggestions in the fields |
| 5 | Check of the local prerequisites | desktop | partly, edge status |
| 6 | k9s and cluster access from Windows | `azure-kubernetes` 08 | no |
| 7 | Primary/secondary thumbprint rotation of a device | `azure-certificates` (parked) | no |
| 8 | Self-contained package for a Windows VM | `packaging/`, `scripts/` | **not needed** (decided 2026-12-13) |
| 9 | Project tags on the ADR namespace | `azure-iot-adr` | not set |

The projects and parameters saved by the old desktop are not read by the new application, which uses `scenarios/{project}/settings.json`.

## To do before removing

1. **Done** (2026-12-13): `samples/README.md` creates the project with **Save project settings** of the application.
2. **Done** (2026-12-13): `README.md`, `USAGE.md`, `ARCHITECTURE.md`, `docs/ARCHITECTURE.md`, `docs/NAMING.md`,
   `docs/SCENARIOS.md`, `docs/TEACHING-GUIDE.md`, `docs/TROUBLESHOOTING.md` and `docs/CERTIFICATE-FLOW.md` describe the new
   application. Their earlier text is in the history (commit `1de999a`). `PROMPTS.md` is a log of requests and stays as it
   is. At the removal, drop the notes that say the old parts are still there, and their entries in `ROADMAP.md`.
3. Put a git tag on the last commit that has the old parts, so that they can be read again.

## Keep

- `src/Directory.Build.targets`: the new application needs it too.
- `src/AzureIoTShipyard.slnx`: it holds the new projects; only the old entries go.

## Not checked

Whether other repositories or virtual machines use the console or the AIO package. No reference to the old folders was found in
`WPC2026`, nor in the code under `src/AzureIoT`.
