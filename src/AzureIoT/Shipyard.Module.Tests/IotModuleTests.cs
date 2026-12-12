using System.Net;
using DotNetAzureHarness.Operations;
using DotNetAzureHarness.RestCore.Arm;
using DotNetAzureHarness.RestCore.Auth;
using DotNetAzureHarness.RestCore.Http;
using Shipyard.Scenarios;

namespace Shipyard.Module.Tests;

public sealed class IotModuleTests : IDisposable
{
    private const string Sub = "11111111-2222-3333-4444-555555555555";
    private readonly string root = Path.Combine(Path.GetTempPath(), "shipyard-module-tests", Guid.NewGuid().ToString("N"));
    private readonly List<string> log = [];
    private readonly NotFound azure = new();

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    private Task<string> Run(string operation, params (string Key, string Value)[] values)
    {
        var all = values.ToDictionary(v => v.Key, v => v.Value);
        all.TryAdd("iot.project", "demo");
        var rest = new RestClient(new HttpClient(azure), new RestClientOptions { MaxRetries = 0 });
        var tokens = new Tokens();
        var context = new OperationContext(new ArmClient(rest, tokens), tokens, Sub, all, log.Add);
        return new IotModule(root).Operations.Single(o => o.Id == operation).RunAsync(context, CancellationToken.None);
    }

    private static readonly (string, string)[] Complete =
    [
        ("iot.resourceGroup", "rg-demo"), ("iot.hubName", "hub-demo"), ("iot.dpsName", "dps-demo"), ("iot.adrNamespace", "adr-demo"),
        ("iot.issuingCa", "ica"), ("iot.certificatePolicy", "policy"),
    ];

    private string Folder => ScenarioSettings.Folder(root, "demo");

    [Fact]
    public void OffersEveryScenarioAndAsksBeforeTheDestructiveOnes()
    {
        var operations = new IotModule(root).Operations;

        Assert.All(ScenarioCatalog.All, s => Assert.Single(operations, o => o.Id == "iot." + s.Id.ToLowerInvariant()));
        Assert.All(ScenarioCatalog.All.Where(s => ScenarioRunner.IsDestructive(s.Id)), s => Assert.NotNull(operations.Single(o => o.Id == "iot." + s.Id.ToLowerInvariant()).Confirmation));
        Assert.NotNull(operations.Single(o => o.Id == "iot.s0").Confirmation);
        Assert.Equal(operations.Count, operations.Select(o => o.Id).Distinct().Count());
    }

    [Fact]
    public async Task SavingKeepsTheFieldsLeftEmpty()
    {
        Assert.Equal("Saved.", await Run("iot.settings.save", Complete));
        await Run("iot.settings.save", ("iot.hubName", "hub-other"), ("resourceGroup", "rg-of-a-network-operation"));

        var saved = ScenarioSettings.Load(Folder);
        Assert.Equal("hub-other", saved.HubName);
        Assert.Equal("rg-demo", saved.ResourceGroup);
        Assert.Equal(Sub, saved.SubscriptionId);
    }

    [Fact]
    public async Task RefusesAProjectOfAnotherSubscription()
    {
        await Run("iot.settings.save", Complete);
        (ScenarioSettings.Load(Folder) with { SubscriptionId = "99999999-2222-3333-4444-555555555555" }).Save(Folder);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Run("iot.s100"));
        Assert.Contains("another subscription", error.Message);
        Assert.Empty(azure.Paths);
    }

    [Fact]
    public async Task AFailedVerificationFailsTheOperationAndUsesTheCallersPipeline()
    {
        await Run("iot.settings.save", Complete);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Run("iot.s1"));

        Assert.Contains("verification", error.Message);
        Assert.Contains(azure.Paths, p => p.Contains("/IotHubs/hub-demo", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(log, l => l.StartsWith("FAIL", StringComparison.Ordinal));
    }

    private sealed class NotFound : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"error":{"code":"ResourceNotFound","message":"Not found"}}""") });
        }
    }

    private sealed class Tokens : ITokenProvider
    {
        public ValueTask<AccessToken> GetTokenAsync(string resource, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new AccessToken("tok", DateTimeOffset.UtcNow.AddHours(1)));
    }
}
