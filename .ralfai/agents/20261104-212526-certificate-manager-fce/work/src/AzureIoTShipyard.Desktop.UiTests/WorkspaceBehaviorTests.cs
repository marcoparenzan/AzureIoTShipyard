using AngleSharp.Dom;
using AzureIoTShipyard;
using AzureIoTShipyard.Desktop.Core;
using AzureIoTShipyard.Desktop.Components;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

public sealed class WorkspaceBehaviorTests : TestContext
{
    readonly TestService service = new();
    readonly TestInventory inventory = new();
    IRenderedComponent<Workspace> Render()
    {
        Services.AddSingleton<IDesktopService>(service);
        Services.AddSingleton<IResourceInventory>(inventory);
        return RenderComponent<Workspace>();
    }
    static IElement Button(IRenderedComponent<Workspace> view, string text) => view.FindAll("button").Single(b => b.TextContent.Trim() == text);
    static IElement Field(IRenderedComponent<Workspace> view, string label) => view.Find($"[aria-label='{label}']");
    static string Value(IRenderedComponent<Workspace> view, string label) => Field(view, label).GetAttribute("value") ?? "";

    [Theory]
    [InlineData("Salva e continua", true)]
    [InlineData("Scarta e continua", false)]
    public void DirtyProjectGuardPreservesDestination(string resolution, bool saved)
    {
        var view = Render();
        Field(view, "Hub").Change("changed-hub");
        Field(view, "Progetto corrente").Change("Second project");
        Assert.Equal("Test project", service.CurrentProject.Name);
        Assert.Contains("Progetto: Second project", view.Markup);
        Button(view, resolution).Click();
        Assert.Equal("Second project", service.CurrentProject.Name);
        Assert.Equal(saved, service.SavedValues is not null);
        if (saved) Assert.Equal("changed-hub", service.SavedValues!["hubName"]);
        Assert.Equal("Second project", inventory.LastLoadedProject!.Name);
    }

    [Fact]
    public void CancelDirtySwitchKeepsValuesAndProcedure()
    {
        var view = Render();
        Field(view, "Hub").Change("changed-hub");
        view.FindAll("aside button").Single(b => b.TextContent.Contains("Other procedure")).Click();
        Assert.Contains("Destinazione: Other procedure", view.Markup);
        Button(view, "Annulla cambio").Click();
        Assert.Equal("changed-hub", Value(view, "Hub"));
        Assert.Contains("Test procedure", view.Find("main h2").TextContent);
        Assert.Empty(view.FindAll("[role=dialog]"));
    }

    [Theory]
    [InlineData("Salva e continua", true)]
    [InlineData("Scarta e continua", false)]
    public void DirtyProcedureSwitchContinuesToRequestedProcedure(string resolution, bool saved)
    {
        var view = Render();
        Field(view, "Hub").Change("edited");
        view.FindAll("aside button").Single(b => b.TextContent.Contains("Other procedure")).Click();
        Button(view, resolution).Click();
        Assert.Equal("Other procedure", view.Find("main h2").TextContent);
        Assert.Equal(saved, service.SavedValues is not null);
    }

    [Fact]
    public void FailedSaveRetainsGuardAndDestinationUntilDiscard()
    {
        service.FailSave = true;
        var view = Render();
        Field(view, "Hub").Change("edited");
        Field(view, "Progetto corrente").Change("Second project");
        Button(view, "Salva e continua").Click();
        Assert.Equal("Test project", service.CurrentProject.Name);
        Assert.Contains("Save failed", view.Markup);
        Assert.Contains("Progetto: Second project", view.Markup);
        Button(view, "Scarta e continua").Click();
        Assert.Equal("Second project", service.CurrentProject.Name);
    }

    [Fact]
    public void StepSelectionAlsoParticipatesInDirtyGuard()
    {
        var view = Render();
        Field(view, "Create").Change(false);
        Field(view, "Progetto corrente").Change("Second project");
        Assert.Contains("Modifiche non salvate", view.Find("[role=dialog]").TextContent);
        Button(view, "Annulla cambio").Click();
        Assert.False(Field(view, "Create").HasAttribute("checked"));
    }

    [Fact]
    public void NewProjectWaitsForGuardAndUsesCapturedName()
    {
        var view = Render();
        Field(view, "Hub").Change("changed-hub");
        Field(view, "Nuovo progetto").Change("New destination");
        Button(view, "Crea progetto").Click();
        Assert.Null(service.CreatedName);
        // Even a synthetic event on the disabled input cannot change the captured destination.
        Field(view, "Nuovo progetto").Change("Different name");
        Button(view, "Scarta e continua").Click();
        Assert.Equal("New destination", service.CreatedName);
        Assert.Equal("New destination", service.CurrentProject.Name);
    }

    [Fact]
    public void SaveDoesNotPersistSecretsAndLoadIgnoresStoredSecrets()
    {
        service.Initial["password"] = "must-not-load";
        var view = Render();
        Assert.Equal("", Value(view, "Password"));
        Field(view, "Password").Change("private-value");
        Button(view, "Salva parametri").Click();
        Assert.DoesNotContain("password", service.SavedValues!.Keys);
    }

    [Theory]
    [InlineData("Tenant", "tenant")]
    [InlineData("Subscription", "subscription")]
    [InlineData("Resource group", "group")]
    public void IdenticalContextDoesNotClearAnyResource(string label, string value)
    {
        var view = Render();
        Field(view, label).Change(value);
        Assert.Equal("hub", Value(view, "Hub"));
        Assert.Equal("vnet-id", Value(view, "VNet"));
        Assert.Equal("cert.pem", Value(view, "Certificate"));
        Assert.Equal("westeurope", Value(view, "Region"));
    }

    [Theory]
    [InlineData("Tenant")]
    [InlineData("Subscription")]
    [InlineData("Resource group")]
    public void ChangedContextClearsKnownManualAndBrowsedResourcesNotLocalPathsOrRegion(string label)
    {
        var view = Render();
        Field(view, label).Change("different-context");
        Assert.Equal("", Value(view, "Hub"));
        Assert.Equal("", Value(view, "VNet"));
        Assert.Equal("cert.pem", Value(view, "Certificate"));
        Assert.Equal("westeurope", Value(view, "Region"));
        Assert.Equal("unrelated", Value(view, "Unknown"));
    }

    [Fact]
    public void RequiredValidationBlocksRunBeforeConfirmation()
    {
        var view = Render();
        Field(view, "Hub").Change("");
        Field(view, "Delete").Change(true);
        Button(view, "Esegui").Click();
        Assert.Contains("Campo obbligatorio: Hub", view.Markup);
        Assert.Empty(view.FindAll("[aria-label='Conferma operazioni distruttive']"));
        Assert.Null(service.ExecutionValues);
        Button(view, "Dry run").Click();
        Assert.Null(service.ExecutionValues);
    }

    [Fact]
    public void DestructiveConfirmationLocksContextAndRunsClonedSnapshot()
    {
        var view = Render();
        Field(view, "Delete").Change(true);
        Button(view, "Esegui").Click();
        Assert.Null(service.ExecutionValues);
        Assert.Contains("Test project", view.Find("[aria-label='Conferma operazioni distruttive']").TextContent);
        Assert.True(Field(view, "Hub").HasAttribute("disabled"));
        Field(view, "Hub").Change("not-the-confirmed-hub");
        Field(view, "Progetto corrente").Change("Second project");
        Field(view, "Delete").Change(false);
        // A mutable catalog should not alter the already captured execution.
        service.Procedures[0].Steps.Single(s => s.Id == "delete").Parameters.Clear();
        Button(view, "Confermo l'esecuzione").Click();
        view.WaitForAssertion(() => Assert.NotNull(service.ExecutionValues));
        Assert.Equal("hub", service.ExecutionValues!["hubName"]);
        Assert.Equal("Test project", service.ExecutedProject!.Name);
        Assert.Contains(service.ExecutionSteps!, s => s.Id == "delete");
        Assert.Contains("hubName", service.ExecutionSteps!.Single(s => s.Id == "delete").Parameters);
    }

    [Fact]
    public void DestructiveBackDoesNotExecuteAndRestoresEditing()
    {
        var view = Render();
        Field(view, "Delete").Change(true);
        Button(view, "Esegui").Click();
        Button(view, "Indietro").Click();
        Assert.Null(service.ExecutionValues);
        Assert.False(Field(view, "Hub").HasAttribute("disabled"));
    }

    [Fact]
    public void DependenciesAreCheckedMarkedAndOwnSelectionCanBeRemoved()
    {
        var view = Render();
        Field(view, "Create").Change(false);
        Field(view, "Delete").Change(true);
        Assert.True(Field(view, "Create").HasAttribute("checked"));
        Assert.True(Field(view, "Create").HasAttribute("disabled"));
        Assert.Contains("Dipendenza automatica", view.Markup);
        Field(view, "Delete").Change(false);
        Assert.False(Field(view, "Create").HasAttribute("checked"));
        Assert.False(Field(view, "Create").HasAttribute("disabled"));
    }

    [Fact]
    public void InventoryOnlyOffersCompatibleExplicitTargetsAndDeletesLocally()
    {
        inventory.Items.Add(new("hub-key", "azureIotHub", "Saved hub", "saved-hub", "detail", DateTimeOffset.UtcNow));
        inventory.Items.Add(new("unknown-key", "azureResources", "Unknown ID", "/unknown/type", "", DateTimeOffset.UtcNow));
        var view = Render();
        var select = Field(view, "Parametro per Saved hub");
        Assert.Single(select.QuerySelectorAll("option[value=hubName]"));
        Assert.DoesNotContain(select.QuerySelectorAll("option"), o => o.GetAttribute("value") == "unknown");
        Assert.True(view.FindAll("button").First(b => b.TextContent == "Usa nel parametro").HasAttribute("disabled"));
        select.Change("unknown");
        Assert.True(view.FindAll("button").First(b => b.TextContent == "Usa nel parametro").HasAttribute("disabled"));
        select.Change("hubName");
        view.FindAll("button").First(b => b.TextContent == "Usa nel parametro").Click();
        Assert.Equal("saved-hub", Value(view, "Hub"));
        Assert.Equal("unrelated", Value(view, "Unknown"));
        Assert.Single(Field(view, "Parametro per Unknown ID").QuerySelectorAll("option"));
        view.FindAll("button").First(b => b.TextContent == "Rimuovi solo dal progetto locale").Click();
        Assert.Equal("hub-key", inventory.RemovedKey);
        Assert.Null(service.ExecutionValues);
    }

    [Fact]
    public void ExplorerSavesChoiceWithoutPretendingToSelectParameter()
    {
        var view = Render();
        Field(view, "Tipo risorse da esplorare").Change("azureIotHub");
        Button(view, "Esplora").Click();
        view.WaitForAssertion(() => Assert.Contains("nessun parametro selezionato", view.Markup));
        Assert.DoesNotContain(view.FindAll("[aria-label='Browser risorse'] button"), b => b.TextContent.Contains("found-resource"));
        Button(view, "Aggiungi al progetto").Click();
        Assert.Equal("azureIotHub", inventory.Items.Single().Kind);
        Assert.Equal("Test project", inventory.LastSavedProject!.Name);
        Assert.Equal("hub", Value(view, "Hub"));
        Button(view, "Chiudi").Click();
        Field(view, "Parametro per found-resource").Change("hubName");
        Button(view, "Usa nel parametro").Click();
        Assert.Equal("found-value", Value(view, "Hub"));
    }

    [Fact]
    public void EmptyCatalogAndProcedureSearchAreSafe()
    {
        var view = Render();
        Field(view, "Cerca procedure").Input("other");
        Assert.Single(view.FindAll("aside button"));
        Field(view, "Cerca procedure").Input("no-match");
        Assert.Contains("Nessuna procedura corrisponde", view.Markup);
    }

    [Fact]
    public void EmptyCatalogAllowsProjectCreationButNotExecution()
    {
        service.Catalog.Clear();
        var view = Render();
        Assert.Contains("Nessuna procedura disponibile", view.Markup);
        Assert.True(Button(view, "Esegui").HasAttribute("disabled"));
        Field(view, "Nuovo progetto").Change("Empty project");
        Button(view, "Crea progetto").Click();
        Assert.Equal("Empty project", service.CurrentProject.Name);
        Button(view, "Salva parametri").Click();
        Assert.Null(service.SavedValues);
    }

    [Fact]
    public void SubnetExplorerUsesExplicitSavedVnetWithoutChangingProcedureValues()
    {
        var vnetId = "/subscriptions/subscription/resourceGroups/group/providers/Microsoft.Network/virtualNetworks/lan";
        inventory.Items.Add(new("vnet-key", "azurevirtualnetwork", "LAN", vnetId, "group", DateTimeOffset.UtcNow));
        var view = Render();
        Field(view, "Tipo risorse da esplorare").Change("azureSubnet");
        Field(view, "VNet salvata").Change(vnetId);
        Button(view, "Esplora").Click();
        view.WaitForAssertion(() => Assert.Equal("azureSubnet",service.BrowseKind));
        Assert.Equal(vnetId,service.BrowseValues!["vnetId"]);
        Assert.Equal("vnet-id",Value(view,"VNet"));
    }

    sealed class TestInventory : IResourceInventory
    {
        public List<SavedResource> Items = [];
        public ProjectInfo? LastLoadedProject, LastSavedProject;
        public string? RemovedKey;
        public IReadOnlyList<SavedResource> Load(ProjectInfo project) { LastLoadedProject = project; return Items.ToArray(); }
        public SavedResource Save(ProjectInfo project, string kind, ResourceChoice choice)
        {
            LastSavedProject = project;
            var saved = new SavedResource(Guid.NewGuid().ToString(), kind, choice.Label, choice.Value, choice.Details, DateTimeOffset.UtcNow);
            Items.Add(saved); return saved;
        }
        public void Remove(ProjectInfo project, string key) { RemovedKey = key; Items.RemoveAll(x => x.Key == key); }
    }
    sealed class TestService : IDesktopService
    {
        public string ConfigurationRoot => "test";
        public ProjectInfo CurrentProject { get; private set; } = new("Test project", "test/project");
        public IReadOnlyList<ProjectInfo> Projects => [CurrentProject, new("Second project", "test/second")];
        public List<ProcedureManifest> Catalog { get; } = [Manifest("Test procedure"), Manifest("Other procedure")];
        public IReadOnlyList<ProcedureManifest> Procedures => Catalog;
        public Dictionary<string, string> Initial = new() { ["tenantId"] = "tenant", ["subscriptionId"] = "subscription", ["resourceGroup"] = "group", ["hubName"] = "hub", ["vnetId"] = "vnet-id", ["certificateFile"] = "cert.pem", ["region"] = "westeurope", ["unknown"] = "unrelated" };
        public Dictionary<string, string>? SavedValues, ExecutionValues;
        public IReadOnlyList<ProcedureStep>? ExecutionSteps;
        public ProjectInfo? ExecutedProject;
        public string? CreatedName;
        public bool FailSave;
        public string? BrowseKind;
        public Dictionary<string,string>? BrowseValues;
        static ProcedureManifest Manifest(string name) => new()
        {
            Id = name, Name = name, Description = "Description", Technology = "powershell", ManifestPath = "test/procedure.json",
            Parameters = [Parameter("tenantId", "Tenant", "azureTenant"), Parameter("subscriptionId", "Subscription", "azureSubscription"), Parameter("resourceGroup", "Resource group", "azureResourceGroup"), Parameter("hubName", "Hub"), Parameter("vnetId", "VNet", "azureVirtualNetwork"), Parameter("certificateFile", "Certificate", "configurationCertificate"), Parameter("region", "Region", "azureLocation"), Parameter("unknown", "Unknown"), new() { Id = "password", Label = "Password", EnvironmentVariable = "PASSWORD", Secret = true, Required = false }],
            Steps = [new() { Id = "create", Name = "Create", Description = "Create", Script = "test.ps1", Parameters = ["tenantId", "subscriptionId", "resourceGroup", "hubName", "vnetId", "certificateFile", "region", "unknown", "password"] }, new() { Id = "delete", Name = "Delete", Description = "Delete", Script = "delete.ps1", Destructive = true, DependsOn = ["create"], Parameters = ["hubName"] }]
        };
        static ProcedureParameter Parameter(string id, string label, string? browse = null) => new() { Id = id, Label = label, EnvironmentVariable = id.ToUpperInvariant(), Browse = browse };
        public ProjectInfo CreateProject(string name) { CreatedName = name; return new(name, "test/" + name); }
        public void SelectProject(string name) => CurrentProject = new(name, "test/" + name);
        public Dictionary<string, string> LoadValues(ProcedureManifest p) => new(Initial);
        public void SaveValues(ProcedureManifest p, IReadOnlyDictionary<string, string> values) { if (FailSave) throw new IOException("Save failed"); SavedValues = new(values); }
        public IReadOnlyList<ProcedureStep> ExpandSteps(ProcedureManifest p, IEnumerable<string> ids)
        {
            HashSet<string> included = new(ids);
            void Include(string id) { foreach (var dependency in p.Steps.Single(s => s.Id == id).DependsOn) if (included.Add(dependency)) Include(dependency); }
            foreach (var id in included.ToArray()) Include(id);
            return p.Steps.Where(s => included.Contains(s.Id)).ToArray();
        }
        public Task<IReadOnlyList<ResourceChoice>> BrowseAsync(string kind, IReadOnlyDictionary<string, string> values, Action<string> log, CancellationToken token) { BrowseKind = kind; BrowseValues = new(values); return Task.FromResult<IReadOnlyList<ResourceChoice>>([new("found-resource", "found-value", "details")]); }
        public Task<int> ExecuteAsync(ProcedureManifest p, IReadOnlyList<ProcedureStep> steps, IReadOnlyDictionary<string, string> values, bool dryRun, Action<string> log, CancellationToken token)
        { ExecutionValues = new(values); ExecutionSteps = steps; ExecutedProject = CurrentProject; return Task.FromResult(0); }
        public string ExportManualScript(ProcedureManifest p, IReadOnlyList<ProcedureStep> steps, IReadOnlyDictionary<string, string> values) => "manual.ps1";
    }
}
