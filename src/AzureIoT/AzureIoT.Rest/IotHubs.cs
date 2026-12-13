using System.Text.Json.Nodes;
using DotNetAzureHarness.RestCore.Arm;
using DotNetAzureHarness.Rest;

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
            body["tags"] = ArmTags.ToJson(tags);
        if (systemIdentity)
            body["identity"] = new JsonObject { ["type"] = "SystemAssigned" };
        return (await arm.PutAsync(Path(name), ApiVersions.IotHubs, body, ct).ConfigureAwait(false))!;
    }

    /// <summary>Deletes the hub and waits. False when it did not exist.</summary>
    public Task<bool> DeleteAsync(string name, CancellationToken ct = default) =>
        arm.DeleteAsync(Path(name), ApiVersions.IotHubs, ct);

    /// <summary>The connection string of a shared access policy of the hub, to link it to a DPS. A secret: never log it.</summary>
    public async Task<string> ConnectionStringAsync(string name, string policy = "iothubowner", CancellationToken ct = default)
    {
        var keys = await arm.PostAsync($"{Path(name)}/IotHubKeys/{Uri.EscapeDataString(policy)}/listkeys", ApiVersions.IotHubs, null, ct).ConfigureAwait(false);
        var key = keys?["primaryKey"]?.GetValue<string>() ?? throw new InvalidOperationException($"The hub returned no key for the policy '{policy}'.");
        return $"HostName={name}.azure-devices.net;SharedAccessKeyName={policy};SharedAccessKey={key}";
    }

    /// <summary>
    /// Registers a CA on the hub and proves possession of its key, unless it is already verified (idempotent).
    /// </summary>
    /// <param name="name">Hub name.</param>
    /// <param name="certificate">Certificate resource name.</param>
    /// <param name="caDer">The CA certificate (public), DER.</param>
    /// <param name="sign">Receives the verification code and returns the DER of a certificate with CN = code, signed by the CA.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<JsonNode> EnsureVerifiedCaAsync(string name, string certificate, byte[] caDer, Func<string, byte[]> sign, CancellationToken ct = default)
    {
        var path = $"{Path(name)}/certificates/{Uri.EscapeDataString(certificate)}";
        var current = await arm.GetOrNullAsync(path, ApiVersions.IotHubs, ct).ConfigureAwait(false);
        if (current?["properties"]?["isVerified"]?.GetValue<bool>() == true)
            return current;
        current ??= await arm.PutAsync(path, ApiVersions.IotHubs, new JsonObject { ["properties"] = new JsonObject { ["certificate"] = Convert.ToBase64String(caDer) } }, ct).ConfigureAwait(false);
        var answer = await arm.PostAsync(path + "/generateVerificationCode", ApiVersions.IotHubs, null, IfMatch(current), ct).ConfigureAwait(false);
        var code = answer?["properties"]?["verificationCode"]?.GetValue<string>() ?? throw new InvalidOperationException("The hub returned no verification code.");
        var body = new JsonObject { ["certificate"] = Convert.ToBase64String(sign(code)) };
        return (await arm.PostAsync(path + "/verify", ApiVersions.IotHubs, body, IfMatch(answer), ct).ConfigureAwait(false))!;

        static Dictionary<string, string> IfMatch(JsonNode? resource) =>
            new() { ["If-Match"] = resource?["etag"]?.GetValue<string>() ?? throw new InvalidOperationException("The certificate resource has no etag.") };
    }

    /// <summary>
    /// Sends the device-to-cloud messages to an external Event Hub: sets a custom endpoint (key based) and a route with
    /// the same name. Replaces the ones with that name, keeps every other. The fallback route is not touched.
    /// </summary>
    /// <param name="name">Hub name.</param>
    /// <param name="endpoint">Name of the endpoint and of the route.</param>
    /// <param name="connectionString">Event Hub connection string, with <c>EntityPath</c>.</param>
    /// <param name="condition">Routing condition.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task SetEventHubRouteAsync(string name, string endpoint, string connectionString, string condition = "true", CancellationToken ct = default) =>
        await UpdateRoutingAsync(name, routing =>
        {
            var endpoints = Section(Section(routing, "endpoints"), "eventHubs", array: true).AsArray();
            Remove(endpoints, endpoint);
            endpoints.Add(new JsonObject
            {
                ["name"] = endpoint,
                ["connectionString"] = connectionString,
                ["authenticationType"] = "keyBased",
                ["subscriptionId"] = subscriptionId,
                ["resourceGroup"] = resourceGroup,
            });
            var routes = Section(routing, "routes", array: true).AsArray();
            Remove(routes, endpoint);
            routes.Add(new JsonObject
            {
                ["name"] = endpoint,
                ["source"] = "DeviceMessages",
                ["condition"] = condition,
                ["endpointNames"] = new JsonArray(endpoint),
                ["isEnabled"] = true,
            });
            return true;
        }, ct).ConfigureAwait(false);

    /// <summary>Removes the route and the Event Hub endpoint with this name; false when neither existed.</summary>
    public Task<bool> RemoveEventHubRouteAsync(string name, string endpoint, CancellationToken ct = default) =>
        UpdateRoutingAsync(name, routing =>
        {
            var routes = Remove(Section(routing, "routes", array: true).AsArray(), endpoint);
            var endpoints = Remove(Section(Section(routing, "endpoints"), "eventHubs", array: true).AsArray(), endpoint);
            return routes || endpoints;
        }, ct);

    private async Task<bool> UpdateRoutingAsync(string name, Func<JsonObject, bool> change, CancellationToken ct)
    {
        var hub = (await GetAsync(name, ct).ConfigureAwait(false))?.AsObject()
                  ?? throw new InvalidOperationException($"IoT Hub '{name}' not found.");
        if (!change(Section(Section(hub, "properties"), "routing").AsObject()))
            return false;
        await arm.PutAsync(Path(name), ApiVersions.IotHubs, hub, ct).ConfigureAwait(false);
        return true;
    }

    private static JsonNode Section(JsonNode parent, string name, bool array = false) =>
        parent[name] ??= array ? new JsonArray() : new JsonObject();

    private static bool Remove(JsonArray items, string name)
    {
        var found = items.FirstOrDefault(i => string.Equals(i?["name"]?.GetValue<string>(), name, StringComparison.OrdinalIgnoreCase));
        return found is not null && items.Remove(found);
    }

    /// <summary>The hub host name (<c>{name}.azure-devices.net</c>) from the resource, or null.</summary>
    public static string? HostName(JsonNode? hub) => hub?["properties"]?["hostName"]?.GetValue<string>();
}
