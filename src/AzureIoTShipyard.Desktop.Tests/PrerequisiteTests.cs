using AzureIoTShipyard.Desktop.Core;
using Xunit;
namespace AzureIoTShipyard.Desktop.Tests;
public class PrerequisiteTests
{
    [Fact] public async Task UsesFallbackAndReportsMissingComponents()
    {
        var calls = new List<string>();
        var service = new LocalPrerequisiteService((exe,args,token) => { calls.Add(exe); return Task.FromResult(new ProbeResult(exe == "powershell.exe" && !args.Last().Contains("Get-Module") ? 0 : 2,"test")); });
        var results=await service.CheckAsync(default);
        Assert.Equal(4,results.Count); Assert.True(results[0].Available); Assert.False(results[1].Available); Assert.False(results[2].Available); Assert.Contains("powershell.exe",calls);
    }
    [Fact] public async Task SuccessfulReadOnlyProbesDoNotLoginOrInstall()
    {
        var commands = new List<string>();
        var service=new LocalPrerequisiteService((exe,args,token)=>{commands.Add(string.Join(" ",args));return Task.FromResult(new ProbeResult(0,"1.0"));});
        var results=await service.CheckAsync(default); Assert.All(results,r=>Assert.True(r.Available));
        Assert.DoesNotContain(commands,c=>c.Contains("login")||c.Contains("Install-Module"));
    }
    [Fact] public async Task CancellationPropagates()
    {
        using var token=new CancellationTokenSource();token.Cancel();
        var service=new LocalPrerequisiteService((exe,args,ct)=>Task.FromCanceled<ProbeResult>(ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>service.CheckAsync(token.Token));
    }
}
