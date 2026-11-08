using AzureIoTShipyard.Desktop.Core;
using Microsoft.AspNetCore.Components;
using System.Collections.ObjectModel;

namespace AzureIoTShipyard.Desktop.Components;

public partial class Workspace
{
    ProcedureManifest? procedure;
    HashSet<string> selected = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, string> baseline = new(StringComparer.OrdinalIgnoreCase);
    HashSet<string> baselineSteps = new(StringComparer.OrdinalIgnoreCase);
    HashSet<string> validation = new(StringComparer.OrdinalIgnoreCase);
    List<string> logs = [];
    string newProject = "", status = "Pronto", search = "", procedureSearch = "", resourceKind = "azureResources";
    bool busy, disposed, showPrerequisites;
    string explorerVnetId = "";
    int projectSelectionVersion;
    bool Locked => busy || confirmation is not null || pendingNavigation is not null;
    CancellationTokenSource? cancellation;
    ProcedureParameter? browseParameter;
    IReadOnlyList<ResourceChoice> choices = [];
    IReadOnlyList<SavedResource> savedResources = [];
    Dictionary<string, string> resourceTargets = [];
    Action? pendingNavigation;
    string navigationDestination = "";
    RunSnapshot? confirmation;
    sealed record RunSnapshot(ProjectInfo Project, ProcedureManifest Procedure, IReadOnlyList<ProcedureStep> Steps, IReadOnlyDictionary<string, string> Values, bool Dry);

    IEnumerable<ProcedureManifest> FilteredProcedures => Service.Procedures.Where(p => (p.Name + " " + p.Description + " " + p.Technology).Contains(procedureSearch, StringComparison.OrdinalIgnoreCase));
    IEnumerable<ResourceChoice> FilteredChoices => choices.Where(c => (c.Label + c.Value + c.Details).Contains(search, StringComparison.OrdinalIgnoreCase));
    bool IsExplorer => browseParameter?.Id == "__explore";
    IReadOnlyList<ProcedureStep> Steps => procedure is null ? [] : Service.ExpandSteps(procedure, selected);
    IEnumerable<ProcedureParameter> Parameters => procedure is null ? [] : procedure.Parameters.Where(p => (Steps.SelectMany(s => s.Parameters).Contains(p.Id, StringComparer.OrdinalIgnoreCase) || p.Id is "tenantId" or "subscriptionId") && (p.When is null || string.Equals(Value(p.When.Parameter), p.When.Value, StringComparison.OrdinalIgnoreCase)));
    bool Dirty => !selected.SetEquals(baselineSteps) || values.Any(v => v.Value != baseline.GetValueOrDefault(v.Key, "")) || baseline.Any(v => v.Value != Value(v.Key));
    bool IsDependency(string id) => !selected.Contains(id) && Steps.Any(s => s.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    protected override void OnInitialized()
    {
        Safe(() => { LoadInventory(); if (Service.Procedures.Count > 0) LoadProcedure(Service.Procedures[0]); else status = "Catalogo vuoto"; });
    }
    void LoadInventory() { savedResources = Inventory.Load(Service.CurrentProject); resourceTargets.Clear(); explorerVnetId = ""; }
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
        selected = item.Steps.Where(s => !s.Optional && !s.Destructive).Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        validation.Clear(); resourceTargets.Clear(); MarkClean();
    }
    void Choose(ProcedureManifest item)
    {
        if (Locked || procedure == item) return;
        Navigate(item.Name, () => { LoadProcedure(item); status = "Procedura caricata"; });
    }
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
    static bool IsAzureResource(ProcedureParameter p) => AzureResourceIds.Contains(p.Id) || (p.Browse?.StartsWith("azure", StringComparison.OrdinalIgnoreCase) == true && p.Browse.ToLowerInvariant() is not ("azuretenant" or "azuresubscription" or "azurelocation" or "azureadriothubpreviewlocation"));
    void SetValue(string id, string? value)
    {
        if (Locked) return;
        var next = value ?? "";
        var old = Value(id);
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
            resourceTargets.Clear(); status = "Contesto cambiato · riconfermare le risorse dipendenti";
        }
    }
    void Safe(Action action) { try { action(); } catch (Exception ex) { status = ex.Message; } }
    void Navigate(string destination, Action action)
    {
        if (Locked) return;
        if (Dirty) { pendingNavigation = action; navigationDestination = destination; status = "Modifiche non salvate"; }
        else Safe(action);
    }
    void CreateProject()
    {
        if (Locked) return;
        var destination = newProject.Trim();
        if (destination.Length == 0) { status = "Inserisci il nome del nuovo progetto"; return; }
        Navigate("Nuovo progetto: " + destination, () => { Service.CreateProject(destination); Service.SelectProject(destination); newProject = ""; ReloadProject(); status = "Progetto creato"; });
    }
    void ChangeProject(ChangeEventArgs e)
    {
        var destination = e.Value?.ToString();
        if (Locked || string.IsNullOrEmpty(destination) || destination == Service.CurrentProject.Name) return;
        projectSelectionVersion++; // Restore the controlled select while a navigation guard is pending.
        Navigate("Progetto: " + destination, () => { Service.SelectProject(destination); ReloadProject(); status = "Progetto caricato"; });
    }
    void ReloadProject() { CloseBrowse(); LoadInventory(); if (procedure is not null) LoadProcedure(procedure); else { values.Clear(); selected.Clear(); MarkClean(); } }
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
    void Export() { if (!Locked && procedure is not null) Safe(() => status = "Script: " + Service.ExportManualScript(procedure, Steps, new Dictionary<string, string>(values))); }
    void Log(string line) { if (disposed) return; _ = InvokeAsync(() => { if (disposed) return; logs.Add(line); if (logs.Count > 2000) logs.RemoveRange(0, logs.Count - 2000); StateHasChanged(); }); }
    Task ExploreResources() => Browse(new ProcedureParameter { Id = "__explore", Label = "Risorse del progetto", EnvironmentVariable = "", Browse = resourceKind });
    async Task Browse(ProcedureParameter p)
    {
        if (Locked) return;
        busy = true; cancellation = new(); status = "Ricerca risorse… controlla il log per autenticarti";
        try { var browseValues = new Dictionary<string,string>(values); if(p.Id == "__explore" && p.Browse == "azureSubnet") browseValues["vnetId"] = explorerVnetId; choices = await Service.BrowseAsync(p.Browse!, browseValues, Log, cancellation.Token); browseParameter = p; search = ""; status = $"{choices.Count} risorse trovate"; }
        catch (OperationCanceledException) { status = "Ricerca annullata"; }
        catch (Exception ex) { status = ex.Message; }
        finally { busy = false; cancellation.Dispose(); cancellation = null; }
    }
    void CloseBrowse() { browseParameter = null; choices = []; }
    void Pick(ResourceChoice choice) { if (Locked || browseParameter is null || IsExplorer) return; SetValue(browseParameter.Id, choice.Value); CloseBrowse(); }
    void SaveResource(ResourceChoice choice)
    {
        if (Locked || browseParameter is null || browseParameter.Secret) return;
        Safe(() => { Inventory.Save(Service.CurrentProject, browseParameter.Browse!, choice); LoadInventory(); status = "Risorsa aggiunta al progetto locale"; });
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
        "instancename" or "aioinstancename" => "azureAioInstance",
        _ => null
    };
    IEnumerable<ProcedureParameter> CompatibleParameters(string kind) => Parameters.Where(p => !p.Secret && string.Equals(ResourceKind(p), kind, StringComparison.OrdinalIgnoreCase));
    string Target(string key) => resourceTargets.GetValueOrDefault(key, "");
    bool CanUse(SavedResource resource) => CompatibleParameters(resource.Kind).Any(p => p.Id == Target(resource.Key));
    void UseResource(SavedResource resource) { if (Locked || !CanUse(resource)) return; SetValue(Target(resource.Key), resource.Value); status = "Risorsa assegnata al parametro selezionato"; }
    void RemoveResource(SavedResource resource) { if (!Locked) Safe(() => { Inventory.Remove(Service.CurrentProject, resource.Key); LoadInventory(); status = "Riferimento rimosso solo dal progetto locale · nessuna risorsa Azure eliminata"; }); }

    bool Validate()
    {
        validation = Parameters.Where(p => p.Required && string.IsNullOrWhiteSpace(Value(p.Id))).Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (validation.Count > 0) { status = "Completa i campi obbligatori prima di eseguire"; return false; }
        return procedure is not null && Steps.Count > 0;
    }
    RunSnapshot Capture(bool dry)
    {
        // Clone mutable manifest/list metadata too, not just the parameter dictionary.
        var p = procedure!;
        ProcedureStep CloneStep(ProcedureStep s) => new() { Id = s.Id, Name = s.Name, Description = s.Description, Script = s.Script, ExpectedResult = s.ExpectedResult, Tips = [.. s.Tips], Arguments = [.. s.Arguments], Parameters = [.. s.Parameters], DependsOn = [.. s.DependsOn], Optional = s.Optional, Destructive = s.Destructive };
        var copy = new ProcedureManifest { Id = p.Id, Name = p.Name, Description = p.Description, Technology = p.Technology, ManifestPath = p.ManifestPath, Documentation = p.Documentation, Steps = p.Steps.Select(CloneStep).ToList(), Parameters = p.Parameters.Select(x => new ProcedureParameter { Id = x.Id, Label = x.Label, EnvironmentVariable = x.EnvironmentVariable, Description = x.Description, Default = x.Default, Required = x.Required, Secret = x.Secret, AlwaysPrompt = x.AlwaysPrompt, Browse = x.Browse, Choices = [.. x.Choices], When = x.When is null ? null : new ParameterCondition { Parameter = x.When.Parameter, Value = x.When.Value } }).ToList() };
        return new(Service.CurrentProject, copy, Array.AsReadOnly(Steps.Select(CloneStep).ToArray()), new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase)), dry);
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
        busy = true; cancellation = new(); status = snapshot.Dry ? "Simulazione…" : "In esecuzione…";
        try { var code = await Service.ExecuteAsync(snapshot.Procedure, snapshot.Steps, snapshot.Values, snapshot.Dry, Log, cancellation.Token); status = code == 0 ? "Completato" : $"Interrotto · exit code {code}"; }
        catch (OperationCanceledException) { status = "Annullato: le risorse già create restano in Azure"; }
        catch (Exception ex) { status = ex.Message; }
        finally { busy = false; cancellation.Dispose(); cancellation = null; }
    }
    public void Dispose() { disposed = true; cancellation?.Cancel(); }
}
