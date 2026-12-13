# Teaching and demos

The application shows the reasoning as well as the result: each operation says what it does, has a **Guidance** box with
what to expect ([GUIDE.md](GUIDE.md)), and each scenario verifies itself in the log.

## Slides

[IoT-Hub-ADR-Lezione.pptx](lessons/IoT-Hub-ADR-Lezione.pptx): 31 slides in Italian with speaker notes, for a session of
60 minutes (updated 2026-11-15). They follow the procedures of the old application and have not been updated for the new
one: the concepts stand, the screens and step names do not. They also declare what was not yet tried against Azure at
that date. The demo notebooks of that session live in the WPC2026 material, outside this repository.

## A demo sequence

1. Show **Save project settings** and **Suggest resource names**: the names are data of the project.
2. `S0`: namespace, DPS, hub, links, roles and the CA hierarchy. It takes several minutes: run it before the lesson.
3. `S2`, `S3`: the bootstrap CA, why it is verified, the enrollment group with the ADR issuer.
4. `S4`, `S5`: registration with a CSR; where each credential is kept.
5. `S6`-`S9`: renewal, revocation, disable and enable, each with its verification.
6. **IoT Hub devices**: compare a thumbprint device with an ADR one.
7. **DPS without ADR**: what a migration from IoT Central looks like.
8. `S99`, `S100`: what is deleted and what stays.

Before running an operation, open its guidance and ask: which identity is acting? What should we see? Is it repeatable,
and what does it cost?

## Ideas to stress

- **DPS is not IoT Hub**: DPS onboards and assigns; then the device talks to the hub directly.
- **Root and issuing CA**: the root is the trust, the issuing CA signs device certificates.
- **Bootstrap and operational credential**: one to get in, one to work.
- **Thumbprint and CA signed**: with a thumbprint the hub knows one certificate; with a CA it knows who signed.
- **Owner is not data access**: control plane and data plane have different roles.
- **The private key stays local**: only the CSR travels.

## Exercises

1. Read an enrollment group and say why its CA had to be verified.
2. Compare the roles assigned by `S0` with what `Owner` allows.
3. Renew a certificate and check that the previous one is still accepted; then revoke and check again.
4. Look at the files of a registration without opening or copying the private key.

## In the classroom

- Use a subscription and names dedicated to the lab, and delete at the end.
- Do not project `settings.json` with real ids, nor any key or token.
- Turn a role error into an explanation of scopes, not into a role at subscription level.

Errors seen so far: [TROUBLESHOOTING.md](TROUBLESHOOTING.md). Flows: [CERTIFICATE-FLOW.md](CERTIFICATE-FLOW.md).
