namespace AzureIoTShipyard.Desktop.Core;

public sealed record SavedResource(string Key, string Kind, string Label, string Value, string Details, DateTimeOffset SavedAt)
{
    /// <summary>
    /// Resource group della risorsa, sempre derivato (non persistito): il valore stesso per un resource group,
    /// il segmento resourceGroups di un ID ARM, oppure il primo campo dei dettagli "rg · tipo · region" del browse.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string ResourceGroup
    {
        get
        {
            if (Kind.Equals("azureResourceGroup", StringComparison.OrdinalIgnoreCase)) return Value;
            var match = System.Text.RegularExpressions.Regex.Match(Value, @"/resourceGroups/(?<rg>[^/]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success) return match.Groups["rg"].Value;
            var parts = Details.Split(" · ");
            return parts.Length >= 3 ? parts[0].Trim() : "";
        }
    }

    /// <summary>Region della risorsa se nota (ultimo campo dei dettagli, o i dettagli di un resource group); vuota se assente.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Region
    {
        get
        {
            if (Kind.Equals("azureResourceGroup", StringComparison.OrdinalIgnoreCase)) return Details.Trim();
            var parts = Details.Split(" · ");
            return parts.Length >= 3 ? parts[^1].Trim() : "";
        }
    }
}
/// <summary>A record file that cannot be read as a valid inventory entry (truncated, hand-edited, mismatched key).</summary>
public sealed record InvalidInventoryEntry(string Id, string Reason);
public interface IResourceInventory
{
    IReadOnlyList<SavedResource> Load(ProjectInfo project);
    SavedResource Save(ProjectInfo project, string kind, ResourceChoice choice);
    void Remove(ProjectInfo project, string key);
    /// <summary>Unreadable record files, so the user can remove them. Valid records are unaffected.</summary>
    IReadOnlyList<InvalidInventoryEntry> LoadInvalid(ProjectInfo project) => [];
    /// <summary>Deletes one entry previously reported by <see cref="LoadInvalid"/>; only the local file is removed.</summary>
    void RemoveInvalid(ProjectInfo project, string id) { }
}
