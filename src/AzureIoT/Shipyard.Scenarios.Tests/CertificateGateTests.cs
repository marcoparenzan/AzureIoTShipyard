using AzureIoT.Pki;
using DotNetAzureHarness.Pki;

namespace Shipyard.Scenarios.Tests;

public class CertificateGateTests
{
    [Fact]
    public void The_device_id_sent_to_the_hub_is_the_one_of_the_certificate()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using var ca = CertificateAuthority.LoadOrCreate(Path.Combine(folder, "ca"), "Test CA").Ca;
            using var issued = ca.IssueCredential("shy-classic-dev-01", validity: TimeSpan.FromDays(1));
            using var certificate = issued.WithPrivateKey();

            Assert.Equal("shy-classic-dev-01", ScenarioContext.DeviceIdOf(certificate));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Only_certificates_of_the_trusted_authority_get_in()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using var ca = CertificateAuthority.LoadOrCreate(Path.Combine(folder, "ca"), "Test CA").Ca;
            using var issued = ca.IssueBootstrapCredential("robot-01");
            using var stranger = ClientCredential.CreateSelfSigned("robot-01");
            using var good = issued.WithPrivateKey();
            using var bad = stranger.WithPrivateKey();

            var accepted = await CertificateGate.TryAsync(good, [ca.Certificate], [], new ChainValidationOptions());
            var refused = await CertificateGate.TryAsync(bad, [ca.Certificate], [], new ChainValidationOptions());

            Assert.Equal("robot-01", accepted.Name);
            Assert.Null(refused.Name);
            Assert.NotEqual("no certificate", refused.Reason);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
