using System.Text.Json.Nodes;
using DotNetAzureHarness.RestCore.Arm;

namespace AzureIoT.Rest;

/// <summary>Azure Device Registry (<c>Microsoft.DeviceRegistry</c>): namespaces and registry devices.</summary>
public sealed class Adr(ArmClient arm, string subscriptionId, string resourceGroup, string namespaceName)
{
    private ResourceId Namespace => ResourceId.Create(subscriptionId, resourceGroup, "Microsoft.DeviceRegistry", "namespaces", namespaceName);

    private string DevicePath(string device) => Namespace.Child("registryDevices", device).ToString();

    /// <summary>The namespace, or null when it does not exist.</summary>
    public Task<JsonNode?> GetNamespaceAsync(CancellationToken ct = default) =>
        arm.GetOrNullAsync(Namespace.ToString(), ApiVersions.Adr, ct);

    /// <summary>Creates the namespace when missing and returns it. Body not yet verified live: see OPENPOINTS.</summary>
    public async Task<JsonNode> EnsureNamespaceAsync(string location, CancellationToken ct = default)
    {
        var existing = await GetNamespaceAsync(ct).ConfigureAwait(false);
        if (existing is not null)
            return existing;
        var body = new JsonObject { ["location"] = location, ["identity"] = new JsonObject { ["type"] = "SystemAssigned" }, ["properties"] = new JsonObject() };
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
}
