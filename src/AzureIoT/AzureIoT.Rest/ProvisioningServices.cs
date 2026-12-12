using System.Text.Json.Nodes;
using AzureIoT.RestCore.Arm;

namespace AzureIoT.Rest;

/// <summary>Device Provisioning Service ARM resource: <c>Microsoft.Devices/provisioningServices</c>. Enrollments and CA certificates come in a later step.</summary>
public sealed class ProvisioningServices(ArmClient arm, string subscriptionId, string resourceGroup)
{
    private string Path(string name) => ResourceId.Create(subscriptionId, resourceGroup, "Microsoft.Devices", "provisioningServices", name).ToString();

    /// <summary>The DPS, or null when it does not exist.</summary>
    public Task<JsonNode?> GetAsync(string name, CancellationToken ct = default) =>
        arm.GetOrNullAsync(Path(name), ApiVersions.ProvisioningServices, ct);

    /// <summary>Creates the DPS when missing (waits) and returns it. An existing one is returned unchanged.</summary>
    /// <param name="name">DPS name.</param>
    /// <param name="location">Azure region.</param>
    /// <param name="hubConnectionStrings">Optional hubs to link, as <c>(hostName, connectionString, location)</c>; empty for a DPS without hubs (the ADR mode).</param>
    /// <param name="tags">Optional tags.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<JsonNode> EnsureAsync(string name, string location, IEnumerable<(string HostName, string ConnectionString, string Location)>? hubConnectionStrings = null, IReadOnlyDictionary<string, string>? tags = null, CancellationToken ct = default)
    {
        var existing = await GetAsync(name, ct).ConfigureAwait(false);
        if (existing is not null)
            return existing;
        var properties = new JsonObject();
        var hubs = new JsonArray();
        foreach (var (host, connection, hubLocation) in hubConnectionStrings ?? [])
            hubs.Add(new JsonObject { ["connectionString"] = connection, ["location"] = hubLocation, ["name"] = host });
        if (hubs.Count > 0)
            properties["iotHubs"] = hubs;
        var body = new JsonObject
        {
            ["location"] = location,
            ["sku"] = new JsonObject { ["name"] = "S1", ["capacity"] = 1 },
            ["properties"] = properties,
        };
        if (tags is { Count: > 0 })
            body["tags"] = ResourceGroups.Tags(tags);
        return (await arm.PutAsync(Path(name), ApiVersions.ProvisioningServices, body, ct).ConfigureAwait(false))!;
    }

    /// <summary>Deletes the DPS and waits. False when it did not exist.</summary>
    public Task<bool> DeleteAsync(string name, CancellationToken ct = default) =>
        arm.DeleteAsync(Path(name), ApiVersions.ProvisioningServices, ct);

    /// <summary>The ID scope of the DPS from the resource, or null.</summary>
    public static string? IdScope(JsonNode? dps) => dps?["properties"]?["idScope"]?.GetValue<string>();
}
