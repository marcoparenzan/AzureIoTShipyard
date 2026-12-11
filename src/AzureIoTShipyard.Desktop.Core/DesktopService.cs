using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AzureIoTShipyard.Desktop.Core;

/// <summary>Desktop adapter over the console catalog and configuration contract.</summary>
public sealed partial class DesktopService : IDesktopService
{
    private readonly object _gate = new();
    private readonly string _projectsRoot;
    private readonly string _proceduresRoot;
    private readonly string _statePath;
    private ProjectInfo _current = null!;
    public string ConfigurationRoot { get; }
    public ProjectInfo CurrentProject { get { lock (_gate) return _current; } }
    public IReadOnlyList<ProcedureManifest> Procedures { get; }
    public IReadOnlyList<ProjectInfo> Projects
    {
        get
        {
            lock (_gate)
                return Directory.EnumerateDirectories(_projectsRoot)
                    .Where(p => ValidName(Path.GetFileName(p)) && !IsLink(p))
                    .Select(p => new ProjectInfo(Path.GetFileName(p), p))
                    .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    public DesktopService(string configurationRoot, string proceduresRoot)
    {
        ConfigurationRoot = Path.GetFullPath(configurationRoot);
        _proceduresRoot = Path.GetFullPath(proceduresRoot);
        Procedures = new ProcedureCatalog(_proceduresRoot).Load();
        Directory.CreateDirectory(ConfigurationRoot);
        RejectLinks(ConfigurationRoot);
        _projectsRoot = Path.Combine(ConfigurationRoot, "projects");
        SafeDirectory(_projectsRoot);
        _statePath = Path.Combine(ConfigurationRoot, "desktop-state.json");
        RejectLinks(_statePath);
        string? last = null;
        if (File.Exists(_statePath))
        {
            // The last-project preference is recoverable: a corrupt file must not block startup, fall back to "default".
            try
            {
                var state = JsonSerializer.Deserialize<DesktopState>(File.ReadAllText(_statePath));
                last = state?.LastProject; _layout = ShellLayout.Normalize(state?.Layout);
            }
            catch (JsonException) { last = null; _layout = ShellLayout.Default; }
        }
        if (last is not null) { try { ValidateName(last); } catch (ArgumentException) { last = null; } }
        if (last is not null && Directory.Exists(ProjectPath(last))) SelectProject(last);
        else if (Directory.Exists(ProjectPath("default"))) SelectProject("default");
        else CreateProject("default");
    }

    public ProjectInfo CreateProject(string name)
    {
        lock (_gate)
        {
            ValidateName(name);
            if (Projects.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Progetto già esistente: {name}", nameof(name));
            var project = new ProjectInfo(name, ProjectPath(name));
            PrepareProject(project);
            PersistSelection(project);
            return project;
        }
    }

    public void SelectProject(string name)
    {
        lock (_gate)
        {
            ValidateName(name);
            var project = Projects.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? throw new DirectoryNotFoundException($"Progetto non trovato: {name}");
            PrepareProject(project);
            PersistSelection(project);
        }
    }

    public string ProjectRegion
    {
        get { lock (_gate) { PrepareProject(_current); return new ConfigurationStore(_current.Path).GetProjectRegion(); } }
    }

    public ProjectContext ProjectContext { get { lock (_gate) { PrepareProject(_current); return new ConfigurationStore(_current.Path).GetProjectContext(); } } }

    public void SetProjectContext(ProjectContext context)
    {
        lock (_gate) { PrepareProject(_current); new ConfigurationStore(_current.Path).SetProjectContext(context); }
    }

    public void SetProjectRegion(string? region)
    {
        lock (_gate) { PrepareProject(_current); new ConfigurationStore(_current.Path).SetProjectRegion(region); }
    }

    public Dictionary<string, string> LoadValues(ProcedureManifest procedure)
    {
        lock (_gate)
        {
            PrepareProject(_current);
            var stored = new ConfigurationStore(_current.Path).Load(procedure);
            // Return only this manifest's non-secret fields (console Global may contain other IDs).
            return procedure.Parameters.Where(p => !p.Secret)
                .Where(p => stored.ContainsKey(p.Id) || p.Default is not null)
                .ToDictionary(p => p.Id, p => stored.GetValueOrDefault(p.Id, p.Default ?? ""), StringComparer.OrdinalIgnoreCase);
        }
    }

    public void SaveValues(ProcedureManifest procedure, IReadOnlyDictionary<string, string> values)
    {
        lock (_gate)
        {
            EnsureKnownValues(procedure, values);
            PrepareProject(_current);
            var normalized = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
            // Secrets are never persisted, whatever the caller passes.
            foreach (var secret in procedure.Parameters.Where(p => p.Secret)) normalized.Remove(secret.Id);
            new ConfigurationStore(_current.Path).Save(procedure,
                normalized.Where(v => Applicable(procedure.Parameters.First(p => p.Id.Equals(v.Key, StringComparison.OrdinalIgnoreCase)), normalized))
                    .ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase));
        }
    }

    public IReadOnlyList<ProcedureStep> ExpandSteps(ProcedureManifest procedure, IEnumerable<string> ids)
    {
        ValidateManifest(procedure);
        var byId = procedure.Steps.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<ProcedureStep>();
        void Visit(string id, bool emit)
        {
            if (!byId.TryGetValue(id, out var step)) throw new ArgumentException($"Step sconosciuto: {id}");
            if (visited.Contains(id)) return;
            if (!visiting.Add(id)) throw new InvalidDataException($"Dipendenza ciclica: {id}");
            foreach (var dependency in step.DependsOn) Visit(dependency, emit);
            visiting.Remove(id);
            visited.Add(id);
            if (emit) result.Add(step);
        }
        // Validate even unselected subgraphs, then expand requested steps in caller order.
        foreach (var step in procedure.Steps) Visit(step.Id, false);
        visited.Clear();
        foreach (var id in ids) Visit(id, true);
        return result;
    }

    public async Task<int> ExecuteAsync(ProcedureManifest procedure, IReadOnlyList<ProcedureStep> steps,
        IReadOnlyDictionary<string, string> values, bool dryRun, Action<string> log, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var expanded = ExpandSteps(procedure, steps.Select(s => s.Id));
        var resolved = ResolveValues(procedure, expanded, values, false);
        var project = SnapshotProject();
        using var output = new RunLog(project.Path, log, SecretValues(procedure, values, resolved));
        try
        {
            foreach (var step in expanded)
            {
                token.ThrowIfCancellationRequested();
                var script = ScriptPath(procedure, step);
                output.Write($"{(dryRun ? "DRY-RUN " : "")}Step {step.Id}: pwsh -NoLogo -NoProfile -ExecutionPolicy Bypass -File {script} {string.Join(" ", step.Arguments)}");
                if (dryRun) continue;
                var info = PowerShellInfo(procedure.BaseDirectory);
                foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script }.Concat(step.Arguments))
                    info.ArgumentList.Add(arg);
                ApplyEnvironment(info, procedure, resolved, project.Path);
                var result = await RunProcessAsync(info, line => { if (!TryRegisterResource(project, line, output.Write)) output.Write(line); }, token);
                if (result.Code != 0)
                {
                    output.Write($"Step interrotto (exit code {result.Code}).");
                    return result.Code;
                }
                output.Write("✓ completato");
            }
            return 0;
        }
        catch (OperationCanceledException) { output.Write("Esecuzione cancellata; process tree terminato."); throw; }
        catch (Exception e) { output.Write($"Esecuzione fallita: {e.Message}"); throw; }
    }

    public string ExportManualScript(ProcedureManifest procedure, IReadOnlyList<ProcedureStep> steps, IReadOnlyDictionary<string, string> values)
    {
        var expanded = ExpandSteps(procedure, steps.Select(s => s.Id));
        var resolved = ResolveValues(procedure, expanded, values, true);
        var project = SnapshotProject();
        var text = new StringBuilder("# Generated by Azure IoT Shipyard. Secrets are requested at runtime.\n$ErrorActionPreference = 'Stop'\n$shipyardExit = 0\n$previousEnvironment = @{}\n");
        var envNames = procedure.Parameters.Select(p => p.EnvironmentVariable)
            .Append(ConfigurationStore.EnvironmentVariable).Append("SHIPYARD_SUPPRESS_SCRIPT_GUIDE").Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var name in envNames)
            text.AppendLine($"$previousEnvironment[{Quote(name)}] = [Environment]::GetEnvironmentVariable({Quote(name)}, 'Process')");
        text.AppendLine("try {");
        foreach (var p in procedure.Parameters) text.AppendLine($"  [Environment]::SetEnvironmentVariable({Quote(p.EnvironmentVariable)}, $null, 'Process')");
        text.AppendLine($"  [Environment]::SetEnvironmentVariable({Quote(ConfigurationStore.EnvironmentVariable)}, {Quote(project.Path)}, 'Process')");
        text.AppendLine("  $env:SHIPYARD_SUPPRESS_SCRIPT_GUIDE = '1'");
        foreach (var p in procedure.Parameters.Where(p => resolved.ContainsKey(p.Id)))
        {
            if (p.Secret)
            {
                // SecureString is converted only in memory for the child environment contract.
                text.AppendLine($"  $secure = Read-Host {Quote("Secret: " + p.Id)} -AsSecureString");
                text.AppendLine("  $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)");
                text.AppendLine($"  try {{ [Environment]::SetEnvironmentVariable({Quote(p.EnvironmentVariable)}, [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer), 'Process') }} finally {{ [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer); $secure.Dispose() }}");
                if (p.Required) text.AppendLine($"  if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable({Quote(p.EnvironmentVariable)}, 'Process'))) {{ throw 'Secret obbligatorio mancante' }}");
            }
            else text.AppendLine($"  [Environment]::SetEnvironmentVariable({Quote(p.EnvironmentVariable)}, {Quote(resolved[p.Id])}, 'Process')");
        }
        text.AppendLine("  $powerShell = (Get-Process -Id $PID).Path");
        foreach (var step in expanded)
        {
            text.AppendLine($"  Push-Location -LiteralPath {Quote(procedure.BaseDirectory)}");
            text.AppendLine("  try {");
            text.AppendLine($"    & $powerShell -NoLogo -NoProfile -ExecutionPolicy Bypass -File {Quote(ScriptPath(procedure, step))} {string.Join(" ", step.Arguments.Select(Quote))}");
            text.AppendLine($"    if ($LASTEXITCODE -ne 0) {{ $shipyardExit = $LASTEXITCODE; throw {Quote("Step fallito: " + step.Id)} }}");
            text.AppendLine("  } finally { Pop-Location }");
        }
        text.AppendLine("} catch { if ($shipyardExit -eq 0) { $shipyardExit = 1 }; Write-Error $_ -ErrorAction Continue } finally {");
        text.AppendLine("  foreach ($name in $previousEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $previousEnvironment[$name], 'Process') }\n}\nexit $shipyardExit");
        var path = Path.Combine(project.Path, "scripts", $"manual-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(true));
        return path;
    }

    private static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
    private const string ResourcePrefix = "__AZURE_IOT_SHIPYARD_RESOURCE__";
    // Only the kinds the browse sources already use: a script cannot invent inventory folders.
    private static readonly HashSet<string> RegisterableKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "azureResourceGroup", "azureIotHub", "azureDps", "azureManagedIdentity", "azureAioInstance",
        "azureAdrNamespace", "azureAdrNamespaceId", "azureAdrSchemaRegistry", "azureVirtualNetwork", "azureVirtualMachine", "configurationCertificate"
    };
    private IResourceInventory? _inventory;

    /// <summary>
    /// Procedures report created/reused resources with a marker line; the output of an operation feeds the project inventory.
    /// Returns true when the line was a marker (valid or not), so it is not logged raw. Invalid markers are ignored with a note.
    /// </summary>
    private bool TryRegisterResource(ProjectInfo project, string line, Action<string> write)
    {
        if (!line.StartsWith(ResourcePrefix, StringComparison.Ordinal)) return false;
        try
        {
            using var document = JsonDocument.Parse(line[ResourcePrefix.Length..]);
            string? Field(string name) => document.RootElement.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            var kind = Field("kind"); var value = Field("value")?.Trim();
            if (kind is null || !RegisterableKinds.Contains(kind) || string.IsNullOrWhiteSpace(value) || value.Length > 1024 || value.Any(char.IsControl))
            { write("Risorsa non registrata: marcatore non valido."); return true; }
            var label = string.IsNullOrWhiteSpace(Field("label")) ? value : Field("label")!;
            var saved = (_inventory ??= new ResourceInventoryStore(ConfigurationRoot))
                .Save(project, RegisterableKinds.First(k => k.Equals(kind, StringComparison.OrdinalIgnoreCase)), new ResourceChoice(label, value, Field("details") ?? ""));
            write($"Risorsa registrata nel progetto: {saved.Kind} · {saved.Label}");
        }
        catch (Exception e) when (e is JsonException or ArgumentException or IOException or InvalidDataException)
        { write("Risorsa non registrata: " + e.Message); }
        return true;
    }

    private ProjectInfo SnapshotProject() { lock (_gate) { PrepareProject(_current); return _current; } }
    private string ProjectPath(string name) { ValidateName(name); var path = Path.Combine(_projectsRoot, name); RejectLinks(path); return path; }
    private static bool ValidName(string name) => Regex.IsMatch(name, @"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z")
        && !Regex.IsMatch(name, @"\A(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\z", RegexOptions.IgnoreCase);
    private static void ValidateName(string name) { if (name is null || !ValidName(name)) throw new ArgumentException("Nome progetto non valido: usare 1-64 caratteri ASCII alfanumerici, '-' o '_'.", nameof(name)); }
    private static bool IsLink(string path)
    {
        // GetAttributes also sees dangling links; Exists alone would miss them.
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
    private static void RejectLinks(string path)
    {
        for (string? p = Path.GetFullPath(path); p is not null; p = Path.GetDirectoryName(p))
            if (IsLink(p)) throw new InvalidDataException($"Link/reparse point non consentito: {p}");
    }
    private static void SafeDirectory(string path) { RejectLinks(path); Directory.CreateDirectory(path); }
    private void PrepareProject(ProjectInfo project)
    {
        SafeDirectory(project.Path);
        foreach (var name in new[] { "resources", "certificates", "logs", "scripts", "config" }) SafeDirectory(Path.Combine(project.Path, name));
        foreach (var type in new[] { "iot-hubs", "dps", "managed-identities", "aio-instances", "adr-namespaces", "resource-groups", "devices", "enrollment-groups" })
            SafeDirectory(Path.Combine(project.Path, "resources", type));
        foreach (var file in new[] { "settings.json", "settings.json.tmp" }) RejectLinks(Path.Combine(project.Path, file));
    }
    private void PersistSelection(ProjectInfo project)
    {
        RejectLinks(_statePath); RejectLinks(_statePath + ".tmp");
        File.WriteAllText(_statePath + ".tmp", JsonSerializer.Serialize(new DesktopState(project.Name, _layout)));
        File.Move(_statePath + ".tmp", _statePath, true);
        _current = project;
    }
    private sealed record DesktopState(string LastProject, ShellLayout? Layout = null);
    private ShellLayout _layout = ShellLayout.Default;

    public ShellLayout Layout { get { lock (_gate) return _layout; } }

    public void SaveLayout(ShellLayout layout)
    {
        lock (_gate)
        {
            var normalized = ShellLayout.Normalize(layout);
            if (normalized == _layout) return;
            _layout = normalized;
            PersistSelection(_current); // same state file: keeps the last project and writes the new layout atomically
        }
    }

    private static void ValidateManifest(ProcedureManifest procedure)
    {
        if (procedure.Steps.Count == 0) throw new InvalidDataException("Procedura senza step.");
        var parameters = new Dictionary<string, ProcedureParameter>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in procedure.Parameters)
        {
            if (string.IsNullOrWhiteSpace(p.Id) || !parameters.TryAdd(p.Id, p)) throw new InvalidDataException("ID parametro vuoto o duplicato.");
            if (!Regex.IsMatch(p.EnvironmentVariable, @"\A[A-Za-z_][A-Za-z0-9_]*\z") || p.EnvironmentVariable.Equals(ConfigurationStore.EnvironmentVariable, StringComparison.OrdinalIgnoreCase) || p.EnvironmentVariable.Equals("SHIPYARD_SUPPRESS_SCRIPT_GUIDE", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Variabile ambiente non valida: {p.EnvironmentVariable}");
        }
        // Due parametri con la stessa variabile d'ambiente si cancellano a vicenda in ApplyEnvironment.
        var sharedVariable = procedure.Parameters.GroupBy(p => p.EnvironmentVariable, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (sharedVariable is not null)
            throw new InvalidDataException($"Parametri {string.Join(", ", sharedVariable.Select(p => p.Id))} con la stessa variabile ambiente: {sharedVariable.Key}");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in procedure.Steps)
        {
            if (string.IsNullOrWhiteSpace(s.Id) || !ids.Add(s.Id)) throw new InvalidDataException("ID step vuoto o duplicato.");
            _ = ScriptPath(procedure, s);
            foreach (var id in s.Parameters)
            {
                if (!parameters.TryGetValue(id, out var p)) throw new InvalidDataException($"Parametro sconosciuto: {id}");
                if (p.When is not null && !s.Parameters.Contains(p.When.Parameter, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Controllo mancante per parametro: {id}");
            }
        }
        foreach (var p in procedure.Parameters)
            if (p.When is not null && !parameters.ContainsKey(p.When.Parameter)) throw new InvalidDataException($"Controllo sconosciuto: {p.When.Parameter}");
        foreach (var s in procedure.Steps)
            if (s.DependsOn.Any(d => !ids.Contains(d))) throw new InvalidDataException($"Dipendenza sconosciuta nello step: {s.Id}");
    }
    private static string ScriptPath(ProcedureManifest procedure, ProcedureStep step)
    {
        var path = Path.GetFullPath(Path.Combine(procedure.BaseDirectory, step.Script));
        var relative = Path.GetRelativePath(procedure.BaseDirectory, path);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar) || !File.Exists(path))
            throw new InvalidDataException($"Script non trovato o fuori cartella: {step.Id}");
        RejectLinks(path);
        return path;
    }
    private static bool Applicable(ProcedureParameter p, IReadOnlyDictionary<string, string> values) => p.When is null ||
        (values.TryGetValue(p.When.Parameter, out var v) && v.Equals(p.When.Value, StringComparison.OrdinalIgnoreCase));
    private static void EnsureKnownValues(ProcedureManifest procedure, IReadOnlyDictionary<string, string> values)
    {
        var known = procedure.Parameters.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var key in values.Keys) if (!known.Contains(key)) throw new ArgumentException($"Parametro sconosciuto: {key}");
    }
    private static Dictionary<string, string> ResolveValues(ProcedureManifest procedure, IReadOnlyList<ProcedureStep> steps, IReadOnlyDictionary<string, string> supplied, bool export)
    {
        EnsureKnownValues(procedure, supplied);
        var result = new Dictionary<string, string>(supplied, StringComparer.OrdinalIgnoreCase);
        var used = steps.SelectMany(s => s.Parameters).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Fill every used default first, independent of manifest ordering.
        foreach (var p in procedure.Parameters.Where(p => used.Contains(p.Id)))
            if ((!result.TryGetValue(p.Id, out var v) || string.IsNullOrWhiteSpace(v)) && p.Default is not null) result[p.Id] = p.Default;
        var applicable = procedure.Parameters.Where(p => used.Contains(p.Id) && Applicable(p, result)).Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in procedure.Parameters)
        {
            if (!applicable.Contains(p.Id)) continue;
            if (export && p.Secret) { result[p.Id] = ""; continue; }
            var value = result.GetValueOrDefault(p.Id, "");
            if (p.Required && string.IsNullOrWhiteSpace(value)) throw new ArgumentException($"Parametro obbligatorio mancante: {p.Id}");
            if (!string.IsNullOrWhiteSpace(value) && p.Choices.Count > 0 && !p.Choices.Contains(value, StringComparer.OrdinalIgnoreCase)) throw new ArgumentException($"Valore non valido per: {p.Id}");
        }
        // Evaluate before removal, so conditions do not depend on declaration order.
        var remove = procedure.Parameters.Where(p => !applicable.Contains(p.Id)).Select(p => p.Id).ToArray();
        foreach (var id in remove) result.Remove(id);
        return result;
    }
    private static IEnumerable<string> SecretValues(ProcedureManifest procedure, params IReadOnlyDictionary<string, string>[] sources) =>
        procedure.Parameters.Where(p => p.Secret).SelectMany(p => sources.Select(s => s.FirstOrDefault(v => v.Key.Equals(p.Id, StringComparison.OrdinalIgnoreCase)).Value ?? p.Default ?? "")).Where(v => !string.IsNullOrEmpty(v)).Distinct();
    private static void ApplyEnvironment(ProcessStartInfo info, ProcedureManifest procedure, IReadOnlyDictionary<string, string> values, string root)
    {
        foreach (var p in procedure.Parameters)
        {
            info.Environment.Remove(p.EnvironmentVariable);
            if (values.TryGetValue(p.Id, out var v)) info.Environment[p.EnvironmentVariable] = v;
        }
        info.Environment[ConfigurationStore.EnvironmentVariable] = root;
        info.Environment["SHIPYARD_SUPPRESS_SCRIPT_GUIDE"] = "1";
    }

    private sealed class RunLog : IDisposable
    {
        private readonly object _sync = new();
        private readonly StreamWriter _writer;
        private readonly Action<string> _callback;
        private readonly string[] _secrets;
        public RunLog(string root, Action<string> callback, IEnumerable<string> secrets)
        {
            _callback = callback;
            _secrets = secrets.SelectMany(v => new[] { v }.Concat(v.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)))
                .Where(v => v.Length > 0).Distinct().OrderByDescending(v => v.Length).ToArray();
            _writer = new StreamWriter(Path.Combine(root, "logs", $"desktop-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.log")) { AutoFlush = true };
        }
        public void Write(string line)
        {
            foreach (var secret in _secrets) line = line.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
            lock (_sync) { _writer.WriteLine(line); _callback(line); }
        }
        public void Dispose() { lock (_sync) _writer.Dispose(); }
    }
}
