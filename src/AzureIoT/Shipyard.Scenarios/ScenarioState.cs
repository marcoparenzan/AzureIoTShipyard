using System.Text.Json;

namespace Shipyard.Scenarios;

/// <summary>What earlier scenarios left behind: which credential folder is current, which is older or revoked.</summary>
public sealed class ScenarioState
{
    /// <summary>Folder (relative to the project) of the current operational credential.</summary>
    public string? Current { get; set; }

    /// <summary>Folder of the one before it.</summary>
    public string? Previous { get; set; }

    /// <summary>Folder of a credential that was revoked.</summary>
    public string? Revoked { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Reads <c>state.json</c>, or an empty state.</summary>
    public static ScenarioState Load(string folder)
    {
        var path = Path.Combine(folder, "state.json");
        return File.Exists(path) ? JsonSerializer.Deserialize<ScenarioState>(File.ReadAllText(path), Json)! : new ScenarioState();
    }

    /// <summary>Writes <c>state.json</c>.</summary>
    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "state.json"), JsonSerializer.Serialize(this, Json));
    }
}
