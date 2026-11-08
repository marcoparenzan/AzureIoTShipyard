namespace AzureIoTShipyard.Desktop.Core;

public sealed record ProjectInfo(string Name, string Path);
public sealed record ResourceChoice(string Label, string Value, string Details = "");
public interface IDesktopService
{
    string ConfigurationRoot { get; }
    ProjectInfo CurrentProject { get; }
    IReadOnlyList<ProjectInfo> Projects { get; }
    IReadOnlyList<ProcedureManifest> Procedures { get; }
    ProjectInfo CreateProject(string name);
    /// <summary>Region di default del progetto; vuota = nessuna. Ogni operazione puo' sovrascriverla.</summary>
    string ProjectRegion => "";
    ShellLayout Layout => ShellLayout.Default;
    void SaveLayout(ShellLayout layout) { }
    void SetProjectRegion(string? region) { }
    /// <summary>Tenant, subscription e ambiente del progetto, condivisi da tutte le procedure. Cambiando il tenant la subscription viene azzerata.</summary>
    ProjectContext ProjectContext => new();
    void SetProjectContext(ProjectContext context) { }
    void SelectProject(string name);
    Dictionary<string, string> LoadValues(ProcedureManifest procedure);
    void SaveValues(ProcedureManifest procedure, IReadOnlyDictionary<string, string> values);
    IReadOnlyList<ProcedureStep> ExpandSteps(ProcedureManifest procedure, IEnumerable<string> ids);
    Task<IReadOnlyList<ResourceChoice>> BrowseAsync(string kind, IReadOnlyDictionary<string,string> values, Action<string> log, CancellationToken token);
    Task<int> ExecuteAsync(ProcedureManifest procedure, IReadOnlyList<ProcedureStep> steps, IReadOnlyDictionary<string,string> values, bool dryRun, Action<string> log, CancellationToken token);
    string ExportManualScript(ProcedureManifest procedure, IReadOnlyList<ProcedureStep> steps, IReadOnlyDictionary<string,string> values);
}

/// <summary>Window layout preferences, stored per user in desktop-state.json (not per project).</summary>
/// <param name="SidebarCollapsed">The procedure list is reduced to a narrow rail.</param>
/// <param name="LogHeight">Height in pixels of the output panel when expanded.</param>
/// <param name="LogCollapsed">The output panel shows only its title bar.</param>
public sealed record ShellLayout(bool SidebarCollapsed = false, int LogHeight = ShellLayout.DefaultLogHeight, bool LogCollapsed = false)
{
    public const int DefaultLogHeight = 224, MinLogHeight = 96, MaxLogHeight = 640;
    public static ShellLayout Default { get; } = new();
    /// <summary>Clamps values read from disk or from the UI: a hand-edited file can never produce an unusable window.</summary>
    public static ShellLayout Normalize(ShellLayout? value)
        => value is null ? Default : value with { LogHeight = Math.Clamp(value.LogHeight, MinLogHeight, MaxLogHeight) };
}
