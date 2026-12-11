# AzureIoT.Pki

The local PKI of the lab (phase 2 of the [plan](../PLAN.md)): the certificate and signed-payload functions of WPC2026 (`AzureADRIoTHubLib/lib/Certificates`, `Payload`, `Common/Write-Pem`), ported to .NET.

- Project: `src/AzureIoT/AzureIoT.Pki` · tests: `src/AzureIoT/AzureIoT.Pki.Tests`
- Target: `net11.0`. **No package dependencies**, and no openssl.
- No Azure call: everything happens on this machine. The Azure side (uploading a CA to DPS, the DPS registration that sends the CSR) belongs to `AzureIoT.Rest` (phase 3) and `AzureIoT.Device` (phase 4).

```powershell
dotnet build src/AzureIoT/AzureIoT.Pki
dotnet test  src/AzureIoT/AzureIoT.Pki.Tests
```

## The two PKIs

The full reasoning is in WPC2026 `CONCEPTS.md` §2. This library creates everything on the **local** side:

| | Created here | Issued by Azure |
|---|---|---|
| Bootstrap CA per fleet, its key | `CertificateAuthority.LoadOrCreateBootstrap` | — |
| Bootstrap credential (introduces the device to DPS) | `CertificateAuthority.IssueBootstrapCredential` | — |
| Device operational key + CSR | `SigningRequest.Create` | — |
| Operational certificate | — | ADR, through DPS; read back with `IssuedChain.FromRegistration` |
| Proof of possession for DPS / IoT Hub | `CertificateAuthority.IssueVerificationCertificate` | — |
| Self-signed device (thumbprint auth) | `ClientCredential.CreateSelfSigned` | — |

## WPC function → library

| WPC2026 | AzureIoT.Pki |
|---|---|
| `Write-Pem` | `Pem.Encode`, `Pem.WriteFile` (LF, no BOM) |
| `New-LocalCa` | `CertificateAuthority.Create`, `LoadOrCreate(dir, cn)` (`ca.pem`, `ca-key.pem`; never regenerates an existing CA) |
| `New-DpsBootstrapCa` | `CertificateAuthority.LoadOrCreateBootstrap(outDir, group)` (`bootstrap-ca-{group}`, CN `DPS Bootstrap CA {group}`) |
| `New-DemoLeaf` | `ca.IssueBootstrapCredential(registrationId)` then `.SaveAsBootstrap(dir)` (`bootstrap-key.pem`, `bootstrap-cert.pem`, `bootstrap-chain.pem`) |
| `New-DemoCsr` | `SigningRequest.Create(registrationId)` then `.Save(dir)` (`device-key.pem`, `device.csr.pem`); `.Base64Der` is the DPS `csr` field |
| `New-DemoVerificationCert` | `ca.IssueVerificationCertificate(code)` |
| `Export-IssuedChain` | `IssuedChain.FromRegistration(json)` then `IssuedChain.Save(dir, certs)` (`issued-NN.pem`, `issued-chain.pem`) |
| `Export-AdrCaCertificates` | `AdrCaCertificates.FromIssuedChain(certs)` then `.Save(dir)` (`adr-ica.pem`, `adr-root.pem`, `adr-trust.pem`, **without the final line feed**) |
| `Get-CertSummary` | `CertificateSummary.Of(cert)`, `OfFirstIn(pemText)` (also SHA-1/SHA-256 thumbprints, CA and self-signed flags) |
| notebook 05 self-signed case | `ClientCredential.CreateSelfSigned(cn)` then `.SaveAsDevice(dir)` |
| `Publish-Payload` | `SignedPayload.Sign`, `SignedPayload.Publish(outbox, name, version, bytes, key)` |
| `Test-PayloadSignature` | `SignedPayload.Verify` → `Ok` / `HashMismatch` / `InvalidSignature` |
| `Install-Payload` | `PayloadStore.Install(bytes, manifest, publicKey, trial)` → `Activated` / `Rejected` / `RolledBack` |
| `cert-api.cs` validation rule | `ChainValidator.Validate(…, ChainValidationOptions.AdrDevice)` |

`Get-DevicePayloadTelemetry` ran a PowerShell payload. In `PayloadStore` it becomes the `trial` delegate: the library does not assume what a payload is.

## Choices (same as WPC, verified live there)

- **Keys:** ECC P-384, signatures ECDSA SHA-384. ADR requires P-384 for the operational certificate.
- **CA:** BasicConstraints CA=true without path length (critical); KeyUsage KeyCertSign + CrlSign (critical); SubjectKeyIdentifier. Valid for 1825 days, **starting one day back**, so that a certificate issued with a slightly earlier clock does not start before its issuer.
- **Client leaf:** BasicConstraints CA=false (critical); KeyUsage DigitalSignature (critical); EKU clientAuth `1.3.6.1.5.5.7.3.2`; random positive 128-bit serial. Bootstrap certificates are valid 30 days and start 5 minutes back. The validity is clipped to the CA's.
- **Verification certificate:** CN = code, valid 2 days, throw-away key, no extensions. **Self-signed device:** 365 days, no extensions.
- **Common names** are built with `X500DistinguishedNameBuilder`, so `evil, O=Contoso` stays one CN and does not add an attribute.
- **PEM** is wrapped at 64 columns (RFC 7468). WPC used 76 (`InsertLineBreaks`); both are read by DPS, the Azure CLI and .NET.
- **Signed payload:** ECDSA P-384 / SHA-384 in IEEE P1363 (r‖s, the same on every platform), lowercase hex, plus SHA-256 of the bytes. The manifest fields are `version`, `sig` and `sha256`, as in WPC.

## The ADR critical extension

Every device certificate issued by ADR carries the **critical** Microsoft extension `1.3.6.1.4.1.311.133.1.1.1`. A strict X.509 validator must refuse a critical extension it does not know, and .NET does so (`HasNotSupportedCriticalExtension`). This is also the likely reason why Event Grid refuses ADR certificates when the client is registered by CA (WPC `OPENPOINTS.md`, 2026-11-22; not confirmed by Microsoft).

`ChainValidationOptions.AdrDevice` applies the WPC certificate-API rule:

- the extension is tolerated **on the leaf only** and **by name**;
- any other unknown critical extension is still refused, and the CA certificates must be clean;
- trust anchors are explicit (`CustomRootTrust`, never the machine store);
- with `CheckRevocationOnline = true`, the CRL that ADR publishes is read, and an unreachable CRL counts as a failure (fail closed).

## What is verified

| What | How | Result |
|---|---|---|
| All of the above | 27 offline tests | passed, 2026-12-11 |
| Compatibility with WPC | Read-only check on the real WPC2026 artifacts (CA and device folders): the WPC bootstrap CA loads; CA and leaf **extensions are identical** (same flags, same critical bits, `sha384ECDSA`); WPC leaves validate with this library and leaves issued by this library from the WPC CA validate; WPC bootstrap chain + key load as a TLS client credential; `device-key.pem` matches the ADR-issued certificate | passed, 2026-12-11 |
| Real ADR certificates | Strict validation: **refused** (the extension above). With `AdrDevice`: accepted. With `AdrDevice` + online CRL: `robot-01` accepted, `device-da-revocare` (revoked in WPC notebook 09) **refused as Revoked** | passed, 2026-12-11 |
| Certificates of this library accepted by DPS / IoT Hub | Needs phase 3 (upload, verify, register) | **not run** |

Note found during the check: the WPC bootstrap CA on disk has CN `Demo Bootstrap CA robots`, while the current WPC code (and this library) use `DPS Bootstrap CA {group}`. The CA was created by an earlier version of the notebook. `LoadOrCreateBootstrap` reuses an existing folder whatever its CN, so the existing folders keep working.
