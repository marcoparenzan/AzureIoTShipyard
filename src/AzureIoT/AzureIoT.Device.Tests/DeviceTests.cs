using System.Net;
using System.Text.Json.Nodes;
using AzureIoT.Pki;
using DotNetAzureHarness.RestCore.Http;
using DotNetAzureHarness.Pki;

namespace AzureIoT.Device.Tests;

public class DeviceTests
{
    private static (RestClient Client, QueueHandler Handler) Make()
    {
        var handler = new QueueHandler();
        return (new RestClient(new HttpClient(handler), new RestClientOptions { Delay = (_, _) => Task.CompletedTask }), handler);
    }

    [Fact]
    public async Task Register_sends_the_csr_polls_and_reads_the_issued_chain()
    {
        var (rest, h) = Make();
        using var ca = CertificateAuthority.Create("test ca");
        using var cred = ca.IssueBootstrapCredential("d1");
        var issued = Convert.ToBase64String(cred.Certificate.RawData);
        h.Enqueue(HttpStatusCode.Accepted, """{"operationId":"op1","status":"assigning"}""", ("Retry-After", "1"))
         .Enqueue(HttpStatusCode.OK, $$$"""{"operationId":"op1","status":"assigned","registrationState":{"status":"assigned","assignedHub":"h1.azure-devices.net","deviceId":"d1","issuedCertificateChain":["{{{issued}}}"]}}""");
        var r = await new ProvisioningClient(rest, "0ne1", delay: (_, _) => Task.CompletedTask).RegisterAsync("d1", "Q1NS");
        Assert.Equal("h1.azure-devices.net", r.AssignedHub);
        Assert.Single(r.IssuedChain);
        Assert.Equal("https://global.azure-devices-provisioning.net/0ne1/registrations/d1/register?api-version=2026-11-01", h.Requests[0].Uri.ToString());
        Assert.Equal("Q1NS", JsonNode.Parse(h.Requests[0].Body!)!["csr"]!.GetValue<string>());
        Assert.EndsWith("/registrations/d1/operations/op1?api-version=2026-11-01", h.Requests[1].Uri.ToString());
    }

    [Fact]
    public async Task Register_reports_a_failed_assignment()
    {
        var (rest, h) = Make();
        h.Enqueue(HttpStatusCode.OK, """{"status":"failed","registrationState":{"errorCode":400207,"errorMessage":"no"}}""");
        var ex = await Assert.ThrowsAsync<RegistrationFailedException>(() => new ProvisioningClient(rest, "0ne1").RegisterAsync("d1"));
        Assert.Equal("400207", ex.ErrorCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, true)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    public async Task Telemetry_tells_accepted_from_refused(HttpStatusCode status, bool accepted)
    {
        var (rest, h) = Make();
        h.Enqueue(status);
        Assert.Equal(accepted, await new HubTelemetry(rest, "h1.azure-devices.net", "d1").SendAsync(new JsonObject { ["t"] = 1 }));
        Assert.EndsWith("/devices/d1/messages/events?api-version=2021-04-12", h.Requests[0].Uri.ToString());
    }

    [Fact]
    public void Http_client_needs_a_private_key()
    {
        using var ca = CertificateAuthority.Create("test ca");
        using var cred = ca.IssueBootstrapCredential("d1");
        Assert.Throws<ArgumentException>(() => DeviceHttp.Create(cred.Certificate));
        using var withKey = cred.WithPrivateKey();
        using var http = DeviceHttp.Create(withKey);
        Assert.NotNull(http);
    }
}
