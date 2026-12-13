using System.Net;
using System.Text;
using DotNetAzureHarness.Rest;
using DotNetAzureHarness.RestCore.Arm;
using DotNetAzureHarness.RestCore.Auth;
using DotNetAzureHarness.RestCore.Http;

namespace Shipyard.Scenarios.Tests;

public class ProviderTests
{
    [Fact]
    public async Task Missing_providers_are_registered_and_waited_for()
    {
        var azure = new FakeProviders();
        using var rest = new RestClient(new HttpClient(azure), new RestClientOptions { MaxRetries = 0 });
        var groups = new ResourceGroups(new ArmClient(rest, new Tokens()), "s");

        await Infrastructure.RegisterProvidersAsync(groups, _ => { }, (_, _) => Task.CompletedTask, CancellationToken.None);

        Assert.Equal(["Microsoft.DeviceRegistry", "Microsoft.EventGrid"], azure.Registered);
        Assert.Contains("Microsoft.Devices", Infrastructure.Providers);
    }

    // Microsoft.Devices is registered already; the others become so one read after the request.
    private sealed class FakeProviders : HttpMessageHandler
    {
        private readonly Dictionary<string, int> reads = [];

        public List<string> Registered { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var parts = request.RequestUri!.AbsolutePath.Split('/');
            var provider = parts[4];
            if (request.Method == HttpMethod.Post)
                Registered.Add(provider);
            var ready = provider == "Microsoft.Devices" || (Registered.Contains(provider) && (reads[provider] = reads.GetValueOrDefault(provider) + 1) > 1);
            var body = $$"""{"registrationState":"{{(ready ? "Registered" : "NotRegistered")}}"}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class Tokens : ITokenProvider
    {
        public ValueTask<AccessToken> GetTokenAsync(string resource, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new AccessToken("tok", DateTimeOffset.UtcNow.AddHours(1)));
    }
}
