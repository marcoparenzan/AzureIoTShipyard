using DotNetAzureHarness.Operations;
using Shipyard.Edge;

namespace Shipyard.Module.Tests;

public sealed class GuideTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "shipyard-guide-tests");

    private static List<string> Operations() =>
    [
        .. new IHarnessModule[] { new IotModule(Root), new HubDeviceModule(), new ClassicDpsModule(Root), new EdgeModule() }
            .SelectMany(m => m.Operations).Select(o => o.Id),
    ];

    [Fact]
    public void EveryGuideNamesAnOperationThatExists()
    {
        var guides = ShipyardGuides.Load();

        Assert.NotEmpty(guides.Ids);
        Assert.Empty(guides.Ids.Except(Operations()));
    }

    // What the teaching notes of the old procedures covered.
    [Fact]
    public void TheStepsOfTheOldProceduresHaveAGuide()
    {
        var guides = ShipyardGuides.Load();
        string[] families = ["hub.", "classic.", "edge."];

        Assert.Equal([], Operations().Where(id => families.Any(id.StartsWith) && guides.For(id) is null));
    }
}
