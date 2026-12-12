using System.Net;

namespace AzureIoT.Rest.Tests;

public class InfrastructureTests
{
    [Fact]
    public async Task Link_patches_the_namespace_and_waits_for_succeeded()
    {
        var (arm, handler) = Make.Arm();
        static string Ns(string state) => """{"properties":{"messaging":{"endpoints":{"h":{"linkingState":"STATE"} } } } }""".Replace("STATE", state);
        handler.Enqueue(HttpStatusCode.OK, """{"properties":{}}""")
            .Enqueue(HttpStatusCode.OK, "{}")
            .Enqueue(HttpStatusCode.OK, Ns("Updating"))
            .Enqueue(HttpStatusCode.OK, Ns("Succeeded"));

        var state = await new Adr(arm, Make.Sub, Make.Rg, "ns").LinkHubAsync("h", "/subscriptions/x/hub");

        Assert.Equal("Succeeded", state["linkingState"]!.GetValue<string>());
        Assert.Equal(HttpMethod.Patch, handler.Requests[1].Method);
        Assert.Contains("\"messaging\"", handler.Requests[1].Body);
    }

    [Fact]
    public async Task Route_is_added_beside_the_existing_ones_and_removed_again()
    {
        var (arm, handler) = Make.Arm();
        const string hub = """{"location":"uksouth","properties":{"routing":{"routes":[{"name":"keep"}],"endpoints":{}}}}""";
        handler.Enqueue(HttpStatusCode.OK, hub).Enqueue(HttpStatusCode.OK, "{}")
            .Enqueue(HttpStatusCode.OK, hub);
        var hubs = new IotHubs(arm, Make.Sub, Make.Rg);

        await hubs.SetEventHubRouteAsync("h", "fab", "Endpoint=sb://x/;EntityPath=e");
        Assert.False(await hubs.RemoveEventHubRouteAsync("h", "fab"));

        var put = handler.Requests[1];
        Assert.Equal(HttpMethod.Put, put.Method);
        Assert.Contains("\"keep\"", put.Body);
        Assert.Contains("keyBased", put.Body);
        Assert.Equal(3, handler.Requests.Count);
    }
}
