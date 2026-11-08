using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AzureIoTShipyard.Desktop.Core;

/// <summary>Individual, atomic resource records scoped to existing local projects.</summary>
public sealed class ResourceInventoryStore : IResourceInventory
{
    private static readonly ConcurrentDictionary<string, object> Gates = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _projectsRoot;
    private readonly object _gate;
    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public ResourceInventoryStore(string configurationRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configurationRoot);
        var root = Path.GetFullPath(configurationRoot);
        RejectLinks(root);
        _projectsRoot = Path.Combine(root, "projects");
        RejectLinks(_projectsRoot);
        _gate = Gates.GetOrAdd(_projectsRoot, _ => new object());
    }

    public IReadOnlyList<SavedResource> Load(ProjectInfo project)
    {
        // Malformed records are skipped here and surfaced through LoadInvalid, so one bad file cannot lock the whole inventory.
        lock (_gate) return ReadRecords(ProjectResources(project), []).OrderBy(r => r.Kind, StringComparer.Ordinal)
            .ThenBy(r => r.Label, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Key, StringComparer.Ordinal).ToArray();
    }

    public SavedResource Save(ProjectInfo project, string kind, ResourceChoice choice)
    {
        kind = NormalizeKind(kind);
        ArgumentNullException.ThrowIfNull(choice);
        ArgumentException.ThrowIfNullOrWhiteSpace(choice.Value);
        ArgumentNullException.ThrowIfNull(choice.Label);
        ArgumentNullException.ThrowIfNull(choice.Details);
        lock (_gate)
        {
            var root = ProjectResources(project);
            var directory = Path.Combine(root, kind);
            RejectLinks(directory);
            Directory.CreateDirectory(directory);
            RejectLinks(directory);
            var value = choice.Value.Trim();
            var record = new SavedResource(KeyFor(kind, value), kind, choice.Label, value, choice.Details, DateTimeOffset.UtcNow);
            var destination = Path.Combine(directory, record.Key + ".json");
            RejectLinks(destination);
            var temporary = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    JsonSerializer.Serialize(stream, record, JsonOptions);
                    stream.Flush(flushToDisk: true);
                }
                RejectLinks(destination);
                RejectLinks(directory);
                File.Move(temporary, destination, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            return record;
        }
    }

    public void Remove(ProjectInfo project, string key)
    {
        if (key is null || !Regex.IsMatch(key, "\\A[0-9a-f]{64}\\z")) throw new ArgumentException("Invalid inventory key.", nameof(key));
        lock (_gate)
        {
            var root = ProjectResources(project);
            foreach (var record in ReadRecords(root, []).Where(r => r.Key == key))
            {
                var path = Path.Combine(root, record.Kind, key + ".json");
                RejectLinks(path);
                File.Delete(path);
            }
        }
    }

    public IReadOnlyList<InvalidInventoryEntry> LoadInvalid(ProjectInfo project)
    {
        lock (_gate)
        {
            var invalid = new List<InvalidInventoryEntry>();
            foreach (var _ in ReadRecords(ProjectResources(project), invalid)) { }
            return invalid;
        }
    }

    public void RemoveInvalid(ProjectInfo project, string id)
    {
        // Only an id that is currently reported as invalid can be deleted; valid records go through Remove.
        if (id is null || !Regex.IsMatch(id, @"\A[a-z0-9][a-z0-9_-]{0,63}/[^/\:*?""<>|]{1,200}\.json\z"))
            throw new ArgumentException("Invalid inventory entry id.", nameof(id));
        lock (_gate)
        {
            var root = ProjectResources(project);
            var invalid = new List<InvalidInventoryEntry>();
            foreach (var _ in ReadRecords(root, invalid)) { }
            if (!invalid.Any(e => e.Id.Equals(id, PathComparison))) throw new ArgumentException("Entry is not an invalid inventory record.", nameof(id));
            var path = Path.Combine(root, id.Replace('/', Path.DirectorySeparatorChar));
            RejectLinks(path);
            File.Delete(path);
        }
    }

    private string ProjectResources(ProjectInfo project)
    {
        ArgumentNullException.ThrowIfNull(project);
        ValidateSegment(project.Name, "project");
        ArgumentException.ThrowIfNullOrWhiteSpace(project.Path);
        if (project.Path.Split(['/', '\\']).Any(p => p is "." or ".."))
            throw new ArgumentException("Project path traversal is not allowed.", nameof(project));
        // Only a direct, existing project whose name agrees with its path is accepted.
        var expected = Path.Combine(_projectsRoot, project.Name);
        if (!Path.GetFullPath(project.Path).TrimEnd(Path.DirectorySeparatorChar).Equals(expected, PathComparison))
            throw new ArgumentException("Project must be an existing project underneath configurationRoot/projects.", nameof(project));
        RejectLinks(expected);
        if (!Directory.Exists(expected)) throw new DirectoryNotFoundException("Project does not exist.");
        var resources = Path.Combine(expected, "resources");
        RejectLinks(resources);
        return resources;
    }

    private static IEnumerable<SavedResource> ReadRecords(string resources, List<InvalidInventoryEntry> invalid)
    {
        RejectLinks(resources);
        if (!Directory.Exists(resources)) yield break;
        foreach (var entry in Directory.EnumerateFileSystemEntries(resources))
        {
            RejectLinks(entry);
            if (!Directory.Exists(entry)) continue;
            var kind = NormalizeKind(Path.GetFileName(entry));
            if (kind != Path.GetFileName(entry)) throw new InvalidDataException("Noncanonical inventory kind directory.");
            foreach (var path in Directory.EnumerateFileSystemEntries(entry))
            {
                RejectLinks(path);
                if (Directory.Exists(path)) throw new InvalidDataException("Nested inventory directories are not allowed.");
                if (!Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)) continue;
                var id = kind + "/" + Path.GetFileName(path);
                SavedResource? record;
                try { record = JsonSerializer.Deserialize<SavedResource>(File.ReadAllText(path)); }
                catch (JsonException) { invalid.Add(new(id, "JSON non valido")); continue; }
                if (record is null || string.IsNullOrWhiteSpace(record.Value) || record.Label is null || record.Details is null || record.Kind != kind
                    || record.Key != KeyFor(kind, record.Value) || Path.GetFileName(path) != record.Key + ".json"
                    || record.SavedAt.Offset != TimeSpan.Zero || record.SavedAt == default)
                { invalid.Add(new(id, "Record non valido")); continue; }
                yield return record;
            }
        }
    }

    private static string KeyFor(string kind, string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(kind + "\n" + value.Trim().ToUpperInvariant())));
    private static string NormalizeKind(string kind)
    {
        ValidateSegment(kind, "kind");
        return kind.ToLowerInvariant();
    }
    private static void ValidateSegment(string value, string parameter)
    {
        if (value is null || !Regex.IsMatch(value, "\\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\\z")
            || Regex.IsMatch(value, "\\A(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\\z", RegexOptions.IgnoreCase))
            throw new ArgumentException("Use a safe 1-64 character ASCII name.", parameter);
    }

    private static void RejectLinks(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                // GetAttributes also detects dangling links; Exists alone is insufficient.
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Inventory symbolic links/reparse points are not allowed: " + current);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
