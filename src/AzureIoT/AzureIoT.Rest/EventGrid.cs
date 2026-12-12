using System.Text.Json.Nodes;
using DotNetAzureHarness.RestCore.Arm;
using DotNetAzureHarness.Rest;

namespace AzureIoT.Rest;

/// <summary>Event Grid namespaces with the MQTT broker (<c>Microsoft.EventGrid/namespaces</c>).</summary>
public sealed class EventGrid(ArmClient arm, string subscriptionId, string resourceGroup)
{
    private ResourceId Namespace(string name) => ResourceId.Create(subscriptionId, resourceGroup, "Microsoft.EventGrid", "namespaces", name);

    /// <summary>The namespace, or null.</summary>
    public Task<JsonNode?> GetAsync(string name, CancellationToken ct = default) =>
        arm.GetOrNullAsync(Namespace(name).ToString(), ApiVersions.EventGrid, ct);

    /// <summary>Creates the namespace with the MQTT broker when missing (waits) and returns it.</summary>
    public async Task<JsonNode> EnsureMqttNamespaceAsync(string name, string location, IReadOnlyDictionary<string, string>? tags = null, CancellationToken ct = default)
    {
        var existing = await GetAsync(name, ct).ConfigureAwait(false);
        if (existing is not null)
            return existing;
        var body = new JsonObject
        {
            ["location"] = location,
            ["sku"] = new JsonObject { ["name"] = "Standard", ["capacity"] = 1 },
            ["properties"] = new JsonObject { ["topicSpacesConfiguration"] = new JsonObject { ["state"] = "Enabled" } },
        };
        if (tags is { Count: > 0 })
            body["tags"] = ArmTags.ToJson(tags);
        return (await arm.PutAsync(Namespace(name).ToString(), ApiVersions.EventGrid, body, ct).ConfigureAwait(false))!;
    }

    /// <summary>The MQTT host name of a namespace, or null.</summary>
    public static string? MqttHostName(JsonNode? ns) => ns?["properties"]?["topicSpacesConfiguration"]?["hostname"]?.GetValue<string>();

    /// <summary>
    /// Creates or replaces a client recognised by the thumbprint of its certificate. A renewed certificate has a new
    /// thumbprint and needs this again. Observed by WPC (2026-11-22): a client recognised through the ADR CA is refused.
    /// </summary>
    public async Task<JsonNode> SetThumbprintClientAsync(string ns, string client, string thumbprint, CancellationToken ct = default) =>
        (await arm.PutAsync(Namespace(ns).Child("clients", client).ToString(), ApiVersions.EventGrid, new JsonObject
        {
            ["properties"] = new JsonObject
            {
                ["authenticationName"] = client,
                ["clientCertificateAuthentication"] = new JsonObject
                {
                    ["validationScheme"] = "ThumbprintMatch",
                    ["allowedThumbprints"] = new JsonArray(thumbprint),
                },
                ["state"] = "Enabled",
            },
        }, ct).ConfigureAwait(false))!;

    /// <summary>Deletes the namespace and waits. False when it did not exist.</summary>
    public Task<bool> DeleteAsync(string name, CancellationToken ct = default) =>
        arm.DeleteAsync(Namespace(name).ToString(), ApiVersions.EventGrid, ct);
}
