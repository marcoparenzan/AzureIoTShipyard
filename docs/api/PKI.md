# AzureIoT.Pki

What Azure IoT adds to [DotNetAzureHarness.Pki](https://github.com/marcoparenzan/DotNetAzureHarness/blob/master/docs/PKI.md).
The generic X.509 code (CAs, client certificates, CSRs, chain validation, PEM, signed payloads) moved there on 2026-12-12.

- Project: `src/AzureIoT/AzureIoT.Pki` · tests: `src/AzureIoT/AzureIoT.Pki.Tests`
- Code that uses both needs `using AzureIoT.Pki;` and `using DotNetAzureHarness.Pki;`.

| Here | What it does |
|---|---|
| `CertificateAuthority.LoadOrCreateBootstrap(outDir, group)` | the DPS bootstrap CA of a fleet (`bootstrap-ca-{group}`, CN `DPS Bootstrap CA {group}`) |
| `ca.IssueBootstrapCredential(registrationId)`, `.SaveAsBootstrap(dir)` | the credential that introduces a device to DPS (`bootstrap-key.pem`, `bootstrap-cert.pem`, `bootstrap-chain.pem`) |
| `credential.SaveAsDevice(dir)`, `request.Save(dir)` | `device-key.pem`, `device-cert.pem`, `device.csr.pem` |
| `IssuedChain.FromRegistration(json)`, `.Save(dir, certs)` | the chain ADR issues through DPS (`issued-NN.pem`, `issued-chain.pem`) |
| `AdrCaCertificates.FromIssuedChain(certs)`, `.Save(dir)` | `adr-ica.pem`, `adr-root.pem`, `adr-trust.pem`, **without the final line feed** (Event Grid refuses it otherwise) |
| `ChainValidationOptions.AdrDevice` | accepts the critical extension of ADR certificates (below) |
| `PkiFiles` | the file names |

The layout is that of WPC2026, so existing folders keep working.

## The ADR critical extension

Every device certificate issued by ADR carries the **critical** Microsoft extension `1.3.6.1.4.1.311.133.1.1.1`. A strict X.509
validator must refuse a critical extension it does not know, and .NET does. This is also the likely reason why Event Grid refuses
ADR certificates when the client is registered by CA (not confirmed by Microsoft). `ChainValidationOptions.AdrDevice` accepts it
**on the leaf only** and **by name**.

## Verified (2026-12-11, before the split)

- WPC2026 CA and device folders load; leaves validate in both directions; the certificate extensions are identical.
- Real ADR certificates: refused by strict validation, accepted with `AdrDevice`; with the online CRL, a revoked device is refused.
