using DotNetAzureHarness.Operations;
using DotNetAzureHarness.RestCore.Arm;
using DotNetAzureHarness.RestCore.Auth;
using DotNetAzureHarness.RestCore.Http;
using Shipyard.Scenarios;

namespace Shipyard.Module.Tests;

public sealed class NamingAndClassicTests : IDisposable
{
    private const string Sub = "11111111-2222-3333-4444-555555555555";
    private readonly string root = Path.Combine(Path.GetTempPath(), "shipyard-naming-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    private Task<string> Run(IHarnessModule module, string operation, params (string Key, string Value)[] values)
    {
        var tokens = new Tokens();
        var context = new OperationContext(new ArmClient(new RestClient(), tokens), tokens, Sub, values.ToDictionary(v => v.Key, v => v.Value));
        return module.Operations.Single(o => o.Id == operation).RunAsync(context, CancellationToken.None);
    }

    [Fact]
    public async Task DefaultNamesFollowTheConventionOfTheOldApplication()
    {
        await Run(new IotModule(root), "iot.settings.suggest",
            ("iot.project", "demo"), ("naming.project", "Thing 26"), ("naming.environment", "dev"), ("iot.location", "uksouth"));

        var saved = ScenarioSettings.Load(ScenarioSettings.Folder(root, "demo"));
        Assert.Equal("thing26devuks", saved.ResourceGroup);
        Assert.Equal("thing26hubdevuks", saved.HubName);
        Assert.Equal("thing26cpdevuks", saved.CertificatePolicy);
    }

    [Fact]
    public async Task SuggestingKeepsTheNamesAlreadyThereAndUsesTheGivenConvention()
    {
        var folder = ScenarioSettings.Folder(root, "demo");
        new ScenarioSettings { SubscriptionId = Sub, HubName = "my-hub" }.Save(folder);

        await Run(new IotModule(root, new Upper()), "iot.settings.suggest", ("iot.project", "demo"), ("naming.project", "lab"));

        var saved = ScenarioSettings.Load(folder);
        Assert.Equal("my-hub", saved.HubName);
        Assert.Equal("DPSNAME-LAB", saved.DpsName);
    }

    [Fact]
    public async Task TheClassicPathNeedsOnlyHubAndDpsNamesAndALowercaseDevice()
    {
        var folder = ScenarioSettings.Folder(root, "classic");
        new ScenarioSettings { SubscriptionId = Sub, ResourceGroup = "rg", HubName = "hub" }.Save(folder);
        var module = new ClassicDpsModule(root);

        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(module, "classic.check", ("classic.project", "classic")));
        Assert.Equal("Incomplete settings: dpsName is missing", missing.Message);

        new ScenarioSettings { SubscriptionId = Sub, ResourceGroup = "rg", HubName = "hub", DpsName = "dps" }.Save(folder);
        var bad = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(module, "classic.device-create", ("classic.project", "classic"), ("classic.device", "Dev-01")));
        Assert.Contains("lowercase", bad.Message);
        Assert.NotNull(module.Operations.Single(o => o.Id == "classic.delete").Confirmation);
    }

    private sealed class Upper : INamingConvention
    {
        public string Suggest(NameRule rule, NameParts parts) => $"{rule.Kind}-{parts.Project}".ToUpperInvariant();
    }

    private sealed class Tokens : ITokenProvider
    {
        public ValueTask<AccessToken> GetTokenAsync(string resource, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new AccessToken("tok", DateTimeOffset.UtcNow.AddHours(1)));
    }
}
