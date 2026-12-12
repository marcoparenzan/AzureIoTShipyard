using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using DotNetAzureHarness.Operations;
using DotNetAzureHarness.RestCore.Arm;
using DotNetAzureHarness.RestCore.Auth;
using DotNetAzureHarness.RestCore.Http;

namespace Shipyard.Edge.Tests;

public sealed class EdgeModuleTests : IDisposable
{
    private const string Sub = "11111111-2222-3333-4444-555555555555";
    private const string Kubeconfig = "apiVersion: v1\nclient-key-data: SECRETKEY";

    private readonly string home = Path.Combine(Path.GetTempPath(), "shipyard-edge-tests", Guid.NewGuid().ToString("N"));
    private readonly List<(string File, string[] Args)> processes = [];
    private readonly List<string> log = [];
    private readonly FakeArm azure = new();
    private readonly FakeCluster cluster = new();

    public void Dispose()
    {
        if (Directory.Exists(home))
            Directory.Delete(home, recursive: true);
    }

    private const string CustomLocationsObject = "22222222-2222-2222-2222-222222222222";
    private int statusExit;
    private int listExit;

    private EdgeModule Module() => new(Run, _ => cluster, home, (_, _) => Task.CompletedTask, ("az", []));

    private Task<int> Run(string file, IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken ct)
    {
        processes.Add((file, [.. arguments]));
        if (arguments is ["ad", "sp", "show", ..])
        {
            onLine("WARNING: something from the CLI");
            onLine(CustomLocationsObject);
        }

        if (file == "wsl.exe" && arguments is ["--status"])
            return Task.FromResult(statusExit);
        if (file == "wsl.exe" && arguments is ["--list", ..])
            return Task.FromResult(listExit);
        if (file == "wsl.exe" && Script(arguments) is { } script)
        {
            if (script.StartsWith("cat /etc/rancher", StringComparison.Ordinal))
            {
                foreach (var line in Kubeconfig.Split('\n'))
                    onLine(line);
            }
            else if (script == "id -un")
                onLine(processes.Count(p => Script(p.Args) == "id -un") > 1 ? "demo" : "root");
        }

        return Task.FromResult(0);
    }

    private static string? Script(IReadOnlyList<string> arguments)
    {
        var last = arguments.Count > 0 ? arguments[^1] : "";
        return last.StartsWith("echo ", StringComparison.Ordinal)
            ? Encoding.UTF8.GetString(Convert.FromBase64String(last.Split(' ')[1]))
            : null;
    }

    private Task<string> Execute(string operation, params (string Key, string Value)[] values)
    {
        var all = new Dictionary<string, string>
        {
            ["edge.distro"] = "Ubuntu-26.04", ["edge.resourceGroup"] = "rg-edge", ["edge.location"] = "westeurope",
            ["edge.cluster"] = "arc-demo", ["edge.instance"] = "aio-demo", ["edge.device"] = "dev-1", ["edge.user"] = "demo",
        };
        foreach (var (key, value) in values)
            all[key] = value;
        var rest = new RestClient(new HttpClient(azure), new RestClientOptions { MaxRetries = 0 });
        var tokens = new Tokens();
        var context = new OperationContext(new ArmClient(rest, tokens), tokens, Sub, all, log.Add);
        return Module().Operations.Single(o => o.Id == operation).RunAsync(context, CancellationToken.None);
    }

    [Fact]
    public void AsksBeforeChangingTheMachineOrDeleting()
    {
        var operations = Module().Operations;

        Assert.Equal(operations.Count, operations.Select(o => o.Id).Distinct().Count());
        Assert.All(["edge.wsl", "edge.k3s", "edge.arc", "edge.registry", "edge.init", "edge.create", "edge.delete-instance", "edge.delete-arc", "edge.delete-k3s", "edge.device-delete"],
            id => Assert.NotNull(operations.Single(o => o.Id == id).Confirmation));
        Assert.Empty(processes);
    }

    [Theory]
    [InlineData("Ubuntu; rm -rf /", "demo")]
    [InlineData("Ubuntu-26.04", "x' ; reboot; '")]
    [InlineData("Ubuntu-26.04", "root")]
    public async Task RefusesNamesThatCouldChangeTheCommand(string distro, string user)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Execute("edge.wsl", ("edge.distro", distro), ("edge.user", user)));
        Assert.Empty(processes);
    }

    [Fact]
    public async Task CreatesTheLinuxUserAsRootWhenThereIsNone()
    {
        await Execute("edge.wsl");

        var create = Assert.Single(processes, p => Script(p.Args)?.Contains("useradd", StringComparison.Ordinal) == true);
        Assert.Equal(["-d", "Ubuntu-26.04", "-u", "root"], create.Args[..4]);
        Assert.Contains("u='demo'", Script(create.Args));
        Assert.DoesNotContain("\r", Script(create.Args));
    }

    [Theory]
    [InlineData(0, true)]   // WSL without distributions: listing fails, the status does not.
    [InlineData(1, false)]  // no WSL at all: Windows must restart first.
    public async Task TellsAnEmptyWslFromAMissingOne(int status, bool createsTheUser)
    {
        (statusExit, listExit) = (status, 1);

        var result = await Execute("edge.wsl");

        Assert.Contains(processes, p => p.Args is ["--install", "Ubuntu-26.04", "--no-launch"]);
        Assert.Equal(createsTheUser, !result.Contains("restart Windows", StringComparison.Ordinal));
        Assert.Equal(createsTheUser, processes.Any(p => Script(p.Args)?.Contains("useradd", StringComparison.Ordinal) == true));
    }

    [Fact]
    public async Task InstallsK3sWritingItsOwnKubeconfigWithoutLoggingIt()
    {
        Directory.CreateDirectory(Path.Combine(home, ".kube"));
        File.WriteAllText(Path.Combine(home, ".kube", "config"), "mine");

        await Execute("edge.k3s");

        Assert.Contains("SECRETKEY", File.ReadAllText(Path.Combine(home, ".kube", "k3s-Ubuntu-26.04.yaml")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(home, ".kube", "config")));
        Assert.DoesNotContain(log, l => l.Contains("SECRETKEY", StringComparison.Ordinal));
        Assert.Contains(processes, p => Script(p.Args)?.Contains("get.k3s.io", StringComparison.Ordinal) == true);
        Assert.Contains(processes, p => p.File == "schtasks.exe" && p.Args[0] == "/Create");
    }

    [Fact]
    public async Task UninstallingAlsoEndsTheProcessThatKeptTheDistributionOn()
    {
        await Execute("edge.delete-k3s");

        var end = processes.FindIndex(p => p.File == "schtasks.exe" && p.Args[0] == "/End");
        var kill = processes.FindIndex(p => p.Args is ["-d", "Ubuntu-26.04", "--exec", "pkill", "-fx", "sleep 1000000000"]);
        Assert.True(end >= 0 && kill > end);
    }

    [Fact]
    public void TheKeepAliveTaskIsValidXml()
    {
        var xml = XDocument.Parse(Wsl.KeepAliveXml("Ubuntu-26.04", @"PC\a&b", new DateTime(2026, 1, 2, 3, 4, 5)).Replace("encoding=\"UTF-16\"", "encoding=\"utf-8\""));
        var ns = xml.Root!.Name.Namespace;

        Assert.Equal("conhost.exe", xml.Descendants(ns + "Command").Single().Value);
        Assert.Equal("--headless wsl.exe -d Ubuntu-26.04 --exec sleep 1000000000", xml.Descendants(ns + "Arguments").Single().Value);
        Assert.All(xml.Descendants(ns + "UserId"), u => Assert.Equal(@"PC\a&b", u.Value));
    }

    [Fact]
    public async Task RefusesARegionWithoutIoTOperationsBeforeTouchingTheCluster()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Execute("edge.arc", ("edge.location", "uksouth")));

        Assert.Contains("westeurope", error.Message);
        Assert.Empty(processes);
    }

    [Fact]
    public async Task ConnectsWithTheWindowsCliAndTheKubeconfigOfTheDistribution()
    {
        await Execute("edge.k3s");
        processes.Clear();

        await Execute("edge.arc");

        var connect = Assert.Single(processes, p => p.File == "az" && p.Args is ["connectedk8s", "connect", ..]);
        Assert.Contains(Path.Combine(home, ".kube", "k3s-Ubuntu-26.04.yaml"), connect.Args);
        Assert.Contains(Sub, connect.Args);
        Assert.Contains("--disable-auto-upgrade", connect.Args);

        // The only Linux command gives k3s the issuer of Arc, in a file of its own.
        var issuer = Assert.Single(processes, p => p.File == "wsl.exe");
        Assert.Contains("'https://issuer.example/t/c/'", Script(issuer.Args));
        Assert.Contains("config.yaml.d/90-shipyard-arc.yaml", Script(issuer.Args));

        var features = Assert.Single(processes, p => p.File == "az" && p.Args is ["connectedk8s", "enable-features", ..]);
        Assert.Contains(CustomLocationsObject, features.Args);
        Assert.Equal(["--features", "cluster-connect", "custom-locations"], features.Args[^3..]);
    }

    [Fact]
    public async Task CreatesADeviceOnTheCustomLocationOfTheInstance()
    {
        Assert.Equal("Device created.", await Execute("edge.device-create", ("edge.model", "m1")));

        var put = Assert.Single(azure.Requests, r => r.Method == "PUT");
        Assert.EndsWith("/namespaces/ns-demo/devices/dev-1", put.Path);
        Assert.Equal("?api-version=2026-04-01", Assert.Single(azure.ApiVersionsOfPuts)); // newer ones are refused by the cluster
        var body = JsonNode.Parse(put.Body!)!;
        Assert.Equal("CustomLocation", body["extendedLocation"]!["type"]!.GetValue<string>());
        Assert.Equal("northeurope", body["location"]!.GetValue<string>());
        Assert.Equal("m1", body["properties"]!["model"]!.GetValue<string>());
        Assert.Empty(processes);
    }

    [Theory]
    [InlineData("Succeeded", 0)]
    [InlineData("Failed", 1)] // a refused creation leaves the resource behind
    public async Task WritesAnExistingDeviceAgainOnlyWhenItFailed(string state, int puts)
    {
        azure.Existing["/subscriptions/x/resourceGroups/rg/providers/Microsoft.DeviceRegistry/namespaces/ns-demo/devices/dev-1"] =
            $$$"""{"properties":{"provisioningState":"{{{state}}}"}}""";

        await Execute("edge.device-create");

        Assert.Equal(puts, azure.Requests.Count(r => r.Method == "PUT"));
    }

    private const string Group = $"/subscriptions/{Sub}/resourceGroups/rg-edge/providers";

    private Task<string> CreateRegistry(string account = "stedge01") => Execute("edge.registry",
        ("edge.storageAccount", account), ("edge.schemaRegistry", "sr-demo"), ("edge.namespace", "ns-edge"));

    [Fact]
    public async Task CreatesTheStorageTheSchemaRegistryItsAccessAndTheNamespace()
    {
        await CreateRegistry();

        var puts = azure.Requests.Where(r => r.Method == "PUT").ToList();
        var container = $"{Group}/Microsoft.Storage/storageAccounts/stedge01/blobServices/default/containers/schemaregistry";
        Assert.Equal(5, puts.Count);
        Assert.Equal($"{Group}/Microsoft.Storage/storageAccounts/stedge01", puts[0].Path);
        Assert.True(JsonNode.Parse(puts[0].Body!)!["properties"]!["isHnsEnabled"]!.GetValue<bool>());
        Assert.Equal(container, puts[1].Path);
        Assert.Equal($"{Group}/Microsoft.DeviceRegistry/schemaRegistries/sr-demo", puts[2].Path);
        Assert.Equal("https://stedge01.blob.core.windows.net/schemaregistry", JsonNode.Parse(puts[2].Body!)!["properties"]!["storageAccountContainerUrl"]!.GetValue<string>());
        // The role is on the container only, not on the account.
        Assert.StartsWith(container + "/providers/Microsoft.Authorization/roleAssignments/", puts[3].Path);
        Assert.Contains("ba92f5b4-2d11-453d-a403-e96b0029c9fe", puts[3].Body);
        Assert.Contains("principal-1", puts[3].Body);
        Assert.Equal($"{Group}/Microsoft.DeviceRegistry/namespaces/ns-edge", puts[4].Path);
    }

    [Fact]
    public async Task RunningItAgainCreatesNothing()
    {
        await CreateRegistry();
        azure.Requests.Clear();

        await CreateRegistry();

        Assert.DoesNotContain(azure.Requests, r => r.Method == "PUT");
    }

    [Theory]
    [InlineData("st-edge")]
    [InlineData("StEdge")]
    [InlineData("st")]
    public async Task RefusesAStorageNameAzureWouldNotAccept(string account)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => CreateRegistry(account));
        Assert.Empty(azure.Requests);
    }

    [Fact]
    public async Task RefusesAStorageWithoutHierarchicalNamespace()
    {
        azure.Existing[$"{Group}/Microsoft.Storage/storageAccounts/stedge01"] = """{"properties":{"isHnsEnabled":false}}""";

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateRegistry());
        Assert.DoesNotContain(azure.Requests, r => r.Method == "PUT");
    }

    [Fact]
    public async Task RefusesARegistryThatUsesAnotherStorageBeforeCreatingAnything()
    {
        azure.Existing[$"{Group}/Microsoft.DeviceRegistry/schemaRegistries/sr-demo"] =
            """{"properties":{"storageAccountContainerUrl":"https://other.blob.core.windows.net/schemaregistry"}}""";

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateRegistry());
        Assert.DoesNotContain(azure.Requests, r => r.Method == "PUT");
    }

    [Fact]
    public async Task RefusesADeviceNameThatIsAPath() =>
        await Assert.ThrowsAsync<ArgumentException>(() => Execute("edge.device-delete", ("edge.device", "a/../../b")));

    private sealed class FakeCluster : IEdgeCluster
    {
        public Task<(int Ready, int Total)> NodesAsync(CancellationToken cancellationToken) => Task.FromResult((1, 1));
        public Task<string> PodSummaryAsync(CancellationToken cancellationToken) => Task.FromResult("pods ready 1/1");
        public Task<string?> NamespaceAnnotationAsync(string name, string key, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
        public Task RemoveNamespaceAnnotationsAsync(string name, IReadOnlyCollection<string> keys, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeArm : HttpMessageHandler
    {
        public List<(string Method, string Path, string? Body)> Requests { get; } = [];

        private int clusterReads;

        public List<string> ApiVersionsOfPuts { get; } = [];

        /// <summary>Resources that exist: put by the test, or created by a PUT.</summary>
        public Dictionary<string, string> Existing { get; } = new(StringComparer.OrdinalIgnoreCase);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method.Method, path, body));
            if (request.Method == HttpMethod.Put)
            {
                ApiVersionsOfPuts.Add(request.RequestUri.Query);
                // What Azure adds to the body: the blob endpoint of a storage account, the principal of a system identity.
                var created = JsonNode.Parse(body!)!.AsObject();
                created["properties"] ??= new JsonObject();
                created["properties"]!["provisioningState"] = "Succeeded";
                if (path.Contains("/storageAccounts/", StringComparison.Ordinal) && !path.Contains("/blobServices/", StringComparison.Ordinal))
                    created["properties"]!["primaryEndpoints"] = new JsonObject { ["blob"] = $"https://{path.Split('/')[^1]}.blob.core.windows.net/" };
                if (created["identity"] is JsonObject identity)
                    identity["principalId"] = "principal-1";
                Existing[path] = created.ToJsonString();
                return Json(HttpStatusCode.OK, Existing[path]);
            }

            if (Existing.TryGetValue(path, out var stored))
                return Json(HttpStatusCode.OK, stored);
            // Not there at the first read (so it gets connected), there afterwards.
            if (path.EndsWith("/connectedClusters/arc-demo", StringComparison.Ordinal) && clusterReads++ > 0)
                return Json(HttpStatusCode.OK, """{"location":"westeurope","properties":{"oidcIssuerProfile":{"issuerUrl":"https://issuer.example/t/c/"}}}""");
            if (path.EndsWith("/providers/Microsoft.IoTOperations", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """{"resourceTypes":[{"resourceType":"instances","locations":["West Europe","North Europe"]}]}""");
            if (path.EndsWith("/instances/aio-demo", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """
                    {"extendedLocation":{"type":"CustomLocation","name":"/subscriptions/x/custom/cl"},
                     "properties":{"adrNamespaceRef":{"resourceId":"/subscriptions/x/resourceGroups/rg/providers/Microsoft.DeviceRegistry/namespaces/ns-demo"}}}
                    """);
            if (path.EndsWith("/namespaces/ns-demo", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """{"location":"northeurope"}""");
            return Json(HttpStatusCode.NotFound, """{"error":{"code":"ResourceNotFound","message":"Not found"}}""");
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
            new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private sealed class Tokens : ITokenProvider
    {
        public ValueTask<AccessToken> GetTokenAsync(string resource, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new AccessToken("tok", DateTimeOffset.UtcNow.AddHours(1)));
    }
}
