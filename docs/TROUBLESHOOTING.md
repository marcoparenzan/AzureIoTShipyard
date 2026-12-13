# Troubleshooting

Check the subscription, the resource group and the names of the project first: **Show project settings**.

## Sign-in and permissions

| Symptom | Cause and fix |
|---|---|
| A write is refused with `RequestDisallowedByAzure` or `insufficient_claims`, while reads work | The tenant wants MFA for changes. Use **Sign in with MFA** and run the operation again. With the Azure CLI, a separate profile (`AZURE_CONFIG_DIR`) with the Windows account broker turned off (`az config set core.enable_broker_on_windows=false`) worked when the default one never carried MFA. |
| "The project belongs to another subscription" | Choose that subscription, or run **Save project settings** to move the project to the chosen one. |
| `401` or `IotHubUnauthorized` on devices or enrollments, as Owner | ARM roles give no data access. Run **Give myself access to the devices**, or `S0`; wait a few minutes. |
| `401002 Authorization failed` on DPS | The role Device Provisioning Service Data Contributor is missing on that DPS. |
| `IotHub has DisableLocalAuth flag set to true` | Expected: the application uses Microsoft Entra ID, never the hub keys for device operations. |

## Provisioning

| Symptom | Cause and fix |
|---|---|
| `401002 Invalid certificate` at registration | The enrollment group holds the CA as an inline certificate. Delete the group and run `S2`, `S3` (or step 2 without ADR): the CA is uploaded, verified and referenced by name. |
| "DPS assigned the device but issued no certificate" | The enrollment group has no ADR issuer: recreate it with `S3`. |
| The hub refuses a message with `401` although the certificate is valid | The device id of the connection must be the common name of the certificate. |
| Classic link refused | A DPS linked to ADR refuses it: use a project of its own, with its own DPS, for the path without ADR. |
| Private key of the bootstrap or classic CA lost | The CA cannot be made again with the same key. Move the folder away, delete the group on DPS and run the steps again; devices register again. |
| `NoRegisteredProviderFound` in a region that looks supported | ADR with IoT Hub is a preview, available in few regions (in November 2026: Australia East, Japan East, Central US, UK South). `S0` registers the providers. |

## Scenarios

| Symptom | Cause and fix |
|---|---|
| "Nothing to verify yet: run S4 first" | A scenario uses the credential of an earlier one. |
| `S11` fails the first time on a new Event Grid namespace | The broker closed the connection while still starting. The check now waits; run it again if it fails. |
| `S12` accepts a certificate just revoked | The CRL published by ADR does not list it yet. Run it again later. |
| `S15` cannot write | The Fabric capacity of the workspace must be running. |

## Edge

| Symptom | Cause and fix |
|---|---|
| Step 1 asks for an administrator | Only when WSL itself is missing. |
| Steps 4 or 8-11 fail at once | They need the Azure CLI of Windows, signed in with `az login`. |
| The cluster shows no connectivity in Azure | The status appears some minutes after the agents connect or k3s restarts. |
| A device cannot be created: api-version refused | Devices need the api-version that the installed IoT Operations extension enables; an upgrade can change it. |
| Arc or IoT Operations pods stay pending | If WSL memory is limited in `.wslconfig`, raise it; the module does not check it. |
| A Key Vault name cannot be used again | A deleted vault stays soft-deleted until it is purged. |

## Packages

| Symptom | Cause and fix |
|---|---|
| A notebook cannot find `Shipyard.Scenarios` | The public feed is not in your user `NuGet.Config`: see [samples](../samples/README.md). |
| A version just published is not found | The NuGet client caches the list of a feed for 30 minutes: `dotnet restore --no-cache`. |
| A repacked library keeps its old content | NuGet keeps the first copy of a version: pack with a new version. |

## Sharing errors

Do not paste tokens, keys, connection strings, real ids or `*-key.pem` files into issues or course material. An error
text from Azure can name the signed-in account.
