using AzureIoTShipyard.Desktop.Core;
using Microsoft.AspNetCore.Components;
using System.Collections.ObjectModel;

namespace AzureIoTShipyard.Desktop.Components;

public partial class Workspace
{
    [Parameter] public Action<Func<Task<bool>>>? RegisterCloseGuard { get; set; }
    // Host returns 1 = save, 2 = discard, 0 = cancel. Busy operations cannot be closed.
    [Parameter] public Func<bool, int>? ConfirmClose { get; set; }

    public async Task<bool> RequestCloseAsync()
    {
        var allowed = false;
        await InvokeAsync(() =>
        {
            if (busy || ScenarioRunnerService?.IsRunning == true) { ConfirmClose?.Invoke(true); return; }
            if (!Dirty) { allowed = true; return; }
            var decision = ConfirmClose?.Invoke(false) ?? 0;
            if (decision == 2) allowed = true;
            else if (decision == 1)
            {
                try { SaveCore(); allowed = true; }
                catch (Exception ex) { status = ex.Message; StateHasChanged(); }
            }
        });
        return allowed;
    }

    ProcedureManifest? procedure;
    HashSet<string> selected = new(StringComparer.OrdinalIgnoreCase);
    string operationId = "";
    Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, string> baseline = new(StringComparer.OrdinalIgnoreCase);
    HashSet<string> baselineSteps = new(StringComparer.OrdinalIgnoreCase);
    HashSet<string> validation = new(StringComparer.OrdinalIgnoreCase);
    List<string> logs = [];
    string newProject = "", status = "Pronto", search = "", procedureSearch = "", resourceKind = "azureResources";
    bool busy, disposed;
    string explorerVnetId = "";
    int projectSelectionVersion;
    string projectRegion = "";
    bool Locked => busy || confirmation is not null || pendingNavigation is not null;
    CancellationTokenSource? cancellation;
    ProcedureParameter? browseParameter;
    IReadOnlyList<ResourceChoice> choices = [];
    IReadOnlyList<SavedResource> savedResources = [];
    Action? pendingNavigation;
    string navigationDestination = "";
    RunSnapshot? confirmation;
    sealed record RunSnapshot(ProjectInfo Project, ProcedureManifest Procedure, IReadOnlyList<ProcedureStep> Steps, IReadOnlyDictionary<string, string> Values, bool Dry);

    IEnumerable<ProcedureManifest> FilteredProcedures => Service.Procedures.Where(p => (p.Name + " " + p.Description + " " + p.Technology).Contains(procedureSearch, StringComparison.OrdinalIgnoreCase));
    const int MaxShownChoices = 300; // a Marketplace catalog has thousands of entries: show the first ones, the search narrows the rest
    // Every word of the search must appear (any order): "windows 11", "ubuntu lts", "D4 v5".
    IEnumerable<ResourceChoice> FilteredChoices => choices.Where(c => (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).All(word => (c.Label + " " + c.Value + " " + c.Details).Contains(word, StringComparison.OrdinalIgnoreCase)));
    bool IsExplorer => browseParameter?.Id == "__explore";
    ProcedureManifest? stepsCacheProcedure;
    string stepsCacheKey = "";
    IReadOnlyList<ProcedureStep> stepsCache = [];
    // Expansion validates the manifest and touches the disk: compute it once per (procedure, selection), not on every render access.
    IReadOnlyList<ProcedureStep> Steps
    {
        get
        {
            if (procedure is null) return [];
            var key = string.Join('|', selected.Order(StringComparer.OrdinalIgnoreCase));
            if (ReferenceEquals(stepsCacheProcedure, procedure) && key == stepsCacheKey) return stepsCache;
            try { stepsCache = Service.ExpandSteps(procedure, selected); }
            catch (Exception ex) { stepsCache = []; status = "Errore manifest: " + ex.Message; }
            stepsCacheProcedure = procedure; stepsCacheKey = key;
            return stepsCache;
        }
    }
    IEnumerable<ProcedureParameter> Parameters => procedure is null ? [] : procedure.Parameters.Where(p => (Steps.SelectMany(s => s.Parameters).Contains(p.Id, StringComparer.OrdinalIgnoreCase) || p.Id is "tenantId" or "subscriptionId") && (p.When is null || string.Equals(Value(p.When.Parameter), p.When.Value, StringComparison.OrdinalIgnoreCase)));
    // Only what "Salva parametri" persists counts: the chosen operation/steps are not saved, so changing them must not raise the unsaved-changes guard.
    bool Dirty => values.Any(v => v.Value != baseline.GetValueOrDefault(v.Key, "")) || baseline.Any(v => v.Value != Value(v.Key));
    bool IsDependency(string id) => !selected.Contains(id) && Steps.Any(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    protected override void OnInitialized()
    {
        RegisterCloseGuard?.Invoke(RequestCloseAsync);
        shell = ShellLayout.Normalize(Service.Layout);
        Safe(() => { LoadInventory(); if (Service.Procedures.Count > 0) LoadProcedure(Service.Procedures[0]); else status = "Catalogo vuoto"; });
    }
    void LoadInventory() { projectRegion = Service.ProjectRegion; projectContext = Service.ProjectContext; savedResources = Inventory.Load(Service.CurrentProject);  explorerVnetId = ""; }
    void MarkClean() { baseline = new(values, StringComparer.OrdinalIgnoreCase); baselineSteps = new(selected, StringComparer.OrdinalIgnoreCase); }
    void LoadProcedure(ProcedureManifest item)
    {
        CloseBrowse(); procedure = item; values = Service.LoadValues(item);
        // Never accept persisted secrets, even from a custom service implementation.
        foreach (var p in item.Parameters)
        {
            if (p.Secret) values.Remove(p.Id);
            else if (!values.ContainsKey(p.Id) && p.Default is not null) values[p.Id] = p.Default;
        }
        if (item.Operations.Count > 0) { operationId = item.Operations[0].Id; selected = OperationSteps(item, operationId); }
        else { operationId = ""; selected = item.Steps.Where(s => !s.Optional && !s.Destructive).Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase); }
        validation.Clear(); modules.Clear(); noEnvironment.Clear(); noRegion.Clear(); withHash.Clear();
        // A short name (the computer name) cannot carry environment and region: those flags start off for it.
        foreach (var p in item.Parameters.Where(p => ResourceNaming.RuleFor(item.Id, p.Id)?.ShortByDefault == true)) { noEnvironment.Add(p.Id); noRegion.Add(p.Id); }
        blockPicked = Value(BlockId).Length > 0 && Value(BlockId) != "auto" && Value(BlockId) != EnvironmentBlock;
        SyncBlock(); MarkClean();
    }
    // The third octet of the VNet (/21 block) follows the environment of the project: dev 0, test 8, prod 16, stage 24. Once the user picks a block it stays.
    // "none" and custom have no block of their own: they stay on auto and the user chooses.
    const string BlockId = "addressBlock";
    bool blockPicked;
    string? EnvironmentBlock => ProjectEnvironment switch { "dev" => "0", "test" => "8", "prod" => "16", "stage" => "24", _ => null };
    void SyncBlock()
    {
        if (procedure?.Parameters.Any(p => p.Id == BlockId) != true || blockPicked) return;
        values[BlockId] = EnvironmentBlock ?? "auto";
    }
    void Choose(ProcedureManifest item)
    {
        if (Locked) return;
        if (procedure == item) { startPage = false; return; }
        Navigate(item.Name, () => { LoadProcedure(item); startPage = false; status = "Procedura caricata"; });
    }
    // Operation = preamble (always run, e.g. login) + the actions of the one chosen alternative.
    static HashSet<string> OperationSteps(ProcedureManifest p, string id)
    {
        var set = new HashSet<string>(p.Preamble, StringComparer.OrdinalIgnoreCase);
        var op = p.Operations.FirstOrDefault(o => o.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (op is not null) foreach (var a in op.Actions) set.Add(a);
        return set;
    }
    bool IsPreamble(string id) => procedure?.Preamble.Contains(id, StringComparer.OrdinalIgnoreCase) == true;
    ProcedureOperation? CurrentOperation => procedure?.Operations.FirstOrDefault(o => o.Id.Equals(operationId, StringComparison.OrdinalIgnoreCase));
    void ChooseOperation(string id) { if (Locked || procedure is null) return; operationId = id; selected = OperationSteps(procedure, id); validation.Clear(); }
    void SelectAll() { if (!Locked && procedure is not null) selected = procedure.Steps.Where(s => !s.Optional && !s.Destructive).Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase); }
    void Toggle(string id, bool enabled) { if (Locked || IsDependency(id)) return; if (enabled) selected.Add(id); else selected.Remove(id); validation.Clear(); }
    string Value(string id) => values.GetValueOrDefault(id, "");

    // Known manually-entered Azure fields have no browse metadata in several manifests.
    // Do not infer resource-ness from arbitrary IDs or erase certificates / regions.
    static readonly HashSet<string> AzureResourceIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "resourceGroup", "adrResourceGroup", "clusterName", "storageAccount", "keyVault", "secretsIdentity", "opsIdentity",
        "schemaRegistry", "customLocation", "instanceName", "namespaceName", "namespaceResourceId", "iotHubName", "iothubName",
        "dpsName", "enrollmentGroupId", "managedIdentityName", "identityName", "identityResourceId", "vmName", "vmResourceId",
        "virtualNetworkName", "virtualNetworkId", "vnetName", "vnetId", "hubName", "aioInstanceName", "resourceId",
        "deviceId", "deviceName", "endpointName", "rootCaName", "issuingCaName", "policyName", "dpsLinkName", "hubLinkName", "enrollmentId"
    };
    static bool IsGroup(ProcedureParameter p) => p.Id.Equals("resourceGroup", StringComparison.OrdinalIgnoreCase) || p.Id.Equals("adrResourceGroup", StringComparison.OrdinalIgnoreCase) || string.Equals(p.Browse, "azureResourceGroup", StringComparison.OrdinalIgnoreCase);
    static bool IsAzureResource(ProcedureParameter p) => AzureResourceIds.Contains(p.Id) || (p.Browse?.StartsWith("azure", StringComparison.OrdinalIgnoreCase) == true && p.Browse.ToLowerInvariant() is not ("azuretenant" or "azuresubscription" or "azurelocation" or "azureadriothubpreviewlocation" or "azurevmsize" or "azurevmimage"));
    void SetValue(string id, string? value)
    {
        if (Locked) return;
        var next = value ?? "";
        var old = Value(id);
        if (id == BlockId) blockPicked = true;
        values[id] = next;
        validation.Remove(id);
        if (string.Equals(old.Trim(), next.Trim(), StringComparison.OrdinalIgnoreCase) || procedure is null) return;
        var changed = procedure.Parameters.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        var context = id is "tenantId" or "subscriptionId";
        if (context || (changed is not null && IsGroup(changed)))
        {
            foreach (var p in procedure.Parameters.Where(p => !p.Id.Equals(id, StringComparison.OrdinalIgnoreCase) && (IsAzureResource(p) || (id == "tenantId" && p.Id == "subscriptionId"))))
            {
                if (!context && IsGroup(p)) continue;
                // A separate ADR group affects the ADR namespace, not unrelated AIO resources.
                if (id.Equals("adrResourceGroup", StringComparison.OrdinalIgnoreCase) && p.Id is not ("namespaceResourceId" or "namespaceName")) continue;
                values.Remove(p.Id);
            }
            status = "Contesto cambiato · riconfermare le risorse dipendenti";
        }
    }
    // Window layout: collapsible procedure list, persisted per user.
    ShellLayout shell = ShellLayout.Default;
    void SetLayout(ShellLayout next) { shell = ShellLayout.Normalize(next); Safe(() => Service.SaveLayout(shell)); }
    void ToggleSidebar() => SetLayout(shell with { SidebarCollapsed = !shell.SidebarCollapsed });
    // Output is a modal dialog: it opens when a command or a browse starts and stays open while it runs (cannot be closed then).
    // Afterwards it stays up to show the result until the user closes it; the "Output" button reopens it later.
    bool showLog;
    // Start page: read-only overview of what exists in the project's subscription, grouped by role. Loaded on demand, never persisted.
    bool startPage = true, overviewLoaded;
    string overviewGroup = "", overviewSearch = "";
    IReadOnlyList<AzureItem> overview = [];
    sealed record AzureItem(string Name, string Id, string Group, string Type, string Location);
    static readonly string[] RoleOrder = ["Hub e provisioning", "Registro dispositivi (ADR)", "Cluster e AIO", "Rete", "Macchine virtuali", "Identità e sicurezza", "Archiviazione", "Altro"];
    static string RoleOf(string type)
    {
        var t = type.ToLowerInvariant();
        return t switch
        {
            _ when t.StartsWith("microsoft.devices/") => RoleOrder[0],
            _ when t.StartsWith("microsoft.deviceregistry/") => RoleOrder[1],
            _ when t.StartsWith("microsoft.iotoperations/") || t.StartsWith("microsoft.kubernetes/") || t.StartsWith("microsoft.kubernetesconfiguration/") || t.StartsWith("microsoft.extendedlocation/") => RoleOrder[2],
            _ when t.StartsWith("microsoft.network/") => RoleOrder[3],
            _ when t.StartsWith("microsoft.compute/") => RoleOrder[4],
            _ when t.StartsWith("microsoft.managedidentity/") || t.StartsWith("microsoft.keyvault/") || t.StartsWith("microsoft.authorization/") => RoleOrder[5],
            _ when t.StartsWith("microsoft.storage/") => RoleOrder[6],
            _ => RoleOrder[7]
        };
    }
    static string ShortType(string type) { var i = type.IndexOf('/'); return i >= 0 ? type[(i + 1)..] : type; }
    IEnumerable<AzureItem> OverviewFiltered => overview.Where(r =>
        (overviewGroup.Length == 0 || r.Group.Equals(overviewGroup, StringComparison.OrdinalIgnoreCase))
        && (r.Name + " " + r.Type + " " + r.Id).Contains(overviewSearch, StringComparison.OrdinalIgnoreCase));
    IEnumerable<IGrouping<string, AzureItem>> OverviewRoles => OverviewFiltered.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
        .GroupBy(r => RoleOf(r.Type)).OrderBy(g => Array.IndexOf(RoleOrder, g.Key));
    void ShowStart() { if (!Locked) startPage = true; }
    void ShowProcedures() { if (!Locked) startPage = false; }
    async Task LoadOverview()
    {
        if (Locked) return;
        if (projectContext.Subscription.Length == 0) { status = "Seleziona prima tenant e subscription del progetto"; return; }
        busy = true; showLog = true; cancellation = new(); status = "Ricerca risorse… segui l'output per autenticarti";
        try
        {
            var query = new Dictionary<string, string> { ["subscriptionId"] = projectContext.Subscription, ["__allResourceGroups"] = "true" };
            if (projectContext.Tenant.Length > 0) query["tenantId"] = projectContext.Tenant;
            var found = await Service.BrowseAsync("azureResources", query, Log, cancellation.Token);
            // Details = "<resource group> · <type> · <location>" (see DesktopService.BrowseAsync).
            overview = found.Select(c => { var p = c.Details.Split(" · "); return new AzureItem(c.Label, c.Value, p.ElementAtOrDefault(0) ?? "", p.ElementAtOrDefault(1) ?? "", p.ElementAtOrDefault(2) ?? ""); }).ToList();
            overviewLoaded = true; overviewGroup = ""; status = $"{overview.Count} risorse trovate"; showLog = false;
        }
        catch (OperationCanceledException) { status = "Ricerca annullata"; }
        catch (Exception ex) { status = ex.Message; }
        finally { busy = false; cancellation?.Dispose(); cancellation = null; }
    }
    void OpenLog() { if (!busy) showLog = true; }
    void CloseLog() { if (!busy) showLog = false; }
    void Safe(Action action) { try { action(); } catch (Exception ex) { status = ex.Message; } }
    void Navigate(string destination, Action action)
    {
        if (Locked) return;
        if (Dirty) { pendingNavigation = action; navigationDestination = destination; status = "Modifiche non salvate"; }
        else Safe(action);
    }
    // Project-wide default region. A procedure that merely inherited the old value follows the change; an explicit override is left alone.
    // Common Azure regions for the selection list; "Sfoglia" asks Azure for the authoritative list of the subscription.
    static readonly (string Name, string Label)[] AzureRegions =
    [
        ("westeurope", "West Europe"), ("northeurope", "North Europe"), ("uksouth", "UK South"), ("ukwest", "UK West"),
        ("francecentral", "France Central"), ("germanywestcentral", "Germany West Central"), ("switzerlandnorth", "Switzerland North"),
        ("swedencentral", "Sweden Central"), ("norwayeast", "Norway East"), ("polandcentral", "Poland Central"), ("italynorth", "Italy North"),
        ("spaincentral", "Spain Central"), ("eastus", "East US"), ("eastus2", "East US 2"), ("centralus", "Central US"),
        ("northcentralus", "North Central US"), ("southcentralus", "South Central US"), ("westcentralus", "West Central US"),
        ("westus", "West US"), ("westus2", "West US 2"), ("westus3", "West US 3"), ("canadacentral", "Canada Central"),
        ("canadaeast", "Canada East"), ("brazilsouth", "Brazil South"), ("mexicocentral", "Mexico Central"),
        ("eastasia", "East Asia"), ("southeastasia", "Southeast Asia"), ("japaneast", "Japan East"), ("japanwest", "Japan West"),
        ("koreacentral", "Korea Central"), ("australiaeast", "Australia East"), ("australiasoutheast", "Australia Southeast"),
        ("newzealandnorth", "New Zealand North"), ("centralindia", "Central India"), ("southindia", "South India"),
        ("uaenorth", "UAE North"), ("qatarcentral", "Qatar Central"), ("israelcentral", "Israel Central"), ("southafricanorth", "South Africa North")
    ];
    ProjectContext projectContext = new();
    static readonly string[] EnvironmentNames = ["dev", "test", "stage", "prod", "custom", "none"];
    // "none" = no environment: no token in the names and no environment tag.
    static string EnvironmentLabel(string name) => name == "none" ? "nessuno" : name;
    string ProjectEnvironment => projectContext.Environment.Length > 0 ? projectContext.Environment : "dev";
    static bool IsProjectContext(ProcedureParameter p) => p.Id is "tenantId" or "subscriptionId" or "environment" or "environmentKey" or "projectName";
    // Tenant, subscription and environment belong to the project, not to the single operation: they live in the context bar and are shared by every procedure.
    // A different tenant invalidates the subscription (it belongs to a tenant); SetValue then also clears the dependent resources of the open form.
    void ApplyContext(ProjectContext next)
    {
        if (Locked) return;
        var previousSubscription = projectContext.Subscription;
        Safe(() =>
        {
            if (!string.Equals(next.Tenant, projectContext.Tenant, StringComparison.OrdinalIgnoreCase)) next = next with { Subscription = "", SubscriptionName = "" };
            Service.SetProjectContext(next); projectContext = Service.ProjectContext;
            if (!string.Equals(next.Subscription, previousSubscription, StringComparison.OrdinalIgnoreCase)) { overview = []; overviewLoaded = false; }
            SyncBlock(); if (procedure?.Parameters.Any(p => p.Id == BlockId) == true) baseline[BlockId] = Value(BlockId);
            foreach (var (id, value) in new[] { ("tenantId", projectContext.Tenant), ("subscriptionId", projectContext.Subscription), ("environment", ProjectEnvironment), ("environmentKey", projectContext.EnvironmentKey) })
            {
                if (id is "tenantId" or "subscriptionId" || procedure?.Parameters.Any(p => p.Id == id) == true) { SetValue(id, value); baseline[id] = value; }
            }
            status = projectContext.Subscription.Length == 0 && projectContext.Tenant.Length > 0 ? "Tenant impostato: ora seleziona la subscription" : "Contesto Azure del progetto aggiornato";
        });
    }
    void ChangeProjectTenant(ChangeEventArgs e) { var id = (e.Value?.ToString() ?? "").Trim(); ApplyContext(projectContext with { Tenant = id, TenantName = id.Equals(projectContext.Tenant, StringComparison.OrdinalIgnoreCase) ? projectContext.TenantName : "" }); }
    void ChangeProjectSubscription(ChangeEventArgs e) { var id = (e.Value?.ToString() ?? "").Trim(); ApplyContext(projectContext with { Subscription = id, SubscriptionName = id.Equals(projectContext.Subscription, StringComparison.OrdinalIgnoreCase) ? projectContext.SubscriptionName : "" }); }
    void ChangeProjectEnvironment(ChangeEventArgs e) { var name = e.Value?.ToString() ?? ""; ApplyContext(projectContext with { Environment = name, EnvironmentKey = name == "custom" ? projectContext.EnvironmentKey : "" }); }
    void ChangeProjectEnvironmentKey(ChangeEventArgs e) => ApplyContext(projectContext with { EnvironmentKey = (e.Value?.ToString() ?? "").Trim() });
    Task BrowseProjectTenant() => Browse(new ProcedureParameter { Id = ProjectTenantBrowseId, Label = "Tenant del progetto", EnvironmentVariable = "", Browse = "azureTenant" });
    Task BrowseProjectSubscription()
    {
        if (projectContext.Tenant.Length == 0) { status = "Seleziona prima il tenant del progetto"; return Task.CompletedTask; }
        return Browse(new ProcedureParameter { Id = ProjectSubscriptionBrowseId, Label = "Subscription del progetto", EnvironmentVariable = "", Browse = "azureSubscription" });
    }
    Task BrowseProjectRegion()
    {
        // The list of regions comes from the subscription, which implies the tenant: say what is missing instead of failing in the log.
        if (projectContext.Tenant.Length == 0 || projectContext.Subscription.Length == 0) { status = "Seleziona prima tenant e subscription del progetto"; return Task.CompletedTask; }
        return Browse(new ProcedureParameter { Id = ProjectRegionBrowseId, Label = "Region del progetto", EnvironmentVariable = "", Browse = "azureLocation" });
    }
    const string ProjectTenantBrowseId = "__projectTenant", ProjectSubscriptionBrowseId = "__projectSubscription";
    const string ProjectRegionBrowseId = "__projectRegion";
    void ChangeProjectRegion(ChangeEventArgs e) => ApplyProjectRegion(e.Value?.ToString() ?? "");
    void ApplyProjectRegion(string region)
    {
        if (Locked) return;
        Safe(() =>
        {
            // ARM region names are lowercase without spaces: "UK South" typed by hand becomes "uksouth".
            var previous = projectRegion; var next = region.Replace(" ", "").ToLowerInvariant();
            Service.SetProjectRegion(next); projectRegion = Service.ProjectRegion;
            if (procedure?.Parameters.Any(p => p.Id == "region") == true && Value("region").Equals(previous, StringComparison.OrdinalIgnoreCase)) { values["region"] = projectRegion; baseline["region"] = projectRegion; }
            status = projectRegion.Length == 0 ? "Region del progetto rimossa" : "Region del progetto: " + projectRegion;
        });
    }
    // The top bars are read-only: creating a project and editing the Azure context happen in dialogs.
    string dialog = "";
    void OpenNewProject() { if (!Locked) { newProject = ""; dialog = "project"; } }
    void OpenPrerequisites() { if (!Locked) dialog = "prerequisites"; }
    IScenarioService? ScenarioRunnerService => ServiceProvider.GetService(typeof(IScenarioService)) as IScenarioService;
    void OpenScenarios() { if (!Locked) dialog = "scenarios"; }
    // Scenario projects are folders: keep the name of the current project as far as it is a valid one.
    string ScenarioProjectName
    {
        get
        {
            var name = System.Text.RegularExpressions.Regex.Replace(Service.CurrentProject.Name, "[^A-Za-z0-9_-]+", "-").Trim('-', '_');
            return name.Length == 0 ? "demo" : name[..Math.Min(name.Length, 40)];
        }
    }
    void OpenContext() { if (!Locked) dialog = "context"; }
    void CloseDialog() => dialog = "";
    static string Shown(string value) => value.Length == 0 ? "non impostato" : value;
void CreateProject()
    {
        if (Locked) return;
        var destination = newProject.Trim();
        if (destination.Length == 0) { status = "Inserisci il nome del nuovo progetto"; return; }
        dialog = ""; // the name is captured: the unsaved-changes guard, if any, takes over the screen
        Navigate("Nuovo progetto: " + destination, () => { Service.CreateProject(destination); Service.SelectProject(destination); newProject = ""; ReloadProject(); status = "Progetto creato"; });
    }
    void ChangeProject(ChangeEventArgs e)
    {
        var destination = e.Value?.ToString();
        if (Locked || string.IsNullOrEmpty(destination) || destination == Service.CurrentProject.Name) return;
        projectSelectionVersion++; // Restore the controlled select while a navigation guard is pending.
        Navigate("Progetto: " + destination, () => { Service.SelectProject(destination); ReloadProject(); status = "Progetto caricato"; });
    }
    void ReloadProject() { overview = []; overviewLoaded = false; CloseBrowse(); LoadInventory(); if (procedure is not null) LoadProcedure(procedure); else { values.Clear(); selected.Clear(); MarkClean(); } }
    void CancelNavigation() { pendingNavigation = null; status = "Cambio annullato · modifiche mantenute"; }
    void ContinueNavigation() { var action = pendingNavigation; pendingNavigation = null; if (action is not null) Safe(action); }
    void DiscardAndContinue() => ContinueNavigation();
    void SaveAndContinue() { try { SaveCore(); ContinueNavigation(); } catch (Exception ex) { status = ex.Message; } }
    void OpenProject() { if (!Locked) Safe(() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Service.CurrentProject.Path) { UseShellExecute = true })); }
    void SaveCore()
    {
        if (procedure is not null)
        {
            var secrets = procedure.Parameters.Where(p => p.Secret).Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Service.SaveValues(procedure, values.Where(v => !secrets.Contains(v.Key)).ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase));
        }
        MarkClean(); status = "Parametri non segreti salvati";
    }
    void Save() { if (!Locked) Safe(SaveCore); }
    void Export() { if (!Locked && procedure is not null) Safe(() => status = "Script: " + Service.ExportManualScript(procedure, Steps, EffectiveValues())); }
    void Log(string line) { if (disposed) return; _ = InvokeAsync(() => { if (disposed) return; logs.Add(line); if (logs.Count > 2000) logs.RemoveRange(0, logs.Count - 2000); StateHasChanged(); }); }
    Task ExploreResources() => Browse(new ProcedureParameter { Id = "__explore", Label = "Risorse del progetto", EnvironmentVariable = "", Browse = resourceKind });
    async Task Browse(ProcedureParameter p)
    {
        if (Locked) return;
        busy = true; showLog = true; cancellation = new(); status = "Ricerca risorse… segui l'output per autenticarti";
        try { var browseValues = new Dictionary<string,string>(values); if (projectContext.Tenant.Length > 0) browseValues["tenantId"] = projectContext.Tenant; if (projectContext.Subscription.Length > 0) browseValues["subscriptionId"] = projectContext.Subscription; if (Value("region").Length == 0 && projectRegion.Length > 0) browseValues["region"] = projectRegion; if(browseAllGroups) browseValues["__allResourceGroups"] = "true"; if(p.Id == "__explore" && p.Browse == "azureSubnet") browseValues["vnetId"] = explorerVnetId; choices = await Service.BrowseAsync(p.Browse!, browseValues, Log, cancellation.Token); browseParameter = p; search = ""; status = $"{choices.Count} risorse trovate"; showLog = false; }
        catch (OperationCanceledException) { status = "Ricerca annullata"; }
        catch (Exception ex) { status = ex.Message; }
        finally { busy = false; cancellation.Dispose(); cancellation = null; }
    }
    // Names are composed in one place (ResourceNaming): <project>[<module>]<env><region>, lowercase. The project is the open project and the
    // environment/region come from the project context, so no operation asks for them. For every name the form shows the optional module,
    // the preview and the field that overwrites it: an empty field means "use the preview". A parameter that browses an existing resource
    // (hub, DPS, namespace...) is selected, not composed; a resource group may be both.
    readonly Dictionary<string, string> modules = new(StringComparer.OrdinalIgnoreCase); // parameter id -> explicit module ("" = none); absent = rule default
    string EnvironmentToken => ProjectEnvironment switch { "custom" => projectContext.EnvironmentKey, "none" => "", var name => name };
    // Per-name switches: environment and region are normally in the name, the hash normally is not.
    readonly HashSet<string> noEnvironment = new(StringComparer.OrdinalIgnoreCase), noRegion = new(StringComparer.OrdinalIgnoreCase), withHash = new(StringComparer.OrdinalIgnoreCase);
    NamingContext BuildNamingContext(ProcedureParameter p) => new(Service.CurrentProject.Name,
        Value("region").Length > 0 ? Value("region") : projectRegion, Value("subscriptionId"), "", EnvironmentToken, modules.TryGetValue(p.Id, out var module) ? module : null,
        UseEnvironment: !noEnvironment.Contains(p.Id), UseRegion: !noRegion.Contains(p.Id), UseHash: withHash.Contains(p.Id),
        Code: ResourceNaming.RuleFor(procedure?.Id ?? "", p.Id)?.CodeParameter is { } codeParameter ? Value(codeParameter) : "");
    // A short name (the computer name) has no environment, region or hash switches: it is project + code, corrected by hand if needed.
    bool IsShortName(ProcedureParameter p) => procedure is not null && ResourceNaming.RuleFor(procedure.Id, p.Id)?.ShortByDefault == true;
    static void Flip(HashSet<string> set, string id, bool present) { if (present) set.Add(id); else set.Remove(id); }
    void SetUseEnvironment(ProcedureParameter p, bool use) { if (!Locked) Flip(noEnvironment, p.Id, !use); }
    void SetUseRegion(ProcedureParameter p, bool use) { if (!Locked) Flip(noRegion, p.Id, !use); }
    void SetUseHash(ProcedureParameter p, bool use) { if (!Locked) Flip(withHash, p.Id, use); }
    bool IsNamed(ProcedureParameter p) => procedure is not null && !p.Secret && p.Choices.Count == 0 && (p.Browse is null || p.Browse == "azureResourceGroup") && ResourceNaming.HasRule(procedure.Id, p.Id);
    string? Preview(ProcedureParameter p) => IsNamed(p) ? ResourceNaming.Suggest(procedure!.Id, p.Id, BuildNamingContext(p)) : null;
    // Hint shown in an empty field: the composed name, the project region (an empty region field inherits it), the manifest default, or "opzionale".
    // The subnet name proposed for the chosen space: aks / services / dns, or the VM name for a spare.
    string? SubnetNameProposal(ProcedureParameter p)
    {
        if (p.Id != "vmSubnetName") return null;
        var choice = Value("vmSubnet").Length > 0 ? Value("vmSubnet") : "services";
        if (!choice.StartsWith("spare", StringComparison.OrdinalIgnoreCase)) return choice;
        var vm = Parameters.FirstOrDefault(x => x.Id == "vmName");
        return vm is null ? "nome della VM" : Value(vm.Id).Length > 0 ? Value(vm.Id) : Preview(vm) ?? "nome della VM";
    }
    string Hint(ProcedureParameter p) => SubnetNameProposal(p) ?? Preview(p) ?? (p.Id == "region" && projectRegion.Length > 0 ? projectRegion : p.Default is { Length: > 0 } d ? d : !p.Required ? "opzionale" : "");
    // Resource groups never carry a module: the field and the collision advice ("add a module") do not apply to them.
    bool ModuleAllowed(ProcedureParameter p) => procedure is not null && ResourceNaming.RuleFor(procedure.Id, p.Id)?.AllowModule == true;
    string ModuleOf(ProcedureParameter p) => ResourceNaming.EffectiveModule(ResourceNaming.RuleFor(procedure!.Id, p.Id)!, BuildNamingContext(p));
    void SetModule(ProcedureParameter p, string? text) { if (!Locked) modules[p.Id] = text ?? ""; }
    void SetUseModule(ProcedureParameter p, bool use)
    {
        if (Locked || procedure is null) return;
        var rule = ResourceNaming.RuleFor(procedure.Id, p.Id)!;
        if (!use) modules[p.Id] = "";
        else if (rule.ModuleByDefault && !rule.CodeReplacesModule) modules.Remove(p.Id);
        else modules[p.Id] = rule.Role;
    }
    // Optional names that have a naming rule (VNet, gateway, NIC, VM...) live in their own section; required names and resource groups stay in the main list.
    bool namesOpen = true;
    IEnumerable<ProcedureParameter> FormParameters => Parameters.Where(p => !IsProjectContext(p));
    bool IsNameOption(ProcedureParameter p) => procedure is not null && !p.Required && !p.Secret && p.Choices.Count == 0 && p.Browse is null && ResourceNaming.HasRule(procedure.Id, p.Id);
    // Deduce the form from the tags: resources created by Shipyard carry project/module/environment/region (Get-ShipyardTags), so the
    // project's own resources can be found in one query and matched to the empty browse parameters of the open form.
    sealed record TaggedItem(string Name, string Id, string Type, string Module, string Environment, string Region, string Code = "")
    {
        public string ResourceGroup { get { var p = Id.Split('/', StringSplitOptions.RemoveEmptyEntries); var i = Array.FindIndex(p, x => x.Equals("resourceGroups", StringComparison.OrdinalIgnoreCase)); return i >= 0 && i + 1 < p.Length ? p[i + 1] : ""; } }
    }
    static readonly Dictionary<string, string> KindTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["azureIotHub"] = "Microsoft.Devices/IotHubs", ["azureDps"] = "Microsoft.Devices/provisioningServices",
        ["azureManagedIdentity"] = "Microsoft.ManagedIdentity/userAssignedIdentities", ["azureAioInstance"] = "Microsoft.IoTOperations/instances",
        ["azureAdrNamespace"] = "Microsoft.DeviceRegistry/namespaces", ["azureAdrNamespaceId"] = "Microsoft.DeviceRegistry/namespaces",
        ["azureAdrSchemaRegistry"] = "Microsoft.DeviceRegistry/schemaRegistries",
        ["azureVirtualNetwork"] = "Microsoft.Network/virtualNetworks", ["azureVirtualMachine"] = "Microsoft.Compute/virtualMachines"
    };
    // The code (vnetCode, vmCode) typed in the form for this parameter's VNet or VM; empty when the rule has none.
    string CodeOf(ProcedureParameter p) => procedure is not null && ResourceNaming.RuleFor(procedure.Id, p.Id)?.CodeParameter is { } cp ? Value(cp).Trim() : "";
    static TaggedItem ToTagged(ResourceChoice c)
    {
        var p = c.Details.Split(" · ");
        string At(int i) => i < p.Length ? p[i] : "";
        return new(c.Label, c.Value, At(0), At(2), At(3), At(4), At(5));
    }
    async Task DeduceFromTags()
    {
        if (Locked || procedure is null) return;
        if (projectContext.Subscription.Length == 0) { status = "Seleziona prima tenant e subscription del progetto"; return; }
        busy = true; showLog = true; cancellation = new(); status = "Ricerca per tag… segui l'output per autenticarti";
        try
        {
            var query = new Dictionary<string, string> { ["subscriptionId"] = projectContext.Subscription, ["__project"] = Service.CurrentProject.Name };
            if (projectContext.Tenant.Length > 0) query["tenantId"] = projectContext.Tenant;
            var found = await Service.BrowseAsync("azureTagged", query, Log, cancellation.Token);
            status = ApplyTagged(found.Select(ToTagged).ToList());
            status += await DeduceEnrollmentGroup(cancellation.Token);
            showLog = false;
        }
        catch (OperationCanceledException) { status = "Ricerca annullata"; }
        catch (Exception ex) { status = ex.Message; }
        finally { busy = false; cancellation?.Dispose(); cancellation = null; }
    }
    // Enrollment groups live in the DPS data plane (no tags): when the DPS and its resource group are known, list them. With a single group, an empty
    // field - or a saved value that does not exist any more, like a leftover from an earlier test - takes it; several groups are never guessed between.
    async Task<string> DeduceEnrollmentGroup(CancellationToken token)
    {
        var p = Parameters.FirstOrDefault(x => string.Equals(x.Browse, "azureDpsEnrollmentGroup", StringComparison.OrdinalIgnoreCase));
        if (p is null || Value("dpsName").Length == 0 || Value("resourceGroup").Length == 0) return "";
        var query = new Dictionary<string, string> { ["subscriptionId"] = projectContext.Subscription, ["resourceGroup"] = Value("resourceGroup"), ["dpsName"] = Value("dpsName") };
        if (projectContext.Tenant.Length > 0) query["tenantId"] = projectContext.Tenant;
        var groups = await Service.BrowseAsync("azureDpsEnrollmentGroup", query, Log, token);
        var current = Value(p.Id);
        if (current.Length > 0 && groups.Any(g => g.Value.Equals(current, StringComparison.OrdinalIgnoreCase))) return "";
        if (groups.Count == 1) { values[p.Id] = groups[0].Value; validation.Remove(p.Id); return current.Length == 0 ? $" · {p.Label}: {groups[0].Value}" : $" · {p.Label}: «{current}» non esiste, usato {groups[0].Value}"; }
        return groups.Count > 1 ? $" · più enrollment group nel DPS, scegli tu" : "";
    }
    // Fills the empty fields that have exactly one candidate; never overwrites a value and never guesses between several.
    string ApplyTagged(IReadOnlyList<TaggedItem> items)
    {
        if (procedure is null) return "Nessuna procedura aperta";
        static string Norm(string s) => s.Replace(" ", "").ToLowerInvariant();
        // The key is project (the tag query) + type, not the region: an AIO operation in westeurope must find the project's ADR namespace in
        // uksouth (the ADR + IoT Hub preview and AIO have no region in common). The region only breaks ties: among several candidates the
        // ones in the form's region win; when none is there, every region counts.
        var env = EnvironmentToken; var region = Norm(Value("region").Length > 0 ? Value("region") : projectRegion);
        var scope = items.Where(i => env.Length == 0 || i.Environment.Length == 0 || i.Environment.Equals(env, StringComparison.OrdinalIgnoreCase)).ToList();
        bool InRegion(TaggedItem i) => region.Length == 0 || i.Region.Length == 0 || Norm(i.Region) == region;
        List<TaggedItem> PreferRegion(List<TaggedItem> list) => list.Count > 1 && list.Any(InRegion) ? list.Where(InRegion).ToList() : list;
        var filled = new List<string>(); var ambiguous = new List<string>();
        var groupOfResource = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // parameter id -> resource group of the matched resource
        foreach (var p in Parameters.Where(p => !p.Secret && Value(p.Id).Length == 0))
        {
            var kind = ResourceKind(p);
            if (kind is null || !KindTypes.TryGetValue(kind, out var type)) continue;
            var role = ResourceNaming.RuleFor(procedure.Id, p.Id)?.Role ?? "";
            var code = CodeOf(p);
            var candidates = PreferRegion(scope.Where(i => i.Type.Equals(type, StringComparison.OrdinalIgnoreCase) && (i.Module.Length == 0 || role.Length == 0 || i.Module.Equals(role, StringComparison.OrdinalIgnoreCase))
                && (code.Length == 0 || i.Code.Equals(code, StringComparison.OrdinalIgnoreCase))).ToList());
            if (candidates.Count == 1)
            {
                var c = candidates[0];
                values[p.Id] = kind is "azureAdrNamespaceId" or "azureVirtualNetwork" or "azureVirtualMachine" ? c.Id : c.Name;
                validation.Remove(p.Id); groupOfResource[p.Id] = c.ResourceGroup; filled.Add(p.Label);
            }
            else if (candidates.Count > 1) ambiguous.Add(p.Label);
        }
        // Resource groups follow the resources: the ADR group from the namespace, the main one from the other resources (when they agree).
        foreach (var p in Parameters.Where(p => !p.Secret && Value(p.Id).Length == 0 && string.Equals(ResourceKind(p), "azureResourceGroup", StringComparison.OrdinalIgnoreCase)))
        {
            // A VNet or VM resource group is found by its code tag (the code of the form, e.g. hub or web01).
            var code = CodeOf(p);
            if (code.Length > 0)
            {
                var byCode = PreferRegion(scope.Where(i => i.Type.Equals("Microsoft.Resources/resourceGroups", StringComparison.OrdinalIgnoreCase) && i.Code.Equals(code, StringComparison.OrdinalIgnoreCase)).ToList());
                if (byCode.Count == 1) { values[p.Id] = byCode[0].Name; validation.Remove(p.Id); filled.Add(p.Label); continue; }
                if (byCode.Count > 1) { ambiguous.Add(p.Label); continue; }
            }
            var isAdr = p.Id.Equals("adrResourceGroup", StringComparison.OrdinalIgnoreCase);
            var groups = groupOfResource.Where(g => isAdr == (ResourceKind(Parameters.First(x => x.Id == g.Key)) is "azureAdrNamespace" or "azureAdrNamespaceId" or "azureAdrSchemaRegistry")).Select(g => g.Value).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (groups.Count == 1) { values[p.Id] = groups[0]; validation.Remove(p.Id); filled.Add(p.Label); }
            else if (groups.Count > 1) ambiguous.Add(p.Label);
        }
        var message = filled.Count == 0 ? $"Nessun campo dedotto dai tag ({items.Count} risorse del progetto trovate)" : $"Dedotti dai tag: {string.Join(", ", filled)}";
        return ambiguous.Count == 0 ? message : message + $" · più candidati, scegli tu: {string.Join(", ", ambiguous)}";
    }
    // An operation that picks an existing ADR namespace (Hub/DPS linking, certificates) says so up front, with the current choice.
    ProcedureParameter? AdrNamespaceParameter => Parameters.FirstOrDefault(p => string.Equals(p.Browse, "azureAdrNamespace", StringComparison.OrdinalIgnoreCase));
    IEnumerable<ProcedureParameter> MainParameters => FormParameters.Where(p => !IsNameOption(p));
    IEnumerable<ProcedureParameter> NameParameters => FormParameters.Where(IsNameOption);
    string? NameWarning(ProcedureParameter p) => procedure is null || p.Secret ? null : ResourceNaming.Validate(procedure.Id, p.Id, Value(p.Id).Length > 0 ? Value(p.Id) : Preview(p) ?? "");
    // "Usa" freezes the preview into the field, so it no longer follows later changes of region, environment or module.
    void UseSuggestion(ProcedureParameter p) { var s = Preview(p); if (!Locked && s is not null) { SetValue(p.Id, s); status = "Nome fissato nel campo: " + s; } }
    // What actually runs: empty names take their preview. The visible form is left untouched.
    Dictionary<string, string> EffectiveValues()
    {
        var result = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
        // projectName is the open project, but only for procedures that declare it: the service rejects values for unknown parameters
        // (Certificates and the device procedures have none and would fail with "Parametro sconosciuto: projectName").
        if (procedure?.Parameters.Any(p => p.Id.Equals("projectName", StringComparison.OrdinalIgnoreCase)) == true) result["projectName"] = Service.CurrentProject.Name;
        // Never for destructive operations: a delete must name its target explicitly, not pick up a composed name.
        if (Steps.Any(s => s.Destructive)) return result;
        foreach (var p in Parameters.Where(p => Value(p.Id).Length == 0 && IsNamed(p))) if (Preview(p) is { } name) result[p.Id] = name;
        return result;
    }
    // A name that is already in the project inventory for the same kind of resource: the operation would reuse that resource, not create a new one.
    string? Collision(ProcedureParameter p)
    {
        var name = Value(p.Id).Length > 0 ? Value(p.Id) : Preview(p);
        var kind = ResourceKind(p);
        // Reusing an existing resource group is the normal case: never a collision.
        if (name is null || kind is null || !ModuleAllowed(p)) return null;
        var existing = savedResources.FirstOrDefault(r => r.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase) && (r.Label.Equals(name, StringComparison.OrdinalIgnoreCase) || r.Value.Equals(name, StringComparison.OrdinalIgnoreCase) || r.Value.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase)));
        return existing is null ? null : $"«{existing.Label}» esiste già nel progetto: l'operazione lo riuserebbe. Aggiungi o cambia il modulo per un nome diverso.";
    }
    // By default a browse is narrowed to the form's resourceGroup; projects spanning several resource groups can widen it.
    bool browseAllGroups;
    bool CanWidenBrowse => browseParameter is not null && !IsExplorer && Value("resourceGroup").Length > 0
        && browseParameter.Browse is not (null or "azureTenant" or "azureSubscription" or "azureResourceGroup" or "azureLocation" or "azureAdrIotHubPreviewLocation" or "azureSubnet" or "azureVmSize" or "azureVmImage" or "wslDistribution" or "configurationCertificate" or "azureDpsEnrollmentGroup");
    async Task ToggleBrowseAllGroups() { if (Locked || browseParameter is null) return; var p = browseParameter; browseAllGroups = !browseAllGroups; await Browse(p); }
    void CloseBrowse() { browseParameter = null; choices = []; browseAllGroups = false; }
    void Pick(ResourceChoice choice)
    {
        if (Locked || browseParameter is null || IsExplorer) return;
        if (browseParameter.Id == ProjectRegionBrowseId) { CloseBrowse(); ApplyProjectRegion(choice.Value); return; }
        if (browseParameter.Id == ProjectTenantBrowseId) { CloseBrowse(); ApplyContext(projectContext with { Tenant = choice.Value, TenantName = choice.Label }); return; }
        if (browseParameter.Id == ProjectSubscriptionBrowseId) { CloseBrowse(); ApplyContext(projectContext with { Subscription = choice.Value, SubscriptionName = choice.Label }); return; }
        SetValue(browseParameter.Id, choice.Value); CloseBrowse();
    }
    static string? ResourceKind(ProcedureParameter p) => p.Browse ?? p.Id.ToLowerInvariant() switch
    {
        "resourcegroup" or "adrresourcegroup" => "azureResourceGroup",
        "iothubname" or "hubname" => "azureIotHub",
        "dpsname" => "azureDps",
        "enrollmentgroupid" or "enrollmentid" => "azureDpsEnrollmentGroup",
        "vnetid" or "virtualnetworkid" => "azureVirtualNetwork",
        "vmresourceid" => "azureVirtualMachine",
        "secretsidentity" or "opsidentity" or "managedidentityname" or "identityname" => "azureManagedIdentity",
        "namespacename" => "azureAdrNamespace",
        "namespaceresourceid" => "azureAdrNamespaceId",
        "schemaregistry" => "azureAdrSchemaRegistry",
        "instancename" or "aioinstancename" => "azureAioInstance",
        _ => null
    };
    bool Validate()
    {
        var missingContext = Parameters.Where(p => IsProjectContext(p) && p.Id != "projectName" && p.Required && string.IsNullOrWhiteSpace(Value(p.Id))).Select(p => p.Label).ToList();
        validation = Parameters.Where(p => !IsProjectContext(p) && p.Required && string.IsNullOrWhiteSpace(Value(p.Id)) && Preview(p) is null).Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (missingContext.Count > 0) { status = "Imposta nel contesto Azure del progetto: " + string.Join(", ", missingContext); return false; }
        if (validation.Count > 0) { status = "Completa i campi obbligatori prima di eseguire"; return false; }
        return procedure is not null && Steps.Count > 0;
    }
    RunSnapshot Capture(bool dry)
    {
        // Clone mutable manifest/list metadata too, not just the parameter dictionary.
        var p = procedure!;
        ProcedureStep CloneStep(ProcedureStep s) => new() { Id = s.Id, Name = s.Name, Description = s.Description, Script = s.Script, ExpectedResult = s.ExpectedResult, Tips = [.. s.Tips], Arguments = [.. s.Arguments], Parameters = [.. s.Parameters], DependsOn = [.. s.DependsOn], Optional = s.Optional, Destructive = s.Destructive };
        var copy = new ProcedureManifest { Id = p.Id, Name = p.Name, Description = p.Description, Technology = p.Technology, ManifestPath = p.ManifestPath, Documentation = p.Documentation, Order = p.Order, Preamble = [.. p.Preamble], Operations = p.Operations.Select(o => new ProcedureOperation { Id = o.Id, Name = o.Name, Description = o.Description, ExpectedResult = o.ExpectedResult, Tips = [.. o.Tips], Actions = [.. o.Actions], Destructive = o.Destructive }).ToList(), Steps = p.Steps.Select(CloneStep).ToList(), Parameters = p.Parameters.Select(x => new ProcedureParameter { Id = x.Id, Label = x.Label, EnvironmentVariable = x.EnvironmentVariable, Description = x.Description, Default = x.Default, Required = x.Required, Secret = x.Secret, AlwaysPrompt = x.AlwaysPrompt, Browse = x.Browse, Choices = [.. x.Choices], When = x.When is null ? null : new ParameterCondition { Parameter = x.When.Parameter, Value = x.When.Value } }).ToList() };
        return new(Service.CurrentProject, copy, Array.AsReadOnly(Steps.Select(CloneStep).ToArray()), new ReadOnlyDictionary<string, string>(EffectiveValues()), dry);
    }
    async Task Run(bool dry)
    {
        if (Locked || !Validate()) return;
        var snapshot = Capture(dry);
        if (!dry && snapshot.Steps.Any(s => s.Destructive)) { confirmation = snapshot; status = "In attesa di conferma · contesto bloccato"; return; }
        await Execute(snapshot);
    }
    void CancelConfirmation() { confirmation = null; status = "Esecuzione annullata"; }
    async Task ConfirmRun() { var snapshot = confirmation; confirmation = null; if (snapshot is not null) await Execute(snapshot); }
    async Task Execute(RunSnapshot snapshot)
    {
        if (Service.CurrentProject != snapshot.Project) { status = "Progetto cambiato · esecuzione annullata, riconfermare"; return; }
        busy = true; showLog = true; cancellation = new(); status = snapshot.Dry ?"Simulazione…" : "In esecuzione…";
        try { var code = await Service.ExecuteAsync(snapshot.Procedure, snapshot.Steps, snapshot.Values, snapshot.Dry, Log, cancellation.Token); status = code == 0 ? "Completato" : $"Interrotto · exit code {code}"; }
        catch (OperationCanceledException) { status = "Annullato: le risorse già create restano in Azure"; }
        catch (Exception ex) { status = ex.Message; }
        // Operations register the resources they create or reuse in the project inventory: show them right away.
        finally { busy = false; cancellation.Dispose(); cancellation = null; try { savedResources = Inventory.Load(Service.CurrentProject); } catch (Exception ex) { status = ex.Message; } }
    }
    public void Dispose() { disposed = true; cancellation?.Cancel(); }
}

