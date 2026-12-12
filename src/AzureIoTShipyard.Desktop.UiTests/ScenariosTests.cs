using AzureIoTShipyard.Desktop.Components;
using AzureIoTShipyard.Desktop.Core;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class ScenariosTests : TestContext
{
    [Fact]
    public void RunsTheSelectedScenariosInCatalogueOrderAndShowsTheOutput()
    {
        var service = new FakeScenarios();
        Services.AddSingleton<IScenarioService>(service);
        var view = RenderComponent<Scenarios>(p => p.Add(x => x.InitialProject, "lab"));
        view.Find("input[aria-label='S4']").Change(true);
        view.Find("input[aria-label='S1']").Change(true);
        view.FindAll("button").Single(b => b.TextContent == "Esegui scenari").Click();
        view.WaitForAssertion(() => Assert.Contains("line of the run", view.Markup));
        Assert.Equal("lab", service.Project);
        Assert.Equal(["S1", "S4"], service.Ran);
    }

    [Fact]
    public void DestructiveScenariosNeedConfirmation()
    {
        Services.AddSingleton<IScenarioService>(new FakeScenarios());
        var view = RenderComponent<Scenarios>();
        view.Find("input[aria-label='S100']").Change(true);
        Assert.True(view.FindAll("button").Single(b => b.TextContent == "Esegui scenari").HasAttribute("disabled"));
        view.Find("input[aria-label='Confermo le operazioni distruttive']").Change(true);
        Assert.False(view.FindAll("button").Single(b => b.TextContent == "Esegui scenari").HasAttribute("disabled"));
    }

    private sealed class FakeScenarios : IScenarioService
    {
        public string Project = "";
        public IReadOnlyList<string> Ran = [];
        public IReadOnlyList<ScenarioInfo> Scenarios { get; } =
        [
            new("S1", "Check", ["read"], false), new("S4", "Register", ["register"], false), new("S100", "Delete", ["delete"], true),
        ];
        public bool IsRunning => false;
        public IReadOnlyDictionary<string, string> LoadSettings(string project) => new Dictionary<string, string> { ["subscriptionId"] = "x" };
        public IReadOnlyList<string> SaveSettings(string project, IReadOnlyDictionary<string, string> values) => [];
        public Task<int> RunAsync(string project, IReadOnlyList<string> ids, Action<string> log, CancellationToken ct)
        {
            Project = project;
            Ran = ids;
            log("line of the run");
            return Task.FromResult(0);
        }
    }
}
