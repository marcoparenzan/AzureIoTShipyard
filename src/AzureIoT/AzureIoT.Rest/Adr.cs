using System.Text.Json.Nodes;
using DotNetAzureHarness.RestCore.Arm;
using DotNetAzureHarness.Rest;

namespace AzureIoT.Rest;

/// <summary>Azure Device Registry (<c>Microsoft.DeviceRegistry</c>): namespaces and registry devices.</summary>
public sealed class Adr(ArmClient arm, string subscriptionId, string resourceGroup, string namespaceName)
{
    private ResourceId Namespace => ResourceId.Create(subscriptionId, resourceGroup, "Microsoft.DeviceRegistry", "namespaces", namespaceName);

    private string DevicePath(string device) => Namespace.Child("registryDevices", device).ToString();

    /// <summary>The namespace, or null when it does not exist.</summary>
    public Task<JsonNode?> GetNamespaceAsync(CancellationToken ct = default) =>
        arm.GetOrNullAsync(Namespace.ToString(), ApiVersions.Adr, ct);

    /// <summary>Creates the namespace (with its system identity, also used outbound) when missing and returns it.</summary>
    public async Task<JsonNode> EnsureNamespaceAsync(string location, CancellationToken ct = default, IReadOnlyDictionary<string, string>? tags = null)
    {
        var existing = await GetNamespaceAsync(ct).ConfigureAwait(false);
        if (existing is not null)
            return existing;
        var body = new JsonObject
        {
            ["location"] = location,
            ["identity"] = new JsonObject { ["type"] = "SystemAssigned" },
            ["properties"] = new JsonObject { ["outboundIdentity"] = new JsonObject { ["type"] = "SystemAssigned" } },
        };
        if (tags is { Count: > 0 })
            body["tags"] = ArmTags.ToJson(tags);
        return (await arm.PutAsync(Namespace.ToString(), ApiVersions.Adr, body, ct).ConfigureAwait(false))!;
    }

    /// <summary>Deletes the namespace and waits. False when it did not exist.</summary>
    public Task<bool> DeleteNamespaceAsync(CancellationToken ct = default) =>
        arm.DeleteAsync(Namespace.ToString(), ApiVersions.Adr, ct);

    /// <summary>Lists the registry devices.</summary>
    public IAsyncEnumerable<JsonNode> ListDevicesAsync(CancellationToken ct = default) =>
        arm.ListAsync(Namespace + "/registryDevices", ApiVersions.Adr, ct);

    /// <summary>One registry device, or null.</summary>
    public Task<JsonNode?> GetDeviceAsync(string device, CancellationToken ct = default) =>
        arm.GetOrNullAsync(DevicePath(device), ApiVersions.Adr, ct);

    /// <summary>
    /// The registry device of a provisioned device, or null. ADR names the devices it creates at DPS registration
    /// <c>{registrationId}-{suffix}</c>: the registration id is in <c>properties.externalDeviceId</c> (observed 2026-12-12).
    /// </summary>
    public async Task<JsonNode?> FindByExternalIdAsync(string externalDeviceId, CancellationToken ct = default)
    {
        await foreach (var device in ListDevicesAsync(ct).ConfigureAwait(false))
        {
            if (device["properties"]?["externalDeviceId"]?.GetValue<string>() == externalDeviceId)
                return device;
        }

        return null;
    }

    /// <summary>Creates a registry device (for example an autonomous one, without credentials).</summary>
    /// <param name="device">Device name.</param>
    /// <param name="location">Region, the namespace's.</param>
    /// <param name="enabled">Initial enablement.</param>
    /// <param name="properties">Optional extra properties such as <c>manufacturer</c>, <c>model</c>, <c>operatingSystem</c>.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<JsonNode> CreateDeviceAsync(string device, string location, bool enabled = true, JsonObject? properties = null, CancellationToken ct = default)
    {
        var p = properties is null ? new JsonObject() : (JsonObject)properties.DeepClone();
        p["enablementState"] = enabled ? "Enabled" : "Disabled";
        var body = new JsonObject { ["location"] = location, ["properties"] = p };
        return (await arm.PutAsync(DevicePath(device), ApiVersions.Adr, body, ct).ConfigureAwait(false))!;
    }

    /// <summary>Enables or disables a device (<c>enablementState</c>).</summary>
    public async Task<JsonNode> SetEnabledAsync(string device, bool enabled, CancellationToken ct = default) =>
        (await arm.PatchAsync(DevicePath(device), ApiVersions.Adr,
            new JsonObject { ["properties"] = new JsonObject { ["enablementState"] = enabled ? "Enabled" : "Disabled" } }, ct).ConfigureAwait(false))!;

    /// <summary>Updates properties of a device (merge).</summary>
    public async Task<JsonNode> UpdateDeviceAsync(string device, JsonObject properties, CancellationToken ct = default) =>
        (await arm.PatchAsync(DevicePath(device), ApiVersions.Adr, new JsonObject { ["properties"] = properties }, ct).ConfigureAwait(false))!;

    /// <summary>Deletes a device and waits. False when it did not exist.</summary>
    public Task<bool> DeleteDeviceAsync(string device, CancellationToken ct = default) =>
        arm.DeleteAsync(DevicePath(device), ApiVersions.Adr, ct);

    /// <summary>Lists the authentication profiles of a device (preview api-version, see <see cref="ApiVersions.AdrPreview"/>).</summary>
    public IAsyncEnumerable<JsonNode> ListAuthenticationProfilesAsync(string device, CancellationToken ct = default) =>
        arm.ListAsync(DevicePath(device) + "/authenticationProfiles", ApiVersions.AdrPreview, ct);

    /// <summary>Revokes the certificates of an authentication profile (preview api-version). Body and result not yet verified live.</summary>
    public Task<JsonNode?> RevokeCertificatesAsync(string device, string profile, CancellationToken ct = default) =>
        arm.PostAsync($"{DevicePath(device)}/authenticationProfiles/{profile}/revokeCertificates", ApiVersions.AdrPreview, null, ct);

    /// <summary>Links a DPS to the namespace (<c>provisioning.endpoints</c>). Roles must be granted first.</summary>
    public Task<JsonNode> LinkDpsAsync(string endpoint, string dpsResourceId, CancellationToken ct = default) =>
        LinkAsync("provisioning", endpoint, "Microsoft.Devices/provisioningServices", dpsResourceId, ct);

    /// <summary>Links an IoT Hub to the namespace (<c>messaging.endpoints</c>). Roles must be granted first.</summary>
    public Task<JsonNode> LinkHubAsync(string endpoint, string hubResourceId, CancellationToken ct = default) =>
        LinkAsync("messaging", endpoint, "Microsoft.Devices/IotHubs", hubResourceId, ct);

    private async Task<JsonNode> LinkAsync(string section, string endpoint, string endpointType, string resourceId, CancellationToken ct)
    {
        var current = (await GetNamespaceAsync(ct).ConfigureAwait(false))?["properties"]?[section]?["endpoints"]?[endpoint];
        if (current?["linkingState"]?.GetValue<string>() == "Succeeded")
            return current.DeepClone();

        var body = new JsonObject
        {
            ["properties"] = new JsonObject
            {
                [section] = new JsonObject
                {
                    ["endpoints"] = new JsonObject
                    {
                        [endpoint] = new JsonObject
                        {
                            ["endpointType"] = endpointType,
                            ["resourceId"] = resourceId,
                            ["inboundCallerIdentity"] = new JsonObject { ["type"] = "SystemAssigned" },
                        },
                    },
                },
            },
        };
        await arm.PatchAsync(Namespace.ToString(), ApiVersions.AdrPreview, body, ct).ConfigureAwait(false);

        // The link itself completes after the PATCH: read its state until it settles.
        for (var attempt = 0; ; attempt++)
        {
            var state = (await arm.GetAsync(Namespace.ToString(), ApiVersions.AdrPreview, ct).ConfigureAwait(false))?["properties"]?[section]?["endpoints"]?[endpoint];
            var linking = state?["linkingState"]?.GetValue<string>();
            if (linking == "Succeeded")
                return state!.DeepClone();
            if (linking == "Failed" || attempt >= 60)
                throw new InvalidOperationException($"ADR link '{endpoint}' is {linking ?? "missing"}: {state?.ToJsonString()}");
            await Task.Delay(arm.Lro.PollInterval, ct).ConfigureAwait(false);
        }
    }

    private ResourceId CaId(string ca) => Namespace.Child("certificateAuthorities", ca);

    /// <summary>Creates the namespace Root CA (ECC, service managed) when missing.</summary>
    public Task<JsonNode> EnsureRootCaAsync(string ca, string location, CancellationToken ct = default) =>
        EnsureAsync(CaId(ca), location, new JsonObject { ["certificateAuthorityType"] = "Root", ["keyType"] = "ECC" }, ct);

    /// <summary>Creates an issuing CA signed by a Root CA of the same namespace when missing.</summary>
    public Task<JsonNode> EnsureIssuingCaAsync(string ca, string location, string rootCa, CancellationToken ct = default) =>
        EnsureAsync(CaId(ca), location, new JsonObject
        {
            ["certificateAuthorityType"] = "ICA",
            ["keyType"] = "ECC",
            ["issuer"] = new JsonObject { ["issuerType"] = "Microsoft", ["certificateAuthorityResourceId"] = CaId(rootCa).ToString() },
        }, ct);

    /// <summary>Creates a certificate policy (leaf validity) on an issuing CA when missing.</summary>
    public Task<JsonNode> EnsureCertificatePolicyAsync(string ca, string policy, string location, int validityDays, CancellationToken ct = default) =>
        EnsureAsync(CaId(ca).Child("certificatePolicies", policy), location,
            new JsonObject { ["certificate"] = new JsonObject { ["validityPeriodInDays"] = validityDays } }, ct);

    /// <summary>Deletes a certificate policy; false when it did not exist.</summary>
    public Task<bool> DeleteCertificatePolicyAsync(string ca, string policy, CancellationToken ct = default) =>
        arm.DeleteAsync(CaId(ca).Child("certificatePolicies", policy).ToString(), ApiVersions.AdrPreview, ct);

    /// <summary>Deletes a certificate authority; false when it did not exist.</summary>
    public Task<bool> DeleteCertificateAuthorityAsync(string ca, CancellationToken ct = default) =>
        arm.DeleteAsync(CaId(ca).ToString(), ApiVersions.AdrPreview, ct);

    private async Task<JsonNode> EnsureAsync(ResourceId id, string location, JsonObject properties, CancellationToken ct) =>
        await arm.GetOrNullAsync(id.ToString(), ApiVersions.AdrPreview, ct).ConfigureAwait(false)
        ?? (await arm.PutAsync(id.ToString(), ApiVersions.AdrPreview, new JsonObject { ["location"] = location, ["properties"] = properties }, ct).ConfigureAwait(false))!;

    private string GroupPath(string group) => Namespace.Child("groups", group).ToString();

    /// <summary>Creates or replaces a query group of registry devices, for example <c>WHERE model = 'SensorV1'</c>.</summary>
    public async Task<JsonNode> EnsureGroupAsync(string group, string queryFilter, string location, CancellationToken ct = default) =>
        (await arm.PutAsync(GroupPath(group), ApiVersions.AdrPreview, new JsonObject
        {
            ["location"] = location,
            ["properties"] = new JsonObject { ["groupType"] = "RegistryDevice", ["queryFilter"] = queryFilter },
        }, ct).ConfigureAwait(false))!;

    /// <summary>The members of a group, following <c>skipToken</c>.</summary>
    public async Task<IReadOnlyList<JsonNode>> ListGroupMembersAsync(string group, CancellationToken ct = default)
    {
        var members = new List<JsonNode>();
        string? token = null;
        do
        {
            var body = new JsonObject();
            if (token is not null)
                body["skipToken"] = token;
            var page = await arm.PostAsync(GroupPath(group) + "/listMembers", ApiVersions.AdrPreview, body, ct).ConfigureAwait(false);
            members.AddRange((page?["members"] as JsonArray ?? []).Select(m => m!.DeepClone()));
            var next = page?["skipToken"]?.GetValue<string>();
            token = next == token ? null : next;
        }
        while (!string.IsNullOrEmpty(token));
        return members;
    }

    /// <summary>Deletes a group; false when it did not exist.</summary>
    public Task<bool> DeleteGroupAsync(string group, CancellationToken ct = default) =>
        arm.DeleteAsync(GroupPath(group), ApiVersions.AdrPreview, ct);
}
