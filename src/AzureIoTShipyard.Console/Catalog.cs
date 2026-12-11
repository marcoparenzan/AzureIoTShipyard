using System.Text.Json;

namespace AzureIoTShipyard;

/// <summary>
/// Scopre i manifest procedure.json e ne valida il contratto prima che la UI
/// mostri procedure non eseguibili o potenzialmente incoerenti.
/// </summary>
public sealed class ProcedureCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public ProcedureCatalog(string rootDirectory)
    {
        RootDirectory = Path.GetFullPath(rootDirectory);
    }

    public string RootDirectory { get; }

    public IReadOnlyList<ProcedureManifest> Load()
    {
        if (!Directory.Exists(RootDirectory))
        {
            throw new DirectoryNotFoundException($"Cartella procedure non trovata: {RootDirectory}");
        }

        // Ogni tecnologia possiede il proprio manifest; la ricerca ricorsiva
        // permette quindi implementazioni PowerShell, CLI e notebook affiancate.
        var manifests = new List<ProcedureManifest>();
        foreach (var path in Directory.EnumerateFiles(RootDirectory, "procedure.json", SearchOption.AllDirectories))
        {
            var json = File.ReadAllText(path);
            var raw = JsonSerializer.Deserialize<ProcedureManifestDto>(json, JsonOptions)
                ?? throw new InvalidDataException($"Manifest vuoto: {path}");

            var manifest = new ProcedureManifest
            {
                Id = Required(raw.Id, "id", path),
                Name = Required(raw.Name, "name", path),
                Description = Required(raw.Description, "description", path),
                Technology = Required(raw.Technology, "technology", path),
                Documentation = raw.Documentation,
                Parameters = raw.Parameters ?? [],
                Steps = raw.Steps ?? [],
                Order = raw.Order ?? int.MaxValue,
                Preamble = raw.Preamble ?? [],
                Operations = raw.Operations ?? [],
                ManifestPath = Path.GetFullPath(path)
            };

            Validate(manifest);
            manifests.Add(manifest);
        }

        return manifests
            .OrderBy(x => x.Order)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Technology, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static void Validate(ProcedureManifest manifest)
    {
        // La validazione anticipata trasforma errori di authoring in messaggi
        // deterministici all'avvio, anziche in fallimenti a meta procedura.
        if (manifest.Steps.Count == 0)
        {
            throw new InvalidDataException($"La procedura '{manifest.Id}' non contiene step.");
        }

        EnsureUnique(manifest.Parameters.Select(x => x.Id), "parametro", manifest.ManifestPath);
        EnsureUnique(manifest.Steps.Select(x => x.Id), "step", manifest.ManifestPath);
        var parameterIds = manifest.Parameters.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stepIds = manifest.Steps.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Due parametri con la stessa variabile d'ambiente si cancellano a vicenda quando il runner prepara
        // lo step (il secondo azzera il valore del primo), quindi uno step fallisce con "parametro mancante".
        var sharedVariable = manifest.Parameters
            .GroupBy(x => x.EnvironmentVariable, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(x => x.Count() > 1);
        if (sharedVariable is not null)
            throw new InvalidDataException($"I parametri {string.Join(", ", sharedVariable.Select(x => $"'{x.Id}'"))} di '{manifest.Id}' usano la stessa variabile d'ambiente '{sharedVariable.Key}'.");

        foreach (var parameter in manifest.Parameters.Where(x => x.When is not null))
        {
            if (!parameterIds.Contains(parameter.When!.Parameter))
                throw new InvalidDataException($"Il parametro '{parameter.Id}' dipende dal parametro sconosciuto '{parameter.When.Parameter}'.");
        }

        foreach (var step in manifest.Steps)
        {
            var scriptPath = Path.GetFullPath(Path.Combine(manifest.BaseDirectory, step.Script));
            var basePath = Path.TrimEndingDirectorySeparator(manifest.BaseDirectory) + Path.DirectorySeparatorChar;
            // Oltre all'esistenza si impedisce il path traversal fuori dalla
            // cartella dell'implementazione dichiarata dal manifest.
            if (!scriptPath.StartsWith(basePath, StringComparison.OrdinalIgnoreCase) || !File.Exists(scriptPath))
            {
                throw new InvalidDataException($"Script dello step '{step.Id}' non trovato o fuori cartella: {scriptPath}");
            }

            foreach (var parameter in step.Parameters.Where(x => !parameterIds.Contains(x)))
            {
                throw new InvalidDataException($"Lo step '{step.Id}' usa il parametro sconosciuto '{parameter}'.");
            }
            foreach (var parameter in manifest.Parameters.Where(x => step.Parameters.Contains(x.Id, StringComparer.OrdinalIgnoreCase) && x.When is not null))
            {
                if (!step.Parameters.Contains(parameter.When!.Parameter, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Lo step '{step.Id}' usa il parametro condizionale '{parameter.Id}' senza includere il controllo '{parameter.When.Parameter}'.");
            }
            foreach (var dependency in step.DependsOn.Where(x => !stepIds.Contains(x)))
            {
                throw new InvalidDataException($"Lo step '{step.Id}' dipende dallo step sconosciuto '{dependency}'.");
            }
        }

        ValidateOperations(manifest, stepIds);
        ValidateDependencies(manifest);
    }

    private static void ValidateOperations(ProcedureManifest manifest, HashSet<string> stepIds)
    {
        foreach (var id in manifest.Preamble.Where(x => !stepIds.Contains(x)))
            throw new InvalidDataException($"Il preambolo di '{manifest.Id}' usa lo step sconosciuto '{id}'.");
        EnsureUnique(manifest.Operations.Select(x => x.Id), "operazione", manifest.ManifestPath);
        foreach (var operation in manifest.Operations)
        {
            if (operation.Actions.Count == 0)
                throw new InvalidDataException($"L'operazione '{operation.Id}' di '{manifest.Id}' non ha azioni.");
            foreach (var id in operation.Actions.Where(x => !stepIds.Contains(x)))
                throw new InvalidDataException($"L'operazione '{operation.Id}' usa lo step sconosciuto '{id}'.");
        }
    }

    private static void ValidateDependencies(ProcedureManifest manifest)
    {
        // Depth-first search con doppio insieme: visiting rileva i cicli,
        // visited evita di rivalidare sottografi gia completati.
        var byId = manifest.Steps.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(ProcedureStep step)
        {
            if (visited.Contains(step.Id)) return;
            if (!visiting.Add(step.Id))
                throw new InvalidDataException($"Dipendenza ciclica rilevata nello step '{step.Id}' di '{manifest.Id}'.");
            foreach (var dependency in step.DependsOn) Visit(byId[dependency]);
            visiting.Remove(step.Id);
            visited.Add(step.Id);
        }

        foreach (var step in manifest.Steps) Visit(step);
    }

    private static void EnsureUnique(IEnumerable<string> values, string kind, string path)
    {
        var duplicate = values.GroupBy(x => x, StringComparer.OrdinalIgnoreCase).FirstOrDefault(x => x.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidDataException($"{kind} duplicato '{duplicate.Key}' in {path}");
        }
    }

    private static string Required(string? value, string name, string path) =>
        !string.IsNullOrWhiteSpace(value) ? value : throw new InvalidDataException($"'{name}' obbligatorio in {path}");

    private sealed class ProcedureManifestDto
    {
        // DTO permissivo usato solo in deserializzazione; Required() produce
        // errori con nome campo e percorso prima di creare il modello runtime.
        public string? Id { get; init; }
        public string? Name { get; init; }
        public string? Description { get; init; }
        public string? Technology { get; init; }
        public string? Documentation { get; init; }
        public List<ProcedureParameter>? Parameters { get; init; }
        public List<ProcedureStep>? Steps { get; init; }
        public int? Order { get; init; }
        public List<string>? Preamble { get; init; }
        public List<ProcedureOperation>? Operations { get; init; }
    }
}
