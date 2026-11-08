using System.Diagnostics;
using System.Text.Json;
using AzureIoTShipyard.Desktop.Core;
using Xunit;

namespace AzureIoTShipyard.Desktop.Tests;

/// <summary>Exercises the real browse script with a local Az.Accounts fixture, never Azure.</summary>
public sealed class NetworkBrowseTests : IDisposable
{
    private const string Subscription = "11111111-2222-3333-4444-555555555555";
    private const string Vnet = "/subscriptions/" + Subscription + "/resourceGroups/rg/providers/Microsoft.Network/virtualNetworks/vnet";
    private const string Prefix = "__AZURE_IOT_SHIPYARD_JSON__";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "shipyard-network-" + Guid.NewGuid().ToString("N"));
    private string Procedures => Path.Combine(_root, "procedures");
    private string Script => Path.Combine(Procedures, "_shared", "powershell", "Azure.Browse.ps1");
    private string Modules => Path.Combine(_root, "modules");
    private string Pages => Path.Combine(_root, "pages.json");
    private string Requests => Path.Combine(_root, "requests.txt");

    public NetworkBrowseTests()
    {
        string? repository = AppContext.BaseDirectory;
        while (repository is not null && !File.Exists(Path.Combine(repository, "procedures", "_shared", "powershell", "Azure.Browse.ps1")))
            repository = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(repository));
        Assert.NotNull(repository);
        Directory.CreateDirectory(Path.GetDirectoryName(Script)!);
        File.Copy(Path.Combine(repository!, "procedures", "_shared", "powershell", "Azure.Browse.ps1"), Script);
        var module = Path.Combine(Modules, "Az.Accounts");
        Directory.CreateDirectory(module);
        File.WriteAllText(Path.Combine(module, "Az.Accounts.psm1"), """
            $script:page = 0
            function Update-AzConfig { param($LoginExperienceV2, $Scope, [switch]$Confirm) }
            function Get-AzContext { [pscustomobject]@{ Tenant = @{ Id = 'tenant' }; Subscription = @{ Id = 'subscription'; Name = 'Test' }; Account = @{ Id = 'fixture' } } }
            function Get-AzAccessToken { param($ResourceUrl, [switch]$AsSecureString) 'token' }
            function Set-AzContext { param($SubscriptionId, $TenantId) }
            function Invoke-AzRestMethod {
                param($Method, $Uri)
                if ($Method -ne 'GET') { throw 'Expected GET' }
                Add-Content -LiteralPath $env:SHIPYARD_TEST_REQUESTS -Value $Uri
                $responses = Get-Content -LiteralPath $env:SHIPYARD_TEST_PAGES -Raw | ConvertFrom-Json
                if ($script:page -ge $responses.Count) { throw 'Unexpected extra ARM request' }
                $response = $responses[$script:page]
                $script:page++
                return $response
            }
            Export-ModuleMember -Function *
            """);
    }

    private DesktopService Service() => new(Path.Combine(_root, "config"), Procedures);
    private static Dictionary<string, string> Values(string vnet = Vnet, string subscription = Subscription) => new()
    { ["subscriptionId"] = subscription, ["vnetId"] = vnet };
    private static object Subnet(string name) => new { name, id = Vnet + "/subnets/" + name, properties = new { addressPrefix = "10.0.0.0/24" } };
    private void Responses(params object[] responses) => File.WriteAllText(Pages, JsonSerializer.Serialize(responses));
    private static object Page(object[] records, string? next = null, int status = 200) => new
    { StatusCode = status, Content = JsonSerializer.Serialize(new { value = records, nextLink = next }) };

    [Theory]
    [InlineData("not-guid", Vnet)]
    [InlineData(Subscription, "/subscriptions/aaaaaaaa-2222-3333-4444-555555555555/resourceGroups/rg/providers/Microsoft.Network/virtualNetworks/vnet")]
    [InlineData(Subscription, Vnet + "/subnets/subnet")]
    [InlineData(Subscription, Vnet + "/../escape")]
    [InlineData(Subscription, Vnet + "?query=x")]
    [InlineData(Subscription, Vnet + "#fragment")]
    [InlineData(Subscription, Vnet + "%2fescape")]
    [InlineData(Subscription, Vnet + "\\escape")]
    [InlineData(Subscription, "https://management.azure.com" + Vnet)]
    [InlineData(Subscription, "/subscriptions/" + Subscription + "/resourceGroups/../providers/Microsoft.Network/virtualNetworks/vnet")]
    [InlineData(Subscription, "/subscriptions/" + Subscription + "/resourceGroups/rg/providers/Microsoft.Compute/virtualNetworks/vnet")]
    public async Task InvalidSubnetPrerequisitesAreRejectedBeforeLaunchingAzure(string subscription, string vnet)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Service().BrowseAsync("azureSubnet", Values(vnet, subscription), _ => { }, default));
        Assert.False(File.Exists(Requests));
        var result = await RunScript("Subnets", subscription, vnet);
        Assert.NotEqual(0, result.Code);
        Assert.DoesNotContain(Prefix, result.Output);
        Assert.False(File.Exists(Requests));
    }

    [Fact]
    public async Task MissingSubnetValuesAreRejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Service().BrowseAsync("azureSubnet", new Dictionary<string, string>(), _ => { }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => Service().BrowseAsync("azureSubnet", new Dictionary<string, string> { ["subscriptionId"] = Subscription }, _ => { }, default));
    }

    [Fact]
    public async Task SubnetBrowseUsesSelectedVnetAndReturnsDeduplicatedArmIdsAcrossPages()
    {
        Responses(Page([Subnet("zeta")], "https://management.azure.com" + Vnet + "/subnets?api-version=2024-05-01&$skiptoken=next"),
            Page([Subnet("alpha"), Subnet("zeta")]));
        var choices = await BrowseWithFixture("azureSubnet");
        Assert.Equal(new[] { Vnet + "/subnets/alpha", Vnet + "/subnets/zeta" }, choices.Select(c => c.Value));
        Assert.All(choices, c => Assert.Equal("10.0.0.0/24", c.Details));
        var requests = File.ReadAllLines(Requests);
        Assert.Equal(2, requests.Length);
        Assert.Equal("https://management.azure.com" + Vnet + "/subnets?api-version=2024-05-01", requests[0]);
    }

    [Theory]
    [InlineData("Tenants")]
    [InlineData("ResourceGroups")]
    [InlineData("Locations")]
    [InlineData("Resources")]
    public async Task ExistingArmListOperationsKeepDelimitedArrayProtocolAndFollowRelativeNextLinks(string operation)
    {
        Responses(Page([new { name = "one", id = "id-one" }], "/next?api-version=1"), Page([new { name = "two", id = "id-two" }]));
        var result = await RunScript(operation);
        Assert.Equal(0, result.Code);
        using var data = ParseResult(result.Output);
        Assert.Equal(2, data.RootElement.GetArrayLength());
        Assert.Equal("https://management.azure.com/next?api-version=1", File.ReadAllLines(Requests)[1]);
    }

    [Theory]
    [InlineData("https://evil.example/steal")]
    [InlineData("http://management.azure.com/next")]
    [InlineData("https://management.azure.com.evil.example/next")]
    [InlineData("https://user@management.azure.com/next")]
    [InlineData("https://management.azure.com:444/next")]
    [InlineData("https://management.azure.com/next#fragment")]
    [InlineData("//evil.example/steal")]
    [InlineData("https://management.azure.com\\evil.example/next")]
    [InlineData("next-relative")]
    public async Task UnsafeNextLinksFailWithoutSendingCredentialsOrPartialLists(string next)
    {
        Responses(Page([Subnet("first")], next));
        var result = await RunScript("Subnets");
        Assert.NotEqual(0, result.Code);
        Assert.DoesNotContain(Prefix, result.Output);
        Assert.Single(File.ReadAllLines(Requests));
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(500)]
    public async Task LaterHttpFailureDoesNotPublishFirstPage(int status)
    {
        Responses(Page([Subnet("first")], "/next"), Page([], status: status));
        var result = await RunScript("Subnets");
        Assert.NotEqual(0, result.Code);
        Assert.Contains("HTTP " + status, result.Error);
        Assert.DoesNotContain(Prefix, result.Output);
    }

    [Fact]
    public async Task BrowsePropagatesPaginationFailureInsteadOfReturningIncompleteChoices()
    {
        Responses(Page([Subnet("first")], "/next"), Page([], status: 500));
        await Assert.ThrowsAsync<InvalidOperationException>(() => BrowseWithFixture("azureSubnet"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"value\":null}")]
    [InlineData("{\"value\":{}}")]
    [InlineData("{\"value\":[],\"nextLink\":123}")]
    [InlineData("{bad")]
    public async Task MalformedCollectionsFailExplicitly(string content)
    {
        Responses(new { StatusCode = 200, Content = content });
        var result = await RunScript("Resources");
        Assert.NotEqual(0, result.Code);
        Assert.DoesNotContain(Prefix, result.Output);
    }

    [Fact]
    public async Task EmptyCollectionRemainsAnEmptyJsonArray()
    {
        Responses(Page([]));
        var result = await RunScript("Subnets");
        Assert.Equal(0, result.Code);
        using var data = ParseResult(result.Output);
        Assert.Equal(0, data.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task PaginationCyclesAreExplicitFailures()
    {
        var initial = "https://management.azure.com" + Vnet + "/subnets?api-version=2024-05-01";
        Responses(Page([Subnet("first")], initial));
        var result = await RunScript("Subnets");
        Assert.NotEqual(0, result.Code);
        Assert.DoesNotContain(Prefix, result.Output);
        Assert.Single(File.ReadAllLines(Requests));
    }

    [Fact]
    public async Task SubnetResponseCannotReferToAnotherVnet()
    {
        Responses(Page([new { name = "foreign", id = Vnet + "-other/subnets/foreign" }]));
        var result = await RunScript("Subnets");
        Assert.NotEqual(0, result.Code);
        Assert.DoesNotContain(Prefix, result.Output);
    }

    private Dictionary<string, string> FixtureEnvironment() => new()
    {
        ["PSModulePath"] = Modules + Path.PathSeparator + Environment.GetEnvironmentVariable("PSModulePath"),
        ["SHIPYARD_TEST_PAGES"] = Pages,
        ["SHIPYARD_TEST_REQUESTS"] = Requests
    };
    private async Task<IReadOnlyList<ResourceChoice>> BrowseWithFixture(string kind)
    {
        var env = FixtureEnvironment();
        var old = env.Keys.ToDictionary(k => k, Environment.GetEnvironmentVariable);
        foreach (var (key, value) in env) Environment.SetEnvironmentVariable(key, value);
        try { return await Service().BrowseAsync(kind, Values(), _ => { }, default); }
        finally { foreach (var (key, value) in old) Environment.SetEnvironmentVariable(key, value); }
    }
    private async Task<(int Code, string Output, string Error)> RunScript(string operation, string subscription = Subscription, string vnet = Vnet)
    {
        var info = new ProcessStartInfo(PowerShell()) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-File", Script, "-Operation", operation, "-SubscriptionId", subscription, "-VnetId", vnet }) info.ArgumentList.Add(arg);
        foreach (var (key, value) in FixtureEnvironment()) info.Environment[key] = value;
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { process.Kill(entireProcessTree: true); throw; }
        return (process.ExitCode, await stdout, await stderr);
    }
    private static JsonDocument ParseResult(string output) => JsonDocument.Parse(output.Split('\n').Single(l => l.StartsWith(Prefix, StringComparison.Ordinal))[Prefix.Length..].Trim());
    private static string PowerShell()
    {
        foreach (var name in OperatingSystem.IsWindows() ? new[] { "pwsh.exe", "powershell.exe" } : new[] { "pwsh" })
            foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
                if (File.Exists(Path.Combine(directory, name))) return Path.Combine(directory, name);
        return OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe") : "pwsh";
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
