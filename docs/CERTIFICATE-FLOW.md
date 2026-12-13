# Certificates, provisioning and roles

Devices use X.509 certificates. Symmetric keys (SAS) are not used.

## Three paths

| Path | Where | What identifies the device |
|---|---|---|
| DPS with ADR | scenarios `S0`-`S9`; **Create a device**, credential "ADR" | an operational certificate issued by the ADR issuing CA |
| DPS without ADR (classic) | group **DPS without ADR** | a certificate signed by the project's own CA |
| IoT Hub only | **Create a device**, credential "thumbprint" | a self-signed certificate: the hub keeps its thumbprint |

## DPS with ADR: two credentials

1. A **bootstrap** certificate, to show up at DPS. It is signed by the fleet's bootstrap CA, a local CA created once per
   project (`bootstrap-ca-<fleet>/`). `S2` uploads it to DPS and verifies it with a proof of possession; `S3` creates the
   enrollment group on it, with the ADR policy as issuer.
2. An **operational** certificate, to talk to IoT Hub. The device makes a new key and a CSR with `CN=<deviceId>`; DPS
   passes the CSR to ADR and returns the chain issued by the ADR issuing CA.

```text
Device                                    Azure
----------------------------------       ----------------------------------------
new key, CSR (CN = device id)
bootstrap certificate + CSR      ----->  DPS checks the enrollment group
                                         DPS assigns hub and device identity
                                         ADR issuing CA signs the CSR
                                 <-----  issued certificate chain
connects to the hub with the key
and the issued certificate
```

The bootstrap CA has nothing to do with the Root and Issuing CA of ADR, whose keys are managed by Azure.

The CA must be **verified** on DPS and the group must refer to it. A group created with the CA as an inline certificate
treats it as an intermediate one and DPS refuses every device with `401002 Invalid certificate` (observed against Azure
in November 2026, with three kinds of key).

## DPS without ADR

A CA of the project (`classic-ca/`, not the bootstrap one) is verified on DPS and, optionally, on the hub. A device gets
a key and a certificate of that CA, registers through DPS and uses the same certificate with the hub. This needs a DPS of
its own: a DPS linked to ADR refuses the classic link.

## Validity

| Certificate | Validity |
|---|---|
| Local CAs (bootstrap, classic) | 5 years |
| Bootstrap certificate of a device | 30 days |
| Operational certificate from ADR | set by the certificate policy; `S0` creates it with 30 days |
| Device certificate without ADR | 90 days |
| Self-signed (thumbprint) | 365 days |

## Renewal and revocation

`S6` registers again and gets a new certificate; the previous one is still accepted. `S7` revokes the certificates of the
device in ADR; `S8` registers again. In the runs so far the hub refused a revoked certificate at once; a service of your own that reads the
CRL learns of it later. Primary/secondary thumbprint rotation is not in the application.

## Files

```text
<project>/devices/<device id>/<time>/
  bootstrap-key.pem  bootstrap-cert.pem  bootstrap-chain.pem     (ADR path)
  device-key.pem     device-cert.pem     issued-chain.pem
```

Which files exist depends on the path. Every registration uses a new folder, so an earlier key is never overwritten.
Private keys never leave the computer: the CSR carries the public key only.

## Roles

| Who | Where | Role | Why |
|---|---|---|---|
| the signed-in identity | the DPS | Device Provisioning Service Data Contributor | enrollments |
| the signed-in identity | the hub | IoT Hub Data Contributor | device identities |
| ADR namespace identity | DPS, hub | Contributor, and IoT Hub Data Contributor on the hub | issue and synchronize |
| ADR namespace identity | ADR namespace | Azure Device Registry Administrator | issue certificates |
| DPS and hub identities | ADR namespace | Contributor | use the namespace |

`S0` assigns them and waits for them to apply; creating them needs Owner or User Access Administrator. `Owner` alone does
not give access to the data planes. In a project that was not created by `S0`, **Give myself access to the devices**
assigns the hub role.

## Microsoft references

- [Certificate management overview](https://learn.microsoft.com/en-us/azure/iot/iot-certificate-management-overview)
- [Device certificate issuance](https://learn.microsoft.com/en-us/azure/iot-hub/concept-certificate-issuance)
- [DPS access with Microsoft Entra ID](https://learn.microsoft.com/en-us/azure/iot-dps/concepts-control-access-dps-azure-ad)
- [Azure built-in roles](https://learn.microsoft.com/en-us/azure/role-based-access-control/built-in-roles)
