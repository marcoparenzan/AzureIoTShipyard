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
    void SelectProject(string name);
    Dictionary<string, string> LoadValues(ProcedureManifest procedure);
    void SaveValues(ProcedureManifest procedure, IReadOnlyDictionary<string, string> values);
    IReadOnlyList<ProcedureStep> ExpandSteps(ProcedureManifest procedure, IEnumerable<string> ids);
    Task<IReadOnlyList<ResourceChoice>> BrowseAsync(string kind, IReadOnlyDictionary<string,string> values, Action<string> log, CancellationToken token);
    Task<int> ExecuteAsync(ProcedureManifest procedure, IReadOnlyList<ProcedureStep> steps, IReadOnlyDictionary<string,string> values, bool dryRun, Action<string> log, CancellationToken token);
    string ExportManualScript(ProcedureManifest procedure, IReadOnlyList<ProcedureStep> steps, IReadOnlyDictionary<string,string> values);
}
