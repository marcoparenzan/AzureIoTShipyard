# Guide to the operations

What to expect from each operation of `Shipyard.App` and what is worth knowing, or explaining, about it. The application shows
these notes under the description of the operation, in **Guidance**; this file is their only source. It replaces the teaching notes
of the PowerShell procedures.

Format: a `##` heading with the operation ids, an `**Expected:**` line, then notes as a list.

## IoT project

## iot.settings.save, iot.settings.suggest
**Expected:** the project has a `settings.json` with the names of its Azure resources.
- A project is a folder of the configuration root, outside the repository: it holds names, certificates and private keys.
- Keep one project for each set of resources. The subscription is part of the project.

## Infrastructure

## iot.s0
**Expected:** resource group, ADR namespace, DPS, IoT Hub, roles, links, certificate authorities and policy exist; `S1` passes.
- The DPS is linked to the namespace before the IoT Hub.
- Everything that exists already is kept: it can be run again, and the certificate authorities are not rotated by accident.
- The integration of ADR with IoT Hub was a preview, limited to some regions (when the old procedure was written: Australia East, Japan East, Central US, UK South).

## iot.s1
**Expected:** hub, DPS and ADR namespace are read; nothing is created.

## iot.s99
**Expected:** the identities and enrollments of the fleet are gone; key files stay in the project folder.

## iot.s100
**Expected:** the resources created by `S0` are deleted; the resource group stays.
- Only resources that carry the owner tag of the project are deleted.

## Certificates and devices (ADR)

## iot.s2
**Expected:** the bootstrap CA of the fleet is verified on the DPS.
- The CA is created once, in the project folder. Its private key never leaves the computer.
- Proof of possession: DPS gives a code, and a certificate with that code as name, signed by the CA, shows who holds the key.

## iot.s3
**Expected:** an enrollment group that accepts the fleet's CA and issues certificates from ADR.
- Three levels: the root and the issuing CA of ADR, then the certificate of the device, issued from its signing request.

## iot.s4
**Expected:** the device is registered and the hub accepts the certificate ADR issued.
- The device makes its own key and sends only the signing request: the private key is never sent.
- The common name of the certificate is the device id: the hub requires the two to match.

## iot.s6
**Expected:** a new certificate is accepted, and the previous one still is.
- A renewal does not revoke: the old certificate stays valid until it expires.

## iot.s7
**Expected:** current and previous certificates are refused.

## iot.s8
**Expected:** the new certificate is accepted and the revoked ones stay refused.

## iot.s9
**Expected:** a disabled device is refused although its certificate is valid; after re-enabling it registers again.
- Disabling acts on the identity, revoking acts on the certificates.

## IoT Hub devices

## hub.access
**Expected:** the signed-in identity has IoT Hub Data Contributor on the hub.
- Device operations use Microsoft Entra, not shared access keys. Being Owner of the subscription is not enough.
- The role is assigned on the hub only, not on the resource group or the subscription. It takes a few minutes to apply.

## hub.device-list, hub.device-show
**Expected:** identities and their authentication are read; no key is shown.

## hub.device-create
**Expected:** the identity exists; key and certificate are in the project folder.
- With a self-signed certificate the hub keeps only its thumbprint.
- Through DPS the device starts with the bootstrap certificate of the fleet and receives the one issued by ADR.
- The private key stays in the project folder and is never sent to Azure.

## hub.device-enable, hub.device-disable
**Expected:** the identity has the new state.

## hub.device-delete
**Expected:** the identity is gone from the hub; local files, ADR device and DPS registration stay.

## DPS without ADR

## classic.create
**Expected:** an IoT Hub and a DPS exist and are linked.
- The path of a migration from IoT Central: no ADR.
- A DPS linked to ADR refuses this link: use a project of its own.
- The hub must allow shared access keys: its connection string goes from the hub to the DPS and is never shown or saved.

## classic.group
**Expected:** the project's CA is verified on the DPS and the enrollment group exists.
- This CA is not the bootstrap CA of the ADR path, and lives in its own folder.

## classic.device-create
**Expected:** the device is registered through DPS and the hub accepts its first message.
- The certificate of the device is signed by the project's CA: the same one is shown to DPS and to the hub.

## classic.hub-ca
**Expected:** the CA is verified on the hub.
- Optional. A device provisioned through DPS was accepted by the hub before this step (seen on 2026-12-13).

## classic.check
**Expected:** hub, DPS, link and enrollment group are read; nothing is changed.

## classic.delete
**Expected:** hub and DPS of the project are deleted; local files stay.

## Edge: Kubernetes

## edge.wsl
**Expected:** the distribution is installed and its default user is not root.
- When WSL itself was missing, Windows must be restarted and the step run again; installing needs an administrator.
- The user is created without a password, with sudo without a password: nothing asks for input later.

## edge.k3s
**Expected:** k3s is active, the node is ready and there is a kubeconfig for Windows.
- k3s is a small Kubernetes: the runtime on which IoT Operations is deployed.
- The kubeconfig holds the administrator key of the cluster.
- A scheduled task keeps WSL running, because the cluster stops with the distribution.

## edge.status
**Expected:** nodes and pods are listed.

## Edge: Azure Arc

## edge.prepare
**Expected:** the resource providers are registering and the edge resource group exists.
- IoT Operations is not available in every region.

## edge.arc
**Expected:** the cluster is connected in Azure, with OIDC issuer and workload identity.
- Arc is the management bridge between the edge cluster and Azure Resource Manager.
- The agents are not upgraded automatically, as the IoT Operations documentation asks.

## Edge: IoT Operations

## edge.keyvault
**Expected:** the Key Vault exists, with role-based access.
- It is the central store of the secrets that are synchronised to the cluster.

## edge.identities
**Expected:** two managed identities exist; the one of secret sync has its role on the Key Vault.
- A separate identity for secrets keeps the privileges of the other components small.

## edge.registry
**Expected:** storage account, schema registry and Device Registry namespace exist.
- Schemas make explicit the contract of the industrial data that are exchanged.
- The Device Registry namespace is the shared catalogue of devices and assets.

## edge.init
**Expected:** the base extensions are installed on the cluster.

## edge.create
**Expected:** the instance and its broker are provisioned in the custom location.
- The broker is the local MQTT data plane on the edge node.
- It takes long and uses much of the machine.

## edge.secretsync
**Expected:** the instance synchronises the Key Vault with the secret sync identity.

## edge.identity
**Expected:** the instance has its managed identity.
- This closes the path: host, cluster, Arc, IoT Operations, identities.

## Edge: devices and removal

## edge.device-list, edge.device-show
**Expected:** the devices of the namespace of the instance are read.
- These are namespaced devices of IoT Operations, not the identities of an IoT Hub.

## edge.device-enable, edge.device-disable
**Expected:** the device has the new state; configuration and endpoints are kept.

## edge.device-delete
**Expected:** the device is gone from the namespace and cannot be recovered.

## edge.device-create
**Expected:** the device exists in the namespace of the instance.

## edge.device-endpoint
**Expected:** the device has an inbound OPC UA endpoint.
- The endpoint is created with anonymous authentication: fit for a simulator, not for production.

## edge.delete-instance, edge.delete-arc, edge.delete-k3s
**Expected:** removed in this order: instance, Arc connection, k3s.
- Key Vault, identities, storage account, schema registry and namespace stay: delete the edge resource group to remove them.
