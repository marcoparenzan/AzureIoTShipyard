using AzureIoTShipyard;
using AzureIoTShipyard.Desktop.Core;
using AzureIoTShipyard.Desktop.Components;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class WorkspaceTests : TestContext
{
    [Fact]
    public void DisplaysProjectAndSavesParameters()
    {
        var service = new FakeService();
        Services.AddSingleton<IDesktopService>(service); Services.AddSingleton<IResourceInventory>(new FakeInventory());
        var view = Procedures(RenderComponent<Workspace>());
        Assert.Contains("Test project", view.Markup);
        Assert.Contains("Test procedure", view.Markup);
        view.FindAll("button").Single(b => b.TextContent == "Salva parametri").Click();
        Assert.True(service.Saved);
        Assert.Contains("Parametri non segreti salvati", view.Markup);
    }
    [Fact]
    public void BrowseSelectsResourceAndSavesItsValue()
    {
        var service = new FakeService(); Services.AddSingleton<IDesktopService>(service); Services.AddSingleton<IResourceInventory>(new FakeInventory());
        var view = Procedures(RenderComponent<Workspace>());
        view.FindAll("button").Single(b => b.TextContent == "Sfoglia").Click();
        view.WaitForAssertion(() => Assert.Contains("rg-demo", view.Markup));
        view.FindAll("button").Single(b => b.TextContent.Contains("rg-demo")).Click();
        view.FindAll("button").Single(b => b.TextContent == "Salva parametri").Click();
        Assert.Equal("rg-demo", service.Values["rg"]);
    }
    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, true, true)]
    [InlineData(2, true, false)]
    public async Task ClosingDirtyWorkspaceHonorsHostDecision(int decision, bool closes, bool saves)
    {
        var service = new FakeService();
        Services.AddSingleton<IDesktopService>(service);
        Services.AddSingleton<IResourceInventory>(new FakeInventory());
        Func<Task<bool>>? guard = null;
        var view = Procedures(RenderComponent<Workspace>(p => p
            .Add(x => x.RegisterCloseGuard, action => guard = action)
            .Add(x => x.ConfirmClose, _ => decision)));
        view.Find("input[aria-label='Resource group']").Change("rg-changed");
        Assert.NotNull(guard);
        Assert.Equal(closes, await guard());
        Assert.Equal(saves, service.Saved);
        if (saves) Assert.Equal("rg-changed", service.Values["rg"]);
    }

    [Fact]
    public async Task ClosingCleanWorkspaceDoesNotPrompt()
    {
        Services.AddSingleton<IDesktopService>(new FakeService());
        Services.AddSingleton<IResourceInventory>(new FakeInventory());
        var view = RenderComponent<Workspace>(p => p.Add(x => x.ConfirmClose, _ => throw new InvalidOperationException("Unexpected prompt")));
        Assert.True(await view.Instance.RequestCloseAsync());
    }

    // The app opens on the Azure resources overview: leave it for the procedure form.
    static IRenderedComponent<Workspace> Procedures(IRenderedComponent<Workspace> view) { view.FindAll("button").Single(b => b.TextContent.Trim() == "Vai alle procedure →").Click(); return view; }

    private sealed class FakeInventory : IResourceInventory
    {
        public IReadOnlyList<SavedResource> Load(ProjectInfo project) => [];
        public SavedResource Save(ProjectInfo project, string kind, ResourceChoice choice) => new("key", kind, choice.Label, choice.Value, choice.Details, DateTimeOffset.UtcNow);
        public void Remove(ProjectInfo project, string key) { }
    }
    private sealed class FakeService : IDesktopService
    {
        public bool Saved; public Dictionary<string,string> Values = [];
        public string ConfigurationRoot => "test";
        public ProjectInfo CurrentProject { get; } = new("Test project", "test/project");
        public IReadOnlyList<ProjectInfo> Projects => [CurrentProject];
        public IReadOnlyList<ProcedureManifest> Procedures { get; } = [new() { Id="test",Name="Test procedure",Description="Description",Technology="powershell",ManifestPath="test/procedure.json",Parameters=[new(){Id="rg",Label="Resource group",EnvironmentVariable="RG",Browse="azureResourceGroup"}],Steps=[new(){Id="create",Name="Create",Description="Create resource",Script="test.ps1",Parameters=["rg"]}] }];
        public ProjectInfo CreateProject(string name) => CurrentProject;
        public void SelectProject(string name) { }
        public Dictionary<string,string> LoadValues(ProcedureManifest p) => [];
        public void SaveValues(ProcedureManifest p,IReadOnlyDictionary<string,string> values){Saved=true; Values=new(values);}
        public IReadOnlyList<ProcedureStep> ExpandSteps(ProcedureManifest p,IEnumerable<string> ids)=>p.Steps.Where(s=>ids.Contains(s.Id)).ToArray();
        public Task<IReadOnlyList<ResourceChoice>> BrowseAsync(string kind,IReadOnlyDictionary<string,string> values,Action<string> log,CancellationToken token)=>Task.FromResult<IReadOnlyList<ResourceChoice>>([new("rg-demo","rg-demo")]);
        public Task<int> ExecuteAsync(ProcedureManifest p,IReadOnlyList<ProcedureStep> steps,IReadOnlyDictionary<string,string> values,bool dry,Action<string> log,CancellationToken token)=>Task.FromResult(0);
        public string ExportManualScript(ProcedureManifest p,IReadOnlyList<ProcedureStep> steps,IReadOnlyDictionary<string,string> values)=>"test.ps1";
    }
}
