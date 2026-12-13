# Design notes

The map of the projects is in [ARCHITECTURE.md](../ARCHITECTURE.md).

## How an operation runs

1. The application registers the modules, one naming convention, the guidance and the sign-in in `Program.cs`. Modules
   are compiled in: adding one is one line.
2. The shell lists the operations by module and group and builds the form from their parameters. Suggestions for a field
   come from the operation (projects on disk, devices on the hub) or from the naming convention.
3. An operation with a confirmation text asks before running (cost, deletion, credentials that stop working).
4. The operation receives the chosen subscription, the tokens, an ARM client, a log and a cancellation token.
5. Cancelling stops the local work, not what Azure has already accepted. Closing the window while an operation runs asks
   first.

## Projects on disk

```text
<configuration root>/
  app-settings.json          values typed in the application (no passwords)
  naming.json                optional: name templates
  scenarios/<project>/
    settings.json            names of the Azure resources, and the subscription
    state.json               current and previous credential of the scenarios
    bootstrap-ca-<fleet>/    DPS bootstrap CA (with its private key)
    classic-ca/              CA of the path without ADR (with its private key)
    devices/<id>/<time>/     keys and certificates of one registration or device
```

The configuration root is `AZURE_IOT_SHIPYARD_CONFIG_PATH`, else `S:\`, else `%LOCALAPPDATA%\AzureIoTShipyard`.
A project belongs to one subscription: an operation on it is refused when another one is chosen.

## Verification and teardown

A scenario reports each check as `OK` or `FAIL`; one failure makes the run fail. Resources created by `S0` carry the tag
`shipyardOwner` with the name prefix of the project: `S100` and **Delete hub and DPS** delete only what has it. The
resource group stays.

## Sign-in and MFA

The sign-in comes from the shell: device code or the Azure CLI session. When Azure refuses a write because it wants a
stronger sign-in, the shell offers **Sign in with MFA** with the challenge Azure sent; the operation is then run again.
The libraries do not sign in again by themselves.

## Limits

- ADR with IoT Hub and certificate management are Azure previews, with API versions that change.
- There is no transactional rollback and no dry run.
- Not verified and not finished: [OPENPOINTS.md](../OPENPOINTS.md).
