using System.Text.Json.Nodes;
using DotNetAzureHarness.RestCore.Http;

namespace AzureIoT.Device;

/// <summary>Device-to-cloud messages over HTTPS with the device's X.509 certificate.</summary>
public sealed class HubTelemetry(RestClient rest, string hubHost, string deviceId)
{
    /// <summary>api-version of the device HTTPS API.</summary>
    public const string ApiVersion = "2021-04-12";

    private Uri Events => new($"https://{hubHost}/devices/{Uri.EscapeDataString(deviceId)}/messages/events?api-version={ApiVersion}");

    /// <summary>Sends one JSON message. Returns false when the hub refuses the credential (401/403).</summary>
    public async Task<bool> SendAsync(JsonNode message, CancellationToken ct = default)
    {
        var request = new RestRequest(HttpMethod.Post, Events)
        {
            Body = message.ToJsonString(JsonOptions.Compact),
            Headers = new Dictionary<string, string> { ["iothub-contenttype"] = "application/json", ["iothub-contentencoding"] = "utf-8" },
            AcceptStatus = [401, 403],
        };
        var response = await rest.SendAsync(request, ct).ConfigureAwait(false);
        return response.IsSuccess;
    }
}
