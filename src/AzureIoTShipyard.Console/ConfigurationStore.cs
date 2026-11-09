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
        "tenantId", "subscriptionId", "projectName", "environment", "environmentKey"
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

    // La region e' una proprieta' del progetto (Global["region"]) ma ogni procedura puo' sovrascriverla: non finisce ne' in Global ne in Shared quando viene salvata da una procedura.
    public const string ProjectRegionKey = "region";

    public string GetProjectRegion() => Read().Global.GetValueOrDefault(ProjectRegionKey, "");

    // Tenant e subscription sono contesto di progetto: stesse chiavi Global e variabili Shared che usano i parametri delle procedure,
    // cosi' ogni procedura li vede senza ripeterli. Cambiare tenant invalida la subscription (appartiene a un tenant).
    public ProjectContext GetProjectContext()
    {
        var global = Read().Global;
        string Get(string key) => global.GetValueOrDefault(key, "");
        return new ProjectContext(Get("tenantId"), Get("subscriptionId"), Get("environment"), Get("environmentKey"), Get("tenantName"), Get("subscriptionName"));
    }

    public void SetProjectContext(ProjectContext context)
    {
        var document = Read();
        void Apply(string key, string env, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) { document.Global.Remove(key); document.Shared.Remove(env); }
            else { document.Global[key] = value.Trim(); document.Shared[env] = value.Trim(); }
        }
        Apply("tenantId", "SHIPYARD_TENANT_ID", context.Tenant);
        Apply("subscriptionId", "SHIPYARD_SUBSCRIPTION_ID", context.Subscription);
        Apply("environment", "SHIPYARD_ENVIRONMENT", context.Environment);
        // La chiave personalizzata ha senso solo con ambiente custom.
        Apply("environmentKey", "SHIPYARD_ENVIRONMENT_KEY", string.Equals(context.Environment, "custom", StringComparison.OrdinalIgnoreCase) ? context.EnvironmentKey : "");
        // Nomi di visualizzazione: solo Global, mai variabili condivise; senza il relativo id non hanno senso.
        void Label(string key, string? id, string? name)
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) document.Global.Remove(key);
            else document.Global[key] = name.Trim();
        }
        Label("tenantName", context.Tenant, context.TenantName);
        Label("subscriptionName", context.Subscription, context.SubscriptionName);
        Write(document);
    }

    public void SetProjectRegion(string? region)
    {
        var document = Read();
        if (string.IsNullOrWhiteSpace(region)) document.Global.Remove(ProjectRegionKey);
        else document.Global[ProjectRegionKey] = region.Trim();
        Write(document);
    }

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
            if (parameter.Id.Equals(ProjectRegionKey, StringComparison.OrdinalIgnoreCase)) continue;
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
            if (parameters.TryGetValue(pair.Key, out var scoped) && scoped.Id.Equals(ProjectRegionKey, StringComparison.OrdinalIgnoreCase))
            {
                // Override per procedura; vuoto = eredita la region del progetto.
                if (string.IsNullOrWhiteSpace(pair.Value) || pair.Value.Trim().Equals(document.Global.GetValueOrDefault(ProjectRegionKey, ""), StringComparison.OrdinalIgnoreCase)) procedureValues.Remove(scoped.Id);
                else procedureValues[scoped.Id] = pair.Value.Trim();
                continue;
            }
            if (!parameters.TryGetValue(pair.Key, out var parameter) || parameter.Secret || string.IsNullOrWhiteSpace(pair.Value)) continue;
            document.Shared[parameter.EnvironmentVariable] = pair.Value;
            if (GlobalParameterIds.Contains(pair.Key)) document.Global[pair.Key] = pair.Value;
            else procedureValues[pair.Key] = pair.Value;
        }

        Write(document);
    }

    private void Write(ConfigurationDocument document)
    {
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
        // Windows: the S:\ drive when present; otherwise (and elsewhere) the per-user profile.
        return OperatingSystem.IsWindows() && Directory.Exists(@"S:\")
            ? @"S:\"
            : OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AzureIoTShipyard")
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
