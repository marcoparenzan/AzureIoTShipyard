using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DotNetAzureHarness.Operations;
using DotNetAzureHarness.RestCore.Arm;
using DotNetAzureHarness.RestCore.Auth;
using DotNetAzureHarness.RestCore.Http;
using Shipyard.Scenarios;

namespace Shipyard.Module.Tests;

public sealed class HubDeviceModuleTests : IDisposable
{
    private const string Sub = "11111111-2222-3333-4444-555555555555";
    private readonly string root = Path.Combine(Path.GetTempPath(), "shipyard-hub-tests", Guid.NewGuid().ToString("N"));
    private readonly List<string> log = [];
    private readonly FakeHub hub = new();

    public HubDeviceModuleTests() => new ScenarioSettings { SubscriptionId = Sub, HubName = "hub-demo" }.Save(ScenarioSettings.Folder(root, "demo"));

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    private Task<string> Run(string operation, string device = "dev-01", string credential = "Self-signed certificate (thumbprint)")
    {
        var values = new Dictionary<string, string> { ["iot.project"] = "demo", ["hub.device"] = device, ["hub.credential"] = credential };
        var rest = new RestClient(new HttpClient(hub), new RestClientOptions { MaxRetries = 0 });
        var tokens = new Tokens();
        var context = new OperationContext(new ArmClient(rest, tokens), tokens, Sub, values, log.Add);
        return new HubDeviceModule(root).Operations.Single(o => o.Id == operation).RunAsync(context, CancellationToken.None);
    }

    [Fact]
    public async Task CreatesADeviceWithItsThumbprintAndKeepsTheKeyInTheProject()
    {
        var outcome = await Run("hub.device-create");

        var sent = hub.Devices["dev-01"]["authentication"]!;
        Assert.Equal("selfSigned", sent["type"]!.GetValue<string>());
        var folder = outcome[(outcome.IndexOf(": ", StringComparison.Ordinal) + 2)..];
        Assert.StartsWith(ScenarioSettings.Folder(root, "demo"), folder);
        Assert.True(File.Exists(Path.Combine(folder, "device-key.pem")));
        var certificate = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(folder, "device-cert.pem")));
        Assert.Equal(certificate.Thumbprint, sent["x509Thumbprint"]!["primaryThumbprint"]!.GetValue<string>());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("hub.device-create"));
    }

    [Fact]
    public async Task DisablingKeepsTheCredentialAndShowingPrintsNoKey()
    {
        hub.Devices["dev-01"] = JsonNode.Parse("""{"deviceId":"dev-01","status":"enabled","authentication":{"type":"sas","symmetricKey":{"primaryKey":"SECRET"}}}""")!.AsObject();

        await Run("hub.device-disable");
        await Run("hub.device-show");

        Assert.Equal("disabled", hub.Devices["dev-01"]["status"]!.GetValue<string>());
        Assert.Equal("SECRET", hub.Devices["dev-01"]["authentication"]!["symmetricKey"]!["primaryKey"]!.GetValue<string>());
        Assert.DoesNotContain(log, l => l.Contains("SECRET"));
    }

    [Fact]
    public async Task ListsEveryPageAndDeletes()
    {
        foreach (var id in new[] { "b", "a", "c" })
            hub.Devices[id] = JsonNode.Parse($$"""{"deviceId":"{{id}}","status":"enabled"}""")!.AsObject();

        Assert.Equal("3 device(s).", await Run("hub.device-list"));
        Assert.Equal("'a' deleted.", await Run("hub.device-delete", "a"));
        Assert.Equal("'a' was not on the hub.", await Run("hub.device-delete", "a"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("hub.device-enable", "a"));
    }

    [Fact]
    public async Task RefusesADeviceIdThatWouldLeaveTheProjectFolder()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("hub.device-create", @"..\..\x"));
        Assert.Empty(hub.Devices);
    }

    // The data plane of a hub: identities in memory, the query answered two at a time.
    private sealed class FakeHub : HttpMessageHandler
    {
        public Dictionary<string, JsonObject> Devices { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/devices/query")
            {
                var from = request.Headers.TryGetValues("x-ms-continuation", out var at) ? int.Parse(at.Single()) : 0;
                var page = Json(HttpStatusCode.OK, new JsonArray([.. Devices.Values.Skip(from).Take(2).Select(d => d.DeepClone())]).ToJsonString());
                if (from + 2 < Devices.Count)
                    page.Headers.Add("x-ms-continuation", (from + 2).ToString());
                return page;
            }

            var id = Uri.UnescapeDataString(path["/devices/".Length..]);
            if (request.Method == HttpMethod.Put)
            {
                Devices[id] = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
                return Json(HttpStatusCode.OK, Devices[id].ToJsonString());
            }

            if (!Devices.TryGetValue(id, out var device))
                return Json(HttpStatusCode.NotFound, """{"Message":"ErrorCode:DeviceNotFound;not found"}""");
            if (request.Method != HttpMethod.Delete)
                return Json(HttpStatusCode.OK, device.ToJsonString());
            Devices.Remove(id);
            return Json(HttpStatusCode.NoContent, "");
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private sealed class Tokens : ITokenProvider
    {
        public ValueTask<AccessToken> GetTokenAsync(string resource, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new AccessToken("tok", DateTimeOffset.UtcNow.AddHours(1)));
    }
}
