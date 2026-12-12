using Shipyard.Scenarios;

namespace AzureIoTShipyard.Desktop.Core;

/// <summary>One scenario as the page shows it.</summary>
public sealed record ScenarioInfo(string Id, string Title, IReadOnlyList<string> Steps, bool Destructive);

/// <summary>The REST scenarios for the desktop page.</summary>
public interface IScenarioService
{
    IReadOnlyList<ScenarioInfo> Scenarios { get; }

    /// <summary>True while a run is in progress (the app must not close).</summary>
    bool IsRunning { get; }

    /// <summary>The settings of a scenario project; defaults when it does not exist yet.</summary>
    IReadOnlyDictionary<string, string> LoadSettings(string project);

    /// <summary>Saves the settings and returns what is still missing or not valid.</summary>
    IReadOnlyList<string> SaveSettings(string project, IReadOnlyDictionary<string, string> values);

    /// <summary>Runs the scenarios; returns the number of failed verifications.</summary>
    Task<int> RunAsync(string project, IReadOnlyList<string> ids, Action<string> log, CancellationToken ct);
}

/// <summary>Projects live in <c>{configRoot}/scenarios</c>, shared with the console command.</summary>
public sealed class ScenarioService(string configurationRoot) : IScenarioService
{
    private int _running;

    public IReadOnlyList<ScenarioInfo> Scenarios { get; } =
        [.. ScenarioCatalog.All.Select(s => new ScenarioInfo(s.Id, s.Title, s.Steps, ScenarioRunner.IsDestructive(s.Id)))];

    public bool IsRunning => _running > 0;

    private string Folder(string project) => ScenarioSettings.Folder(configurationRoot, project);

    private ScenarioSettings Current(string project) =>
        File.Exists(Path.Combine(Folder(project), "settings.json")) ? ScenarioSettings.Load(Folder(project)) : new ScenarioSettings();

    public IReadOnlyDictionary<string, string> LoadSettings(string project)
    {
        var settings = Current(project);
        return typeof(ScenarioSettings).GetProperties().Where(p => p.CanWrite && p.PropertyType == typeof(string))
            .ToDictionary(p => char.ToLowerInvariant(p.Name[0]) + p.Name[1..], p => (string?)p.GetValue(settings) ?? "");
    }

    public IReadOnlyList<string> SaveSettings(string project, IReadOnlyDictionary<string, string> values)
    {
        var updated = Current(project).With(values);
        updated.Save(Folder(project));
        return updated.Problems();
    }

    public async Task<int> RunAsync(string project, IReadOnlyList<string> ids, Action<string> log, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
            throw new InvalidOperationException("Uno scenario è già in esecuzione.");
        try
        {
            // Off the UI thread: the CLI token provider and the PKI work block.
            return await Task.Run(() => ScenarioRunner.RunAsync(Folder(project), ids, log, ct: ct), ct);
        }
        finally
        {
            _running = 0;
        }
    }
}
