using System.Net;

namespace AzureIoT.Rest.Tests;

public class InfrastructureTests
{
    [Fact]
    public async Task Role_assignment_uses_the_same_name_on_a_rerun()
    {
        var (arm, handler) = Make.Arm();
        handler.Enqueue(HttpStatusCode.NotFound).Enqueue(HttpStatusCode.Created, "{}")
            .Enqueue(HttpStatusCode.OK, "{}");
        var roles = new RoleAssignments(arm, Make.Sub);
        var scope = $"/subscriptions/{Make.Sub}/resourceGroups/{Make.Rg}";

        Assert.True(await roles.EnsureAsync(scope, RoleAssignments.Contributor, "p1"));
        Assert.False(await roles.EnsureAsync(scope, RoleAssignments.Contributor, "p1"));
        Assert.Equal(handler.Requests[0].Uri.AbsolutePath, handler.Requests[2].Uri.AbsolutePath);
        Assert.Contains("ServicePrincipal", handler.Requests[1].Body);
    }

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
}
