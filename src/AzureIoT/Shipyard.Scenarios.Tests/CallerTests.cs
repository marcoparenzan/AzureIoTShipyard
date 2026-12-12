using System.Buffers.Text;
using System.Text;
using DotNetAzureHarness.RestCore.Auth;

namespace Shipyard.Scenarios.Tests;

public class CallerTests
{
    private static AccessToken Token(string claims) =>
        new("h." + Base64Url.EncodeToString(Encoding.UTF8.GetBytes(claims)) + ".s", DateTimeOffset.UtcNow.AddHours(1));

    [Fact]
    public void Caller_comes_from_the_token_claims()
    {
        Assert.Equal(("o1", "User"), Infrastructure.ReadCaller(Token("""{"oid":"o1"}""")));
        Assert.Equal(("o2", "ServicePrincipal"), Infrastructure.ReadCaller(Token("""{"oid":"o2","idtyp":"app"}""")));
    }
}
