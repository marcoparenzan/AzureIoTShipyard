using System.Text.Json;

namespace AzureIoTShipyard;

/// <summary>
/// Persiste default non segreti fuori dal repository e condivide valori fra
/// procedure attraverso il nome della variabile d'ambiente.
/// </summary>
public sealed class ConfigurationStore
{
    public const string EnvironmentVariable = "AZURE_IOT_SHIPYARD_CONFIG_PATH";
    private static readonly HashSet<string> GlobalParameterIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "tenantId", "subscriptionId", "region", "projectName", "environment", "environmentKey"
    };
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _settingsPath;

    public ConfigurationStore(string rootPath)
    {
        // La normalizzazione iniziale evita che processi figli e browser locali
        // interpretino in modo diverso path relativi.
        RootPath = Path.GetFullPath(rootPath);
        _settingsPath = Path.Combine(RootPath, "settings.json");
        Directory.CreateDirectory(RootPath);
        Directory.CreateDirectory(Path.Combine(RootPath, "logs"));
        Directory.CreateDirectory(Path.Combine(RootPath, "certificates"));
    }

    public string RootPath { get; }

    public IReadOnlyDictionary<string, string> Load(ProcedureManifest procedure)
    {
        // Precedenza: globali, valori procedura e infine Shared. Shared prevale
        // per mantenere coerente la stessa risorsa fra procedure diverse.
        var document = Read();
        var result = new Dictionary<string, string>(document.Global, StringComparer.OrdinalIgnoreCase);
        if (document.Procedures.TryGetValue(procedure.Id, out var values))
        {
            foreach (var pair in values) result[pair.Key] = pair.Value;
        }
        // La variabile d'ambiente e' il contratto fra procedure. Se ADR e IoT
        // Hub usano SHIPYARD_ADR_POLICY_NAME devono vedere lo stesso ultimo
        // valore, anche se i rispettivi ID sono salvati in sezioni diverse.
        foreach (var parameter in procedure.Parameters)
        {
            if (document.Shared.TryGetValue(parameter.EnvironmentVariable, out var sharedValue))
                result[parameter.Id] = sharedValue;
        }
        return result;
    }

    public void Save(ProcedureManifest procedure, IReadOnlyDictionary<string, string> values)
    {
        var document = Read();
        document.Version = 2;
        if (!document.Procedures.TryGetValue(procedure.Id, out var procedureValues))
        {
            procedureValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            document.Procedures[procedure.Id] = procedureValues;
        }

        // I valori secret e vuoti non raggiungono mai settings.json.
        var parameters = procedure.Parameters.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in values)
        {
            if (!parameters.TryGetValue(pair.Key, out var parameter) || parameter.Secret || string.IsNullOrWhiteSpace(pair.Value)) continue;
            document.Shared[parameter.EnvironmentVariable] = pair.Value;
            if (GlobalParameterIds.Contains(pair.Key)) document.Global[pair.Key] = pair.Value;
            else procedureValues[pair.Key] = pair.Value;
        }

        // Scrittura temp + replace limita il rischio di lasciare JSON troncato.
        var tempPath = _settingsPath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(document, JsonOptions));
        File.Move(tempPath, _settingsPath, true);
    }

    public static string ResolvePath(string? commandLinePath)
    {
        // La precedenza e parte del contratto documentato della CLI.
        if (!string.IsNullOrWhiteSpace(commandLinePath)) return commandLinePath;
        var environmentPath = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environmentPath)) return environmentPath;
        return OperatingSystem.IsWindows()
            ? @"D:\Configurations\AzureIoTShipyard"
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "AzureIoTShipyard");
    }

    private ConfigurationDocument Read()
    {
        // Un file assente rappresenta una configurazione nuova; un file presente
        // ma corrotto deve invece fallire esplicitamente.
        if (!File.Exists(_settingsPath)) return new ConfigurationDocument();
        try
        {
            return JsonSerializer.Deserialize<ConfigurationDocument>(File.ReadAllText(_settingsPath), JsonOptions)
                ?? new ConfigurationDocument();
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Configurazione JSON non valida: {_settingsPath}", exception);
        }
    }

    private sealed class ConfigurationDocument
    {
        public int Version { get; set; } = 2;
        public Dictionary<string, string> Global { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Shared { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, Dictionary<string, string>> Procedures { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
