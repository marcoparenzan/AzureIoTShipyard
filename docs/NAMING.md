# Resource names

The application proposes names; you can always type another one. The convention is `TemplateNaming` of
[DotNetAzureHarness.Operations](https://github.com/marcoparenzan/DotNetAzureHarness): each module declares a template and
the limits of the Azure type for every kind of resource it creates.

## Composing a name

A template uses `{project}`, `{env}` and `{region}`:

- **project** and **environment** are the fields of **Names from** in the form;
- **region** is a three-letter code of the region of the resource (`westeurope` → `weu`, `uksouth` → `uks`,
  `eastus2` → `eu2`); an unknown region uses its first three letters;
- only lower-case letters and digits are taken from the values; an empty value is left out;
- when a name is too long for its type, the project name is shortened; types that accept no hyphens get none; types that
  want a letter first get a `p`.

The IoT templates:

| Kind | Template | Limit |
|---|---|---|
| `resourceGroup` | `{project}{env}{region}` | 90 |
| `hubName` | `{project}hub{env}{region}` | 50 |
| `dpsName` | `{project}dps{env}{region}` | 64 |
| `adrNamespace` | `{project}adr{env}{region}` | 63 |
| `issuingCa` | `{project}ica{env}{region}` | 63 |
| `certificatePolicy` | `{project}cp{env}{region}` | 63 |

With project `Demo Hub`, environment `dev` and region `uksouth`: `demohubhubdevuks`, `demohubadrdevuks`.

No hash is added: names that must be unique in the whole of Azure (IoT Hub, DPS, storage account, Key Vault) can be taken
already. Choose another project name or type the name.

## Where the proposals appear

- **Use {name}** under each empty name field (IoT project, edge and network);
- **Suggest resource names**, which fills all the empty names of an IoT project and saves them; names already there stay.

## Changing the convention

Only the pattern: write `naming.json` in the configuration root. It replaces the templates of the kinds it lists.

```json
{ "hubName": "iot-{project}-{env}-{region}" }
```

Kinds: `resourceGroup`, `hubName`, `dpsName`, `adrNamespace`, `issuingCa`, `certificatePolicy`; edge
`edgeResourceGroup`, `arcCluster`, `iotOperationsInstance`, `customLocation`, `keyVault`, `secretsIdentity`,
`instanceIdentity`, `storageAccount`, `schemaRegistry`, `edgeNamespace`; network `virtualNetwork`, `subnet`,
`networkInterface`, `publicIp`, `virtualMachine`, `bastion`, `vpnGateway`, `localNetworkGateway`, `vpnConnection`.

Another logic: implement `INamingConvention` and register it in `Program.cs`.

## Tags

The scenarios tag what they create with `shipyardOwner` (the name prefix of the project), which is what the teardown
checks. The application does not set the `project`, `environment` and `module` tags of the old application.
