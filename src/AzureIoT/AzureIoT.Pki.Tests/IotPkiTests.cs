using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

using DotNetAzureHarness.Pki;

namespace AzureIoT.Pki.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pki-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(Path))
            Directory.Delete(Path, recursive: true);
    }
}

public class IotPkiTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void LoadOrCreate_never_regenerates_an_existing_ca()
    {
        using var dir = new TempDir();
        var (first, created1) = CertificateAuthority.LoadOrCreateBootstrap(dir.Path, "robots", T0);
        var (second, created2) = CertificateAuthority.LoadOrCreateBootstrap(dir.Path, "robots", T0.AddDays(10));
        using (first)
        using (second)
        {
            Assert.True(created1);
            Assert.False(created2);
            Assert.Equal(first.Certificate.Thumbprint, second.Certificate.Thumbprint);
            Assert.Equal("CN=DPS Bootstrap CA robots", second.Certificate.Subject);
            Assert.True(File.Exists(System.IO.Path.Combine(dir.Path, "bootstrap-ca-robots", "ca.pem")));
            Assert.True(File.Exists(System.IO.Path.Combine(dir.Path, "bootstrap-ca-robots", "ca-key.pem")));
            using var cred = second.IssueBootstrapCredential("robot-01", T0);
            Assert.True(ChainValidator.Validate(cred.Certificate, [first.Certificate], at: T0.AddHours(1)).IsValid);
        }
    }

    [Fact]
    public void Credential_round_trips_through_files()
    {
        using var dir = new TempDir();
        using var ca = CertificateAuthority.Create("CA", T0);
        using var cred = ca.IssueBootstrapCredential("truck-01", T0);
        var files = cred.SaveAsBootstrap(dir.Path);

        using var loaded = ClientCredential.FromPem(File.ReadAllText(files.Chain), File.ReadAllText(files.Key));
        Assert.Equal(cred.Certificate.Thumbprint, loaded.Certificate.Thumbprint);
        Assert.Equal(ca.Certificate.Thumbprint, loaded.Issuer!.Thumbprint);
        using var tls = loaded.WithPrivateKey();
        Assert.True(tls.HasPrivateKey);
    }

    [Fact]
    public void Issued_chain_from_registration_accepts_both_shapes_and_skips_garbage()
    {
        using var chain = new FakeAdrChain(T0);
        var items = new JsonArray(Convert.ToBase64String(chain.Leaf.RawData), "not-base64!", Convert.ToBase64String(chain.Ica.RawData), Convert.ToBase64String(chain.Root.RawData));
        var wrapped = new JsonObject { ["operationId"] = "x", ["registrationState"] = new JsonObject { ["issuedCertificateChain"] = items.DeepClone() } }.ToJsonString();
        var flat = new JsonObject { ["issuedCertificateChain"] = items.DeepClone() }.ToJsonString();

        var (a, skippedA) = IssuedChain.FromRegistration(wrapped);
        var (b, _) = IssuedChain.FromRegistration(flat);

        Assert.Equal(3, a.Count);
        Assert.Equal(1, skippedA);
        Assert.Equal(a.Select(c => c.Thumbprint), b.Select(c => c.Thumbprint));
        Assert.Equal(chain.Leaf.Thumbprint, a[0].Thumbprint);
    }

    [Fact]
    public void Issued_chain_files_and_adr_ca_export_without_trailing_newline()
    {
        using var dir = new TempDir();
        using var chain = new FakeAdrChain(T0);
        var certs = new[] { chain.Leaf, chain.Ica, chain.Root };

        var paths = IssuedChain.Save(dir.Path, certs);
        Assert.Equal(["issued-01.pem", "issued-02.pem", "issued-03.pem", "issued-chain.pem"], paths.Select(System.IO.Path.GetFileName));
        var reloaded = Pem.ReadCertificates(File.ReadAllText(paths[^1]));
        Assert.Equal(certs.Select(c => c.Thumbprint), reloaded.Select(c => c.Thumbprint));

        var adr = AdrCaCertificates.FromIssuedChain(reloaded);
        var (ica, root, trust) = adr.Save(dir.Path);
        Assert.False(File.ReadAllText(ica).EndsWith('\n'));
        Assert.False(File.ReadAllText(trust).EndsWith('\n'));
        Assert.Equal(chain.Ica.Thumbprint, Pem.ReadCertificates(File.ReadAllText(ica)).Single().Thumbprint);
        Assert.Equal(chain.Root.Thumbprint, Pem.ReadCertificates(File.ReadAllText(root)).Single().Thumbprint);
        Assert.Equal(2, Pem.ReadCertificates(File.ReadAllText(trust)).Count);

        // The device certificate validates with the Root as anchor and the Issuing CA as intermediate (what Event Grid / the cert API do).
        Assert.True(ChainValidator.Validate(chain.Leaf, [adr.RootCa], [adr.IssuingCa], T0.AddHours(1)).IsValid);
        Assert.Throws<ArgumentException>(() => AdrCaCertificates.FromIssuedChain([chain.Leaf]));
    }

    [Fact]
    public void Adr_extension_is_refused_by_strict_validation_and_tolerated_on_the_leaf_by_name()
    {
        using var chain = new FakeAdrChain(T0, IotPkiExtensions.AdrExtensionOid);
        var at = T0.AddHours(1);

        var strict = ChainValidator.Validate(chain.Leaf, [chain.Root], [chain.Ica], at);
        Assert.False(strict.IsValid);
        Assert.Contains(strict.Problems, p => p.Contains("HasNotSupportedCriticalExtension", StringComparison.Ordinal));

        var tolerant = ChainValidator.Validate(chain.Leaf, [chain.Root], [chain.Ica], ChainValidationOptions.AdrDevice with { At = at });
        Assert.True(tolerant.IsValid, string.Join("; ", tolerant.Problems));
        Assert.Equal(3, tolerant.Subjects.Count);
    }

    [Fact]
    public void Adr_tolerance_still_refuses_any_other_unknown_critical_extension()
    {
        using var chain = new FakeAdrChain(T0, IotPkiExtensions.AdrExtensionOid, "1.2.3.4.5");
        var r = ChainValidator.Validate(chain.Leaf, [chain.Root], [chain.Ica], ChainValidationOptions.AdrDevice with { At = T0.AddHours(1) });
        Assert.False(r.IsValid);
        Assert.Contains("unknown critical extension 1.2.3.4.5", r.Problems);
    }

    [Fact]
    public void Adr_tolerance_does_not_excuse_an_untrusted_root()
    {
        using var chain = new FakeAdrChain(T0, IotPkiExtensions.AdrExtensionOid);
        using var other = CertificateAuthority.Create("Someone else", T0);
        var r = ChainValidator.Validate(chain.Leaf, [other.Certificate], [chain.Ica], ChainValidationOptions.AdrDevice with { At = T0.AddHours(1) });
        Assert.False(r.IsValid);
    }

    /// <summary>A three-level chain shaped like the one ADR issues: Root CA, Issuing CA, device (P-384).</summary>
    private sealed class FakeAdrChain : IDisposable
    {
        public FakeAdrChain(DateTimeOffset now, params string[] criticalLeafExtensions)
        {
            using var root = CertificateAuthority.Create("Fake ADR Root", now);
            using var icaKey = EcKeys.CreateP384();
            var icaReq = new CertificateRequest("CN=Fake ADR Issuing CA", icaKey, HashAlgorithmName.SHA384);
            icaReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
            icaReq.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            icaReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(icaReq.PublicKey, false));
            using var ica = icaReq.Create(root.Certificate, now.AddHours(-1), now.AddDays(100), PkiDefaults.NewSerialNumber());
            using var icaWithKey = ica.CopyWithPrivateKey(icaKey);
            using var deviceKey = EcKeys.CreateP384();
            var leafReq = new CertificateRequest("CN=robot-01", deviceKey, HashAlgorithmName.SHA384);
            leafReq.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(PkiDefaults.ClientAuthOid)], false));
            foreach (var oid in criticalLeafExtensions)
                leafReq.CertificateExtensions.Add(new X509Extension(new Oid(oid), new byte[] { 0x04, 0x20 }.Concat(new byte[32]).ToArray(), critical: true));
            using var leaf = leafReq.Create(icaWithKey, now.AddMinutes(-5), now.AddDays(7), PkiDefaults.NewSerialNumber());
            Root = X509CertificateLoader.LoadCertificate(root.Certificate.RawData);
            Ica = X509CertificateLoader.LoadCertificate(ica.RawData);
            Leaf = X509CertificateLoader.LoadCertificate(leaf.RawData);
        }

        public X509Certificate2 Root { get; }

        public X509Certificate2 Ica { get; }

        public X509Certificate2 Leaf { get; }

        public void Dispose()
        {
            Root.Dispose();
            Ica.Dispose();
            Leaf.Dispose();
        }
    }
}
