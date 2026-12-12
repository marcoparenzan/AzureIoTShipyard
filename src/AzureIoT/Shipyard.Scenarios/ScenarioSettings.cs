using System.Text.Json;
using System.Text.RegularExpressions;

namespace Shipyard.Scenarios;

/// <summary>The Azure names a scenario project works on. Saved outside the repositories.</summary>
public sealed partial record ScenarioSettings
{
    /// <summary>Subscription id.</summary>
    public string SubscriptionId { get; init; } = "";

    /// <summary>Resource group.</summary>
    public string ResourceGroup { get; init; } = "";

    /// <summary>IoT Hub name.</summary>
    public string HubName { get; init; } = "";

    /// <summary>Device Provisioning Service name.</summary>
    public string DpsName { get; init; } = "";

    /// <summary>ADR namespace.</summary>
    public string AdrNamespace { get; init; } = "";

    /// <summary>ADR issuing certificate authority.</summary>
    public string IssuingCa { get; init; } = "";

    /// <summary>ADR certificate policy.</summary>
    public string CertificatePolicy { get; init; } = "";

    /// <summary>Region of the infrastructure created by S0. ADR, DPS and hub must share it.</summary>
    public string Location { get; init; } = "uksouth";

    /// <summary>Prefix of everything the scenarios create, so that teardown only removes their own things.</summary>
    public string NamePrefix { get; init; } = "shy";

    /// <summary>Device fleet: one bootstrap CA and one enrollment group per fleet.</summary>
    public string Group { get; init; } = "robots";

    /// <summary>Fabric workspace (display name) used by S15; empty when Fabric is not used.</summary>
    public string? FabricWorkspace { get; init; }

    /// <summary>Event Grid namespace used by S11; default <c>{adrNamespace}-eg</c>.</summary>
    public string? EventGridName { get; init; }

    /// <summary>Optional <c>AZURE_CONFIG_DIR</c> for the Azure CLI sign-in (for example one with MFA).</summary>
    public string? AzureConfigDir { get; init; }

    /// <summary>Name of the CA certificate on DPS.</summary>
    public string CaName => $"{NamePrefix}-ca-{Group}";

    /// <summary>Name of the enrollment group.</summary>
    public string GroupId => $"{NamePrefix}-group-{Group}";

    /// <summary>Registration id of the scenario device.</summary>
    public string DeviceId => $"{NamePrefix}-{Group}-01";

    /// <summary>The hub host name.</summary>
    public string HubHost => $"{HubName}.azure-devices.net";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, IgnoreReadOnlyProperties = true };

    /// <summary>The names that are still empty or not valid.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        foreach (var (name, value) in new[] { ("subscriptionId", SubscriptionId), ("resourceGroup", ResourceGroup), ("hubName", HubName), ("dpsName", DpsName), ("adrNamespace", AdrNamespace), ("issuingCa", IssuingCa), ("certificatePolicy", CertificatePolicy) })
        {
            if (string.IsNullOrWhiteSpace(value))
                problems.Add($"{name} is missing");
        }

        if (!SafeName().IsMatch(NamePrefix))
            problems.Add("namePrefix must be 2-10 lowercase letters or digits");
        if (!SafeName().IsMatch(Group))
            problems.Add("group must be 2-10 lowercase letters or digits");
        return problems;
    }

    /// <summary>Returns a copy with <c>key=value</c> changes; keys are the property names, ignoring case.</summary>
    public ScenarioSettings With(IEnumerable<KeyValuePair<string, string>> values)
    {
        var node = JsonSerializer.SerializeToNode(this, Json)!.AsObject();
        foreach (var (key, value) in values)
        {
            var property = typeof(ScenarioSettings).GetProperties().FirstOrDefault(p => p.CanWrite && p.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
                           ?? throw new ArgumentException($"Unknown setting '{key}'.");
            node[JsonNamingPolicy.CamelCase.ConvertName(property.Name)] = value;
        }

        return node.Deserialize<ScenarioSettings>(Json)!;
    }

    /// <summary>The folder of a project: <c>{configRoot}/scenarios/{project}</c>.</summary>
    public static string Folder(string configRoot, string project) =>
        SafeProject().IsMatch(project) ? Path.Combine(configRoot, "scenarios", project) : throw new ArgumentException($"Invalid project name '{project}'.");

    /// <summary>Loads <c>settings.json</c> of a project folder.</summary>
    public static ScenarioSettings Load(string folder)
    {
        var path = Path.Combine(folder, "settings.json");
        if (!File.Exists(path))
            throw new FileNotFoundException($"No settings in {path}. Create them with 'scenario init'.", path);
        return JsonSerializer.Deserialize<ScenarioSettings>(File.ReadAllText(path), Json)!;
    }

    /// <summary>Writes <c>settings.json</c>.</summary>
    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "settings.json"), JsonSerializer.Serialize(this, Json));
    }

    [GeneratedRegex("^[a-z0-9]{2,10}$")]
    private static partial Regex SafeName();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$")]
    private static partial Regex SafeProject();
}
