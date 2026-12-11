using System.Diagnostics;
using AzureIoTShipyard.Desktop.Core;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AzureIoTShipyard.Desktop.Tests;

public sealed class DesktopServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "shipyard-tests-" + Guid.NewGuid().ToString("N"));
    private string Config => Path.Combine(_root, "config");
    private string Procedures => Path.Combine(_root, "procedures");
    private string Implementation => Path.Combine(Procedures, "test", "powershell");
    public DesktopServiceTests()
    {
        Directory.CreateDirectory(Implementation);
        File.WriteAllText(Path.Combine(Implementation, "procedure.ps1"), "Write-Output 'ok'");
    }
    private DesktopService Service() => new(Config, Procedures);
    private ProcedureManifest Manifest(List<ProcedureStep>? steps = null, List<ProcedureParameter>? parameters = null) => new()
    {
        Id = "test", Name = "Test", Description = "Test", Technology = "powershell",
        ManifestPath = Path.Combine(Implementation, "procedure.json"),
        Steps = steps ?? [Step("first")], Parameters = parameters ?? []
    };
    private static ProcedureStep Step(string id, List<string>? dependencies = null, List<string>? parameters = null, List<string>? arguments = null, string script = "procedure.ps1") => new()
    {
        Id = id, Name = id, Description = id, Script = script, DependsOn = dependencies ?? [], Parameters = parameters ?? [], Arguments = arguments ?? []
    };
    private static ProcedureParameter Param(string id, bool secret = false, ParameterCondition? when = null, string? defaultValue = null, List<string>? choices = null) => new()
    {
        Id = id, Label = id, EnvironmentVariable = "TEST_" + id.ToUpperInvariant(), Secret = secret, When = when, Default = defaultValue, Choices = choices ?? []
    };

    [Theory]
    [InlineData("/subscriptions/s/resourceGroups/demo-hub-rg/providers/Microsoft.Devices/IotHubs/h", "demo-hub-rg")]
    [InlineData("/subscriptions/s/resourcegroups/Edge-RG", "Edge-RG")]
    [InlineData("device-01", "")]
    public void SavedResourceDerivesItsResourceGroupFromTheArmId(string value, string expected)
        => Assert.Equal(expected, new SavedResource("k", "azureIotHub", "l", value, "", DateTimeOffset.UtcNow).ResourceGroup);

    [Fact]
    public void ProjectContextIsSharedByProceduresAndOverridesValuesSavedEarlier()
    {
        ProcedureParameter Real(string id, string env) => new() { Id = id, Label = id, EnvironmentVariable = env };
        var manifest = Manifest(parameters: [Real("tenantId", "SHIPYARD_TENANT_ID"), Real("subscriptionId", "SHIPYARD_SUBSCRIPTION_ID"),
            Real("environment", "SHIPYARD_ENVIRONMENT"), Real("environmentKey", "SHIPYARD_ENVIRONMENT_KEY")]);
        var service = Service();
        Assert.Equal(new ProjectContext(), service.ProjectContext);

        // Values saved by a procedure earlier end up in the shared variables too: the project context must win over them.
        service.SaveValues(manifest, new Dictionary<string, string> { ["tenantId"] = "old-tenant", ["subscriptionId"] = "old-sub", ["environment"] = "dev" });
        service.SetProjectContext(new ProjectContext("new-tenant", "new-sub", "custom", "lab"));
        var loaded = service.LoadValues(manifest);
        Assert.Equal("new-tenant", loaded["tenantId"]);
        Assert.Equal("new-sub", loaded["subscriptionId"]);
        Assert.Equal("custom", loaded["environment"]);
        Assert.Equal("lab", loaded["environmentKey"]);
        Assert.Equal(new ProjectContext("new-tenant", "new-sub", "custom", "lab"), service.ProjectContext);

        // Display names are kept with their id and dropped without it; they never reach the shared variables.
        service.SetProjectContext(new ProjectContext("t", "s", "dev", "", "Contoso", "Visual Studio"));
        Assert.Equal(new ProjectContext("t", "s", "dev", "", "Contoso", "Visual Studio"), service.ProjectContext);
        service.SetProjectContext(new ProjectContext("t", "", "dev", "", "Contoso", "Visual Studio"));
        Assert.Equal("Contoso", service.ProjectContext.TenantName);
        Assert.Equal("", service.ProjectContext.SubscriptionName);
        Assert.False(service.LoadValues(manifest).ContainsKey("tenantName"));

        // The key only exists with a custom environment; empty values remove the entries.
        service.SetProjectContext(new ProjectContext("new-tenant", "new-sub", "prod", "stale-key"));
        Assert.Equal("", service.ProjectContext.EnvironmentKey);
        service.SetProjectContext(new ProjectContext());
        Assert.Equal(new ProjectContext(), service.ProjectContext);
        Assert.False(service.LoadValues(manifest).ContainsKey("tenantId"));
    }

    [Fact]
    public void ShellLayoutIsPersistedPerUserKeepsTheLastProjectAndIsClamped()
    {
        var service = Service();
        Assert.Equal(ShellLayout.Default, service.Layout);
        service.CreateProject("second");
        service.SaveLayout(new ShellLayout(SidebarCollapsed: true, LogHeight: 300, LogCollapsed: true));

        // A new instance (an app restart) restores both the layout and the last selected project.
        var restarted = Service();
        Assert.Equal("second", restarted.CurrentProject.Name);
        Assert.Equal(new ShellLayout(true, 300, true), restarted.Layout);

        // Values outside the limits are clamped, so an edited file or a bad drag never yields an unusable window.
        restarted.SaveLayout(new ShellLayout(false, 99999, false));
        Assert.Equal(ShellLayout.MaxLogHeight, Service().Layout.LogHeight);
        restarted.SaveLayout(new ShellLayout(false, -5, false));
        Assert.Equal(ShellLayout.MinLogHeight, Service().Layout.LogHeight);

        // Changing project must not drop the layout.
        restarted.SelectProject("default");
        Assert.Equal(ShellLayout.MinLogHeight, Service().Layout.LogHeight);
    }

    [Fact]
    public void CorruptStateFileFallsBackToDefaultLayoutAndProject()
    {
        Service(); // creates the configuration root
        File.WriteAllText(Path.Combine(Config, "desktop-state.json"), "{ not json");
        var service = Service();
        Assert.Equal(ShellLayout.Default, service.Layout);
        Assert.Equal("default", service.CurrentProject.Name);
    }

    [Fact]
    public void ProjectRegionIsTheDefaultAndProceduresMayOverrideItWithoutChangingIt()
    {
        var service = Service();
        var manifest = Manifest(parameters: [Param("region")]);
        Assert.Equal("", service.ProjectRegion);
        service.SetProjectRegion("westeurope");
        Assert.Equal("westeurope", service.LoadValues(manifest)["region"]);

        // Override saved by a procedure: the project default is untouched.
        service.SaveValues(manifest, new Dictionary<string, string> { ["region"] = "uksouth" });
        Assert.Equal("uksouth", service.LoadValues(manifest)["region"]);
        Assert.Equal("westeurope", service.ProjectRegion);

        // An empty value removes the override and the procedure inherits again.
        service.SaveValues(manifest, new Dictionary<string, string> { ["region"] = "" });
        Assert.Equal("westeurope", service.LoadValues(manifest)["region"]);

        // A project without region is allowed.
        service.SetProjectRegion("");
        Assert.Equal("", service.ProjectRegion);
    }

    [Fact]
    public void ProjectsHaveIsolatedStoresAndRememberLastSelection()
    {
        var service = Service();
        Assert.Equal("default", service.CurrentProject.Name);
        var manifest = Manifest(parameters: [Param("name"), Param("password", true)]);
        service.SaveValues(manifest, new Dictionary<string, string> { ["name"] = "one", ["password"] = "VERY-SECRET" });
        var defaultPath = service.CurrentProject.Path;
        Assert.DoesNotContain("VERY-SECRET", File.ReadAllText(Path.Combine(defaultPath, "settings.json")));
        service.CreateProject("second-project");
        Assert.Empty(service.LoadValues(manifest));
        service.SaveValues(manifest, new Dictionary<string, string> { ["name"] = "two" });
        var restored = Service();
        Assert.Equal("second-project", restored.CurrentProject.Name);
        Assert.Equal("two", restored.LoadValues(manifest)["name"]);
        restored.SelectProject("DEFAULT");
        Assert.Equal("one", restored.LoadValues(manifest)["name"]);
        Assert.Equal("default", Service().CurrentProject.Name);
        Assert.Equal(2, restored.Projects.Count);
        foreach (var dir in new[] { "config", "logs", "scripts", "certificates", "resources/iot-hubs", "resources/dps", "resources/aio-instances", "resources/adr-namespaces" })
            Assert.True(Directory.Exists(Path.Combine(defaultPath, dir)));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("C:\\outside")]
    [InlineData("/tmp")]
    [InlineData("")]
    [InlineData(" with-space")]
    [InlineData("CON")]
    [InlineData("project.")]
    public void ProjectNamesPreventTraversalAndWindowsReservedNames(string name)
    {
        var service = Service();
        Assert.Throws<ArgumentException>(() => service.CreateProject(name));
        Assert.Throws<ArgumentException>(() => service.SelectProject(name));
        Assert.Single(service.Projects);
        Assert.Equal("default", service.CurrentProject.Name);
    }

    [Fact]
    public void StateCannotSelectAnExternalPath()
    {
        _ = Service();
        File.WriteAllText(Path.Combine(Config, "desktop-state.json"), "{\"LastProject\":\"../escape\"}");
        // An invalid preference never selects an external path: it falls back to the default project.
        Assert.Equal("default", Service().CurrentProject.Name);
    }

    [Fact]
    public void DuplicateAndUnknownProjectAreErrorsCorruptStateFallsBack()
    {
        var service = Service();
        Assert.Throws<ArgumentException>(() => service.CreateProject("DEFAULT"));
        Assert.Throws<DirectoryNotFoundException>(() => service.SelectProject("missing"));
        File.WriteAllText(Path.Combine(Config, "desktop-state.json"), "invalid-json");
        Assert.Equal("default", Service().CurrentProject.Name);
    }

    [Fact]
    public void DfsExpandsDependenciesBeforeConsumersAndDeduplicates()
    {
        var manifest = Manifest([Step("a"), Step("b", ["a"]), Step("c", ["a", "b"])]);
        Assert.Equal(new[] { "a", "b", "c" }, Service().ExpandSteps(manifest, ["C", "b", "a"]).Select(s => s.Id));
    }

    [Fact]
    public void DfsRejectsCyclesUnknownIdsDuplicateIdsAndTraversalScripts()
    {
        var service = Service();
        Assert.Throws<InvalidDataException>(() => service.ExpandSteps(Manifest([Step("a", ["b"]), Step("b", ["a"])]), ["a"]));
        Assert.Throws<InvalidDataException>(() => service.ExpandSteps(Manifest([Step("a", ["missing"])]), ["a"]));
        Assert.Throws<ArgumentException>(() => service.ExpandSteps(Manifest(), ["missing"]));
        Assert.Throws<InvalidDataException>(() => service.ExpandSteps(Manifest([Step("a"), Step("A")]), ["a"]));
        Assert.Throws<InvalidDataException>(() => service.ExpandSteps(Manifest([Step("a", parameters: ["unknown"])]), ["a"]));
        File.WriteAllText(Path.Combine(Procedures, "outside.ps1"), "exit 0");
        Assert.Throws<InvalidDataException>(() => service.ExpandSteps(Manifest([Step("a", script: "../../outside.ps1")]), ["a"]));
    }

    [Fact]
    public void ParametersSharingAnEnvironmentVariableAreRejected()
    {
        // ApplyEnvironment azzera la variabile prima di ogni parametro: con due parametri sulla stessa variabile
        // il secondo cancellerebbe il valore del primo e lo step fallirebbe con "parametro mancante".
        ProcedureParameter OnVariable(string id) => new() { Id = id, Label = id, EnvironmentVariable = "SHIPYARD_SHARED" };
        var service = Service();
        var ex = Assert.Throws<InvalidDataException>(() => service.ExpandSteps(
            Manifest([Step("a", parameters: ["one"])], [OnVariable("one"), OnVariable("two")]), ["a"]));
        Assert.Contains("SHIPYARD_SHARED", ex.Message);
    }

    [Fact]
    public async Task ConditionsAndDefaultsValidateOnlyApplicableParameters()
    {
        var service = Service();
        // Deliberately declare the conditional field before its controlling default.
        var manifest = Manifest([Step("first", parameters: ["secret", "mode"])],
            [Param("secret", true, new ParameterCondition { Parameter = "mode", Value = "yes" }), Param("mode", defaultValue: "no", choices: ["yes", "no"])]);
        var logs = new List<string>();
        Assert.Equal(0, await service.ExecuteAsync(manifest, manifest.Steps, new Dictionary<string, string>(), true, logs.Add, default));
        Assert.Contains(logs, s => s.StartsWith("DRY-RUN"));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ExecuteAsync(manifest, manifest.Steps, new Dictionary<string, string> { ["mode"] = "yes" }, true, logs.Add, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ExecuteAsync(manifest, manifest.Steps, new Dictionary<string, string> { ["mode"] = "invalid" }, true, logs.Add, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ExecuteAsync(manifest, manifest.Steps, new Dictionary<string, string> { ["unknown"] = "x" }, true, logs.Add, default));
    }

    [Fact]
    public void ExportOmitsSecretsQuotesLiteralsAndChecksEveryStep()
    {
        var service = Service();
        var manifest = Manifest([Step("a", parameters: ["text", "secret"], arguments: ["-Action", "value with spaces"]), Step("b", ["a"])], [Param("text"), Param("secret", true)]);
        var path = service.ExportManualScript(manifest, [manifest.Steps[1]], new Dictionary<string, string> { ["text"] = "O'Brien $env:FAKE; $(exit 9)", ["secret"] = "NEVER-WRITE-THIS" });
        var script = File.ReadAllText(path);
        Assert.StartsWith(Path.Combine(service.CurrentProject.Path, "scripts"), path);
        Assert.DoesNotContain("NEVER-WRITE-THIS", script);
        Assert.Contains("Read-Host 'Secret: secret' -AsSecureString", script);
        Assert.Contains("'O''Brien $env:FAKE; $(exit 9)'", script);
        Assert.Contains("'value with spaces'", script);
        Assert.Contains(ConfigurationStore.EnvironmentVariable, script);
        Assert.Contains(service.CurrentProject.Path, script);
        Assert.Equal(2, script.Split("if ($LASTEXITCODE -ne 0)").Length - 1);
        Assert.Contains("ZeroFreeBSTR", script);
        Assert.Contains("$previousEnvironment", script);
        // Required secrets may be absent at export time.
        _ = service.ExportManualScript(manifest, manifest.Steps, new Dictionary<string, string> { ["text"] = "safe" });
    }

    [Fact]
    public async Task ExecuteUsesArgumentsProjectEnvironmentRedactsLiveLogsAndFailsFast()
    {
        File.WriteAllText(Path.Combine(Implementation, "procedure.ps1"), "param([string]$Action)\nWrite-Output ('argument=' + $Action)\nWrite-Output ('root=' + $env:AZURE_IOT_SHIPYARD_CONFIG_PATH)\nWrite-Output ('secret=' + $env:TEST_SECRET)\nWrite-Output ('inactive=' + $env:TEST_INACTIVE)\n[Console]::Error.WriteLine('error=' + $env:TEST_SECRET)\nexit 23\n");
        File.WriteAllText(Path.Combine(Implementation, "second.ps1"), "Write-Output 'SHOULD-NOT-RUN'");
        var service = Service();
        var manifest = Manifest([Step("a", parameters: ["secret", "mode", "inactive"], arguments: ["-Action", "literal space; $()"]), Step("b", ["a"], script: "second.ps1")],
            [Param("secret", true), Param("mode", defaultValue: "no"), Param("inactive", when: new() { Parameter = "mode", Value = "yes" })]);
        var lines = new List<string>();
        var old = Environment.GetEnvironmentVariable("TEST_INACTIVE");
        Environment.SetEnvironmentVariable("TEST_INACTIVE", "inherited-value");
        try
        {
            var result = await service.ExecuteAsync(manifest, [manifest.Steps[1]], new Dictionary<string, string> { ["secret"] = "SUPER-PRIVATE", ["inactive"] = "not-applicable" }, false, lines.Add, default);
            Assert.Equal(23, result);
            Assert.Contains("argument=literal space; $()", lines);
            Assert.Contains("root=" + service.CurrentProject.Path, lines);
            Assert.Contains("inactive=", lines);
            Assert.Contains("secret=[REDACTED]", lines);
            Assert.Contains("error=[REDACTED]", lines);
            Assert.DoesNotContain(lines, l => l.Contains("SHOULD-NOT-RUN") || l.Contains("SUPER-PRIVATE") || l.Contains("inherited-value"));
            Assert.DoesNotContain("SUPER-PRIVATE", string.Join("", Directory.EnumerateFiles(Path.Combine(service.CurrentProject.Path, "logs")).Select(File.ReadAllText)));
        }
        finally { Environment.SetEnvironmentVariable("TEST_INACTIVE", old); }
    }

    [Fact]
    public async Task ResourceMarkersFromScriptsAreRegisteredInTheProjectInventory()
    {
        // One valid marker (resource group), one unknown kind and one malformed line: only the first reaches the inventory.
        File.WriteAllText(Path.Combine(Implementation, "procedure.ps1"),
            "Write-Output '__AZURE_IOT_SHIPYARD_RESOURCE__{\"kind\":\"azureResourceGroup\",\"label\":\"demo-hub-rg\",\"value\":\"demo-hub-rg\",\"details\":\"uksouth\"}'\n" +
            "Write-Output '__AZURE_IOT_SHIPYARD_RESOURCE__{\"kind\":\"../escape\",\"value\":\"x\"}'\n" +
            "Write-Output '__AZURE_IOT_SHIPYARD_RESOURCE__not-json'\n" +
            "Write-Output '__AZURE_IOT_SHIPYARD_RESOURCE__{\"kind\":\"azureIotHub\",\"label\":\"hub\",\"value\":\"demo-hub\",\"details\":\"edge-rg \\u00b7 Microsoft.Devices/IotHubs \\u00b7 uksouth\"}'\n");
        var service = Service();
        var manifest = Manifest();
        var lines = new List<string>();
        Assert.Equal(0, await service.ExecuteAsync(manifest, manifest.Steps, new Dictionary<string, string>(), false, lines.Add, default));

        var saved = new ResourceInventoryStore(Config).Load(service.CurrentProject);
        Assert.Equal(2, saved.Count);
        var hub = saved.Single(r => r.Kind == "azureiothub");
        Assert.Equal("edge-rg", hub.ResourceGroup); // escaped non-ASCII separator decodes correctly
        Assert.Equal("uksouth", hub.Region);
        var group = saved.Single(r => r.Kind == "azureresourcegroup");
        Assert.Equal("demo-hub-rg", group.Value);
        Assert.Equal("demo-hub-rg", group.ResourceGroup);
        Assert.Equal("uksouth", group.Region);
        Assert.Contains(lines, l => l.StartsWith("Risorsa registrata nel progetto"));
        Assert.DoesNotContain(lines, l => l.Contains("__AZURE_IOT_SHIPYARD_RESOURCE__"));
    }

    [Fact]
    public void SavedResourceDerivesResourceGroupAndRegionFromBrowseDetails()
    {
        var hub = new SavedResource("k", "azureIotHub", "hub", "demo-hub", "edge-rg · Microsoft.Devices/IotHubs · uksouth", DateTimeOffset.UtcNow);
        Assert.Equal("edge-rg", hub.ResourceGroup);
        Assert.Equal("uksouth", hub.Region);
        var none = new SavedResource("k", "azureIotHub", "hub", "demo-hub", "", DateTimeOffset.UtcNow);
        Assert.Equal("", none.ResourceGroup);
        Assert.Equal("", none.Region);
    }

    [Fact]
    public async Task ExportedScriptExecutesSameArgumentsAndReturnsFirstFailure()
    {
        File.WriteAllText(Path.Combine(Implementation, "procedure.ps1"), "param([string]$Action)\nWrite-Output ('value=' + $env:TEST_TEXT + ':' + $Action)\nWrite-Output $env:AZURE_IOT_SHIPYARD_CONFIG_PATH\nexit 12");
        var service = Service();
        var manifest = Manifest([Step("a", parameters: ["text"], arguments: ["-Action", "a b"]), Step("b", ["a"])], [Param("text")]);
        var path = service.ExportManualScript(manifest, manifest.Steps, new Dictionary<string, string> { ["text"] = "O'Brien" });
        var info = new ProcessStartInfo(PowerShell()) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", path }) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(12, process.ExitCode);
        var output = await stdout;
        _ = await stderr;
        Assert.Contains("value=O'Brien:a b", output);
        Assert.Contains(service.CurrentProject.Path, output);
        Assert.Equal(1, output.Split("value=").Length - 1);
    }

    [Fact]
    public async Task CancellationKillsTreeAndRetainsLiveLog()
    {
        File.WriteAllText(Path.Combine(Implementation, "procedure.ps1"), "$child = Start-Process -FilePath (Get-Process -Id $PID).Path -ArgumentList '-NoProfile','-Command','Start-Sleep -Seconds 120' -PassThru\nWrite-Output ('CHILD:' + $child.Id)\nStart-Sleep -Seconds 120\n");
        var service = Service();
        var manifest = Manifest();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        int childPid = 0;
        var lines = new List<string>();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ExecuteAsync(manifest, manifest.Steps, new Dictionary<string, string>(), false, line =>
        {
            lines.Add(line);
            if (line.StartsWith("CHILD:")) { childPid = int.Parse(line[6..]); cts.Cancel(); }
        }, cts.Token));
        Assert.NotEqual(0, childPid);
        Assert.Contains(lines, l => l.Contains("cancellata"));
        try { using var child = Process.GetProcessById(childPid); Assert.True(child.HasExited); }
        catch (ArgumentException) { /* Process no longer exists. */ }
    }

    [Fact]
    public async Task CertificateBrowseIncludesAllConsoleExtensionsAndIsProjectLocal()
    {
        var service = Service();
        var root = Path.Combine(service.CurrentProject.Path, "certificates", "nested");
        Directory.CreateDirectory(root);
        foreach (var extension in new[] { ".cer", ".crt", ".pem", ".pfx", ".p12", ".key", ".txt" }) File.WriteAllText(Path.Combine(root, "sample" + extension), "test");
        Assert.Equal(5, (await service.BrowseAsync("configurationCertificate", new Dictionary<string, string>(), _ => { }, default)).Count);
        service.CreateProject("other");
        Assert.Empty(await service.BrowseAsync("configurationCertificate", new Dictionary<string, string>(), _ => { }, default));
    }

    private void WriteBrowseScript() // Fixture implementing the exact console JSON protocol.
    {
        var root = Path.Combine(Procedures, "_shared", "powershell");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "Azure.Browse.ps1"), """
param([string]$Operation, [string]$TenantId, [string]$SubscriptionId, [string]$ResourceType)
Write-Output 'DEVICE AUTH: TEST-CODE'
$result = switch ($Operation) {
 'EnsureLogin' { @(@{ accountName='test-account' }) }
 'Tenants' { @(@{ tenantId='tenant-id'; displayName='Tenant'; defaultDomain='example.test' }) }
 'Subscriptions' { if ($TenantId -ne 'tenant-id') { exit 40 }; @(@{ id='subscription-id'; name='Subscription'; state='Enabled' }) }
 'ResourceGroups' { if ($SubscriptionId -ne 'subscription-id') { exit 41 }; @(@{ name='rg'; location='centralus' }) }
 'Locations' { @(@{ name='centralus'; displayName='Central US'; regionalDisplayName='US' }, @{ name='westeurope'; displayName='West Europe' }) }
 'Resources' {
   if ($SubscriptionId -ne 'subscription-id' -or -not $ResourceType) { exit 42 }
   @(@{ name='resource'; id="/subscriptions/subscription-id/resourceGroups/rg/providers/$ResourceType/resource" }, @{ name='adr-resource'; id="/subscriptions/subscription-id/resourceGroups/adr-rg/providers/$ResourceType/adr-resource" })
 }
 default { exit 43 }
}
$json = ConvertTo-Json -InputObject @($result) -Compress
Write-Output "__AZURE_IOT_SHIPYARD_JSON__$json"
""");
    }

    [Theory]
    [InlineData("azureTenant", "tenant-id")]
    [InlineData("azureSubscription", "subscription-id")]
    [InlineData("azureResourceGroup", "rg")]
    [InlineData("azureLocation", "centralus")]
    [InlineData("azureAdrIotHubPreviewLocation", "centralus")]
    [InlineData("azureIotHub", "resource")]
    [InlineData("azureDps", "resource")]
    [InlineData("azureManagedIdentity", "resource")]
    [InlineData("azureAioInstance", "resource")]
    [InlineData("azureAdrNamespace", "resource")]
    [InlineData("azureAdrNamespaceId", "/subscriptions/subscription-id/resourceGroups/adr-rg/providers/Microsoft.DeviceRegistry/namespaces/adr-resource")]
    [InlineData("azureAdrSchemaRegistry", "adr-resource")]
    public async Task EveryArmBrowseSourceHonorsConsoleContract(string source, string expected)
    {
        WriteBrowseScript();
        var service = Service();
        var lines = new List<string>();
        var choices = await service.BrowseAsync(source, new Dictionary<string, string> { ["tenantId"] = "tenant-id", ["subscriptionId"] = "subscription-id", ["resourceGroup"] = "rg", ["adrResourceGroup"] = "adr-rg" }, lines.Add, default);
        Assert.Contains(choices, c => c.Value == expected);
        if (source != "azureLocation") Assert.Single(choices);
        Assert.Contains(lines, l => l.Contains("DEVICE AUTH"));
        Assert.DoesNotContain(lines, l => l.Contains("__AZURE_IOT_SHIPYARD_JSON__"));
    }

    [Fact]
    public async Task DpsEnrollmentUsesAzCliAndLogsDeviceAuthentication()
    {
        // Copy this executable test assembly and apphost to a private PATH directory as az.
        var binaryRoot = Path.GetDirectoryName(typeof(Program).Assembly.Location)!;
        var bin = Path.Combine(_root, "fake-cli");
        Directory.CreateDirectory(bin);
        foreach (var file in Directory.EnumerateFiles(binaryRoot)) File.Copy(file, Path.Combine(bin, Path.GetFileName(file)));
        var executable = Path.Combine(binaryRoot, "AzureIoTShipyard.Desktop.Tests" + (OperatingSystem.IsWindows() ? ".exe" : ""));
        var az = Path.Combine(bin, OperatingSystem.IsWindows() ? "az.exe" : "az");
        File.Copy(executable, az);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(az, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + oldPath);
        try
        {
            var lines = new List<string>();
            var choices = await Service().BrowseAsync("azureDpsEnrollmentGroup", new Dictionary<string, string> { ["tenantId"] = "tenant-id", ["subscriptionId"] = "subscription-id", ["resourceGroup"] = "rg", ["dpsName"] = "dps" }, lines.Add, default);
            Assert.Equal(new[] { "group-a", "group-b" }, choices.Select(c => c.Value));
            Assert.All(choices, c => Assert.Equal("dps", c.Details));
            Assert.Contains(lines, l => l.Contains("DEVICE AUTH"));
        }
        finally { Environment.SetEnvironmentVariable("PATH", oldPath); }
    }

    [Fact]
    public async Task BrowseRejectsUnknownSourceAndMissingPrerequisitesAndSupportsCancellation()
    {
        var service = Service();
        await Assert.ThrowsAsync<InvalidDataException>(() => service.BrowseAsync("unsupported", new Dictionary<string, string>(), _ => { }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.BrowseAsync("azureSubscription", new Dictionary<string, string>(), _ => { }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.BrowseAsync("azureDpsEnrollmentGroup", new Dictionary<string, string> { ["subscriptionId"] = "s" }, _ => { }, default));
        using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.BrowseAsync("configurationCertificate", new Dictionary<string, string>(), _ => { }, cts.Token));
    }

    [Fact]
    public async Task InFlightBrowseCancellationKillsItsProcess()
    {
        WriteBrowseScript();
        File.WriteAllText(Path.Combine(Procedures, "_shared", "powershell", "Azure.Browse.ps1"), "param([string]$Operation)\nWrite-Output 'READY-FOR-CANCEL'\nStart-Sleep -Seconds 120");
        var service = Service();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        bool started = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.BrowseAsync("azureTenant", new Dictionary<string, string>(), line => { if (line == "READY-FOR-CANCEL") { started = true; cts.Cancel(); } }, cts.Token));
        Assert.True(started);
    }

    [Fact]
    public void ActualReadOnlyCatalogLoadsAndEveryDependencyGraphValidates()
    {
        string? repository = AppContext.BaseDirectory;
        while (repository is not null && !File.Exists(Path.Combine(repository, "procedures", "azure-iot-hub", "powershell", "procedure.json")))
            repository = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(repository));
        Assert.NotNull(repository);
        var service = new DesktopService(Config, Path.Combine(repository!, "procedures"));
        Assert.NotEmpty(service.Procedures);
        foreach (var procedure in service.Procedures)
        {
            var expanded = service.ExpandSteps(procedure, procedure.Steps.Select(s => s.Id));
            Assert.Equal(procedure.Steps.Count, expanded.Count);
        }
        var supported = new HashSet<string>(new[] { "azureTenant", "azureSubscription", "azureResourceGroup", "azureLocation", "azureAdrIotHubPreviewLocation", "azureVmSize", "azureVmImage", "wslDistribution", "azureIotHub", "azureDps", "azureDpsEnrollmentGroup", "azureManagedIdentity", "azureAioInstance", "azureAdrNamespace", "azureAdrNamespaceId", "azureAdrSchemaRegistry", "configurationCertificate" }, StringComparer.OrdinalIgnoreCase);
        Assert.All(service.Procedures.SelectMany(p => p.Parameters).Where(p => p.Browse is not null), p => Assert.Contains(p.Browse!, supported));
    }

    [Fact]
    public async Task ExecutionKeepsProjectSnapshotWhenUiSelectsAnotherProject()
    {
        File.WriteAllText(Path.Combine(Implementation, "procedure.ps1"), "Write-Output $env:AZURE_IOT_SHIPYARD_CONFIG_PATH");
        var service = Service();
        var original = service.CurrentProject;
        var manifest = Manifest([Step("a"), Step("b", ["a"])]);
        var lines = new List<string>();
        bool selected = false;
        var result = await service.ExecuteAsync(manifest, manifest.Steps, new Dictionary<string, string>(), false, line =>
        {
            lines.Add(line);
            if (!selected && line.StartsWith("Step a:")) { selected = true; service.CreateProject("new-selection"); }
        }, default);
        Assert.Equal(0, result);
        Assert.Equal("new-selection", service.CurrentProject.Name);
        Assert.Equal(2, lines.Count(l => l == original.Path));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(service.CurrentProject.Path, "logs")));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(original.Path, "logs")));
    }

    [Fact]
    public void StoreSharesEnvironmentValuesAcrossProceduresButNotProjects()
    {
        var service = Service();
        var first = Manifest(parameters: [Param("shared")]);
        var second = new ProcedureManifest
        {
            Id = "second", Name = "second", Description = "second", Technology = "powershell", ManifestPath = first.ManifestPath,
            Steps = [Step("a")], Parameters = [new ProcedureParameter { Id = "differentId", Label = "different", EnvironmentVariable = "TEST_SHARED" }]
        };
        service.SaveValues(first, new Dictionary<string, string> { ["shared"] = "shared-value" });
        Assert.Equal("shared-value", service.LoadValues(second)["differentId"]);
        service.CreateProject("isolated");
        Assert.Empty(service.LoadValues(second));
    }

    private static string PowerShell()
    {
        var directories = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator);
        foreach (var name in OperatingSystem.IsWindows() ? new[] { "pwsh.exe", "powershell.exe" } : new[] { "pwsh" })
            foreach (var dir in directories) if (File.Exists(Path.Combine(dir, name))) return Path.Combine(dir, name);
        return OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe") : "pwsh";
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
