using AzureIoTShipyard.Desktop.Core;
using AzureIoTShipyard.Desktop.Components;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
public sealed class PrerequisitesTests : TestContext
{
    [Fact] public void ShowsReadOnlyLocalProbeResults()
    {
        Services.AddSingleton(new LocalPrerequisiteService((exe,args,ct)=>Task.FromResult(new ProbeResult(0,"test-version"))));
        var view=RenderComponent<Prerequisites>();
        view.WaitForAssertion(()=>Assert.Contains("test-version",view.Markup));
        Assert.Contains("Az.Accounts",view.Markup); Assert.Contains("Azure CLI",view.Markup);
        Assert.Contains("Non installano componenti",view.Markup);
    }
}
