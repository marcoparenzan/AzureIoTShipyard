using AzureIoTShipyard.Desktop.Core;
using Xunit;

namespace AzureIoTShipyard.Desktop.Tests;

public sealed class InventoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "shipyard-inventory-" + Guid.NewGuid().ToString("N"));
    private readonly ProjectInfo _one;
    private readonly ProjectInfo _two;
    private readonly ResourceInventoryStore _store;

    public InventoryTests()
    {
        _one = new("one", Path.Combine(_root, "projects", "one"));
        _two = new("two", Path.Combine(_root, "projects", "two"));
        Directory.CreateDirectory(_one.Path);
        Directory.CreateDirectory(_two.Path);
        _store = new(_root);
    }

    [Fact]
    public void PersistsIndividualSelectedRecordsWithStableKeysUtcAndIsolation()
    {
        var before = DateTimeOffset.UtcNow;
        var first = _store.Save(_one, "azureSubnet", new("Subnet", "/subscriptions/s/subnets/first", "10.0.0.0/24"));
        var duplicate = new ResourceInventoryStore(_root).Save(_one, "AZURESUBNET", new("Updated", first.Value.ToUpperInvariant(), "updated details"));
        Assert.Equal(first.Key, duplicate.Key);
        Assert.Equal(TimeSpan.Zero, duplicate.SavedAt.Offset);
        Assert.InRange(duplicate.SavedAt, before, DateTimeOffset.UtcNow);
        Assert.Equal(duplicate, Assert.Single(new ResourceInventoryStore(_root).Load(_one)));
        Assert.Empty(_store.Load(_two));
        var files = Directory.GetFiles(Path.Combine(_one.Path, "resources", "azuresubnet"));
        Assert.Equal(first.Key + ".json", Path.GetFileName(Assert.Single(files)));
        Assert.Contains("Updated", File.ReadAllText(files[0]));
        var differentKind = _store.Save(_one, "azurevirtualnetwork", new("Vnet", first.Value));
        Assert.NotEqual(first.Key, differentKind.Key);
        var secondProject = _store.Save(_two, "azuresubnet", new("Other project", first.Value));
        Assert.Equal(first.Key, secondProject.Key);
        _store.Remove(_one, first.Key);
        _store.Remove(_one, first.Key); // idempotent
        Assert.Equal(differentKind, Assert.Single(_store.Load(_one)));
        Assert.Equal(secondProject, Assert.Single(_store.Load(_two)));
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("/tmp")]
    [InlineData("C:escape")]
    [InlineData("CON")]
    [InlineData("LPT1")]
    [InlineData("bad.")]
    [InlineData("")]
    [InlineData(" space")]
    public void KindCannotEscapeResourceDirectory(string kind)
    {
        Assert.Throws<ArgumentException>(() => _store.Save(_one, kind, new("x", "x")));
        Assert.Empty(_store.Load(_one));
    }

    [Fact]
    public void OnlyExistingNamedDirectProjectsUnderConfiguredRootAreAccepted()
    {
        var external = Path.Combine(_root, "external");
        var nested = Path.Combine(_one.Path, "nested");
        Directory.CreateDirectory(external);
        Directory.CreateDirectory(nested);
        ProjectInfo[] invalid = [new("external", external), new("nested", nested), new("two", _one.Path),
            new("one", Path.Combine(_root, "projects", "two", "..", "one")), new("../external", external)];
        foreach (var project in invalid)
        {
            Assert.Throws<ArgumentException>(() => _store.Load(project));
            Assert.Throws<ArgumentException>(() => _store.Save(project, "subnets", new("x", "x")));
            Assert.Throws<ArgumentException>(() => _store.Remove(project, new string('a', 64)));
        }
        var missing = new ProjectInfo("missing", Path.Combine(_root, "projects", "missing"));
        Assert.Throws<DirectoryNotFoundException>(() => _store.Save(missing, "subnets", new("x", "x")));
        Assert.False(Directory.Exists(missing.Path));
        var otherRoot = Path.Combine(_root, "other");
        var other = new ProjectInfo("one", Path.Combine(otherRoot, "projects", "one"));
        Directory.CreateDirectory(other.Path);
        Assert.Throws<ArgumentException>(() => new ResourceInventoryStore(otherRoot).Load(_one));
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("x.json")]
    [InlineData("")]
    public void DeleteKeysAreNotPaths(string key) => Assert.Throws<ArgumentException>(() => _store.Remove(_one, key));

    [Theory]
    [InlineData("project")]
    [InlineData("resources")]
    [InlineData("kind")]
    [InlineData("record")]
    [InlineData("dangling")]
    public void LinksCannotRedirectReadsWritesOrDeletes(string location)
    {
        var external = Path.Combine(_root, "outside");
        Directory.CreateDirectory(external);
        var saved = _store.Save(_one, "subnets", new("x", "x"));
        var record = Path.Combine(_one.Path, "resources", "subnets", saved.Key + ".json");
        string link;
        if (location is "record" or "dangling")
        {
            link = record;
            var target = Path.Combine(external, "record.json");
            if (location == "record") File.Copy(record, target);
            File.Delete(record);
            File.CreateSymbolicLink(link, target);
        }
        else
        {
            link = location switch { "project" => _one.Path, "resources" => Path.Combine(_one.Path, "resources"), _ => Path.Combine(_one.Path, "resources", "subnets") };
            Directory.Delete(link, true);
            Directory.CreateSymbolicLink(link, external);
        }
        try
        {
            Assert.Throws<InvalidDataException>(() => _store.Load(_one));
            Assert.Throws<InvalidDataException>(() => _store.Save(_one, "subnets", new("x", "x")));
            Assert.Throws<InvalidDataException>(() => _store.Remove(_one, saved.Key));
        }
        finally
        {
            if (location is "record" or "dangling") File.Delete(link);
            else Directory.Delete(link);
        }
    }

    [Fact]
    public void ConfigurationRootLinksAndCorruptRecordsAreRejected()
    {
        var alias = Path.Combine(_root, "alias");
        Directory.CreateSymbolicLink(alias, Path.Combine(_root, "projects"));
        try { Assert.Throws<InvalidDataException>(() => new ResourceInventoryStore(alias)); }
        finally { Directory.Delete(alias); }
        var saved = _store.Save(_one, "subnets", new("x", "x"));
        var file = Path.Combine(_one.Path, "resources", "subnets", saved.Key + ".json");
        File.WriteAllText(file, "{broken");
        // A corrupt record no longer locks the inventory: it is skipped and reported so the user can remove it.
        Assert.Empty(_store.Load(_one));
        var entry = Assert.Single(_store.LoadInvalid(_one));
        Assert.Equal("subnets/" + saved.Key + ".json", entry.Id);
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(saved with { Kind = "../outside" }));
        Assert.Empty(_store.Load(_one));
        Assert.Single(_store.LoadInvalid(_one));
        _store.RemoveInvalid(_one, entry.Id);
        Assert.False(File.Exists(file));
        Assert.Empty(_store.LoadInvalid(_one));
    }

    [Fact]
    public void RemoveInvalidRefusesValidRecordsAndTraversal()
    {
        var saved = _store.Save(_one, "subnets", new("x", "x"));
        var id = "subnets/" + saved.Key + ".json";
        Assert.Throws<ArgumentException>(() => _store.RemoveInvalid(_one, id));
        Assert.Throws<ArgumentException>(() => _store.RemoveInvalid(_one, "../settings.json"));
        Assert.Throws<ArgumentException>(() => _store.RemoveInvalid(_one, "subnets/a\b.json"));
        Assert.Single(_store.Load(_one));
    }

    [Fact]
    public async Task ConcurrentInstancesDeduplicateAndLeaveNoTemporaryRecords()
    {
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(() =>
            new ResourceInventoryStore(_root).Save(_one, "subnets", new("record " + i, "same-id")))));
        Assert.Single(_store.Load(_one));
        Assert.Single(Directory.GetFiles(Path.Combine(_one.Path, "resources", "subnets")));
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
