using System.Text.Json.Nodes;
using DotNetAzureHarness.RestCore.Arm;

namespace AzureIoT.Rest;

/// <summary>IoT Hub ARM resource: <c>Microsoft.Devices/IotHubs</c>.</summary>
public sealed class IotHubs(ArmClient arm, string subscriptionId, string resourceGroup)
{
    private string Path(string name) => ResourceId.Create(subscriptionId, resourceGroup, "Microsoft.Devices", "IotHubs", name).ToString();

    /// <summary>The hub, or null when it does not exist.</summary>
    public Task<JsonNode?> GetAsync(string name, CancellationToken ct = default) =>
        arm.GetOrNullAsync(Path(name), ApiVersions.IotHubs, ct);

    /// <summary>Lists the hubs of the resource group.</summary>
    public IAsyncEnumerable<JsonNode> ListAsync(CancellationToken ct = default) =>
        arm.ListAsync($"/subscriptions/{subscriptionId}/resourceGroups/{resourceGroup}/providers/Microsoft.Devices/IotHubs", ApiVersions.IotHubs, ct);

    /// <summary>
    /// Creates the hub when missing (waits for the long-running operation) and returns it. An existing hub is returned unchanged.
    /// </summary>
    /// <param name="name">Hub name, globally unique.</param>
    /// <param name="location">Azure region.</param>
    /// <param name="sku"><c>F1</c>, <c>B1</c>, <c>S1</c>... Default <c>S1</c>.</param>
    /// <param name="capacity">Units. Default 1.</param>
    /// <param name="tags">Optional tags.</param>
    /// <param name="ct">Cancellation.</param>
    /// <param name="systemIdentity">Give the hub a system-assigned identity (needed to link it to ADR).</param>
    public async Task<JsonNode> EnsureAsync(string name, string location, string sku = "S1", int capacity = 1, IReadOnlyDictionary<string, string>? tags = null, CancellationToken ct = default, bool systemIdentity = false)
    {
        var existing = await GetAsync(name, ct).ConfigureAwait(false);
        if (existing is not null)
            return existing;
        var body = new JsonObject
        {
            ["location"] = location,
            ["sku"] = new JsonObject { ["name"] = sku, ["capacity"] = capacity },
            ["properties"] = new JsonObject(),
        };
        if (tags is { Count: > 0 })
            body["tags"] = ResourceGroups.Tags(tags);
        if (systemIdentity)
            body["identity"] = new JsonObject { ["type"] = "SystemAssigned" };
        return (await arm.PutAsync(Path(name), ApiVersions.IotHubs, body, ct).ConfigureAwait(false))!;
    }

    /// <summary>Deletes the hub and waits. False when it did not exist.</summary>
    public Task<bool> DeleteAsync(string name, CancellationToken ct = default) =>
        arm.DeleteAsync(Path(name), ApiVersions.IotHubs, ct);

    /// <summary>The hub host name (<c>{name}.azure-devices.net</c>) from the resource, or null.</summary>
    public static string? HostName(JsonNode? hub) => hub?["properties"]?["hostName"]?.GetValue<string>();
}
