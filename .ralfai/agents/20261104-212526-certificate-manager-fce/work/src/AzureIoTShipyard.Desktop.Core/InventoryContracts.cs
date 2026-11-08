namespace AzureIoTShipyard.Desktop.Core;

public sealed record SavedResource(string Key, string Kind, string Label, string Value, string Details, DateTimeOffset SavedAt);
public interface IResourceInventory
{
    IReadOnlyList<SavedResource> Load(ProjectInfo project);
    SavedResource Save(ProjectInfo project, string kind, ResourceChoice choice);
    void Remove(ProjectInfo project, string key);
}
