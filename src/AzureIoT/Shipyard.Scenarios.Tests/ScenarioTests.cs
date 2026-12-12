namespace Shipyard.Scenarios.Tests;

public class ScenarioTests
{
    private static ScenarioSettings Full() => new()
    {
        SubscriptionId = "11111111-2222-3333-4444-555555555555", ResourceGroup = "rg", HubName = "hub", DpsName = "dps",
        AdrNamespace = "ns", IssuingCa = "ica", CertificatePolicy = "cp",
    };

    [Fact]
    public void Catalogue_has_unique_ids_and_finds_ignoring_case()
    {
        Assert.Equal(ScenarioCatalog.All.Count, ScenarioCatalog.All.Select(s => s.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("S99", ScenarioCatalog.Find("s99").Id);
        Assert.Throws<ArgumentException>(() => ScenarioCatalog.Find("S42"));
    }

    [Fact]
    public void Settings_report_what_is_missing_and_derive_names()
    {
        Assert.Contains("hubName is missing", new ScenarioSettings().Problems());
        Assert.Empty(Full().Problems());
        Assert.Equal("shy-robots-01", Full().DeviceId);
        Assert.Equal("shy-group-robots", Full().GroupId);
        Assert.NotEmpty((Full() with { NamePrefix = "Not Valid" }).Problems());
    }

    [Fact]
    public void Settings_change_by_name_save_and_load()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var changed = Full().With([new("hubName", "other"), new("Group", "trucks")]);
            changed.Save(folder);
            Assert.Equal(changed, ScenarioSettings.Load(folder));
            Assert.Throws<ArgumentException>(() => Full().With([new("nope", "1")]));
            Assert.Throws<ArgumentException>(() => ScenarioSettings.Folder(folder, "../escape"));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Scenarios_that_need_an_earlier_one_say_which()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ScenarioContext.Require(null, "S4"));
        Assert.Contains("S4", ex.Message);
    }
}
