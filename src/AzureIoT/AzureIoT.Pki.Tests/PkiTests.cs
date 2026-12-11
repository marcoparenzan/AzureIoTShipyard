using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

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

public class PkiTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Pem_is_lf_only_64_columns_and_ends_with_newline()
    {
        var pem = Pem.Encode("CERTIFICATE", new byte[100]);
        Assert.DoesNotContain("\r", pem);
        Assert.StartsWith("-----BEGIN CERTIFICATE-----\n", pem);
        Assert.EndsWith("-----END CERTIFICATE-----\n", pem);
        Assert.All(pem.Split('\n').Where(l => !l.StartsWith("-----") && l.Length > 0), l => Assert.True(l.Length <= 64));
    }

    [Fact]
    public void Pem_files_have_no_bom()
    {
        using var dir = new TempDir();
        var path = System.IO.Path.Combine(dir.Path, "x.pem");
        Pem.WriteFile(path, Pem.Encode("CERTIFICATE", new byte[3]));
        Assert.Equal((byte)'-', File.ReadAllBytes(path)[0]);
    }

    [Fact]
    public void Ca_has_the_wpc_extensions_and_backdated_validity()
    {
        using var ca = CertificateAuthority.Create("Shipyard Test CA", T0);
        var c = ca.Certificate;

        Assert.Equal("CN=Shipyard Test CA", c.Subject);
        var bc = c.Extensions.OfType<X509BasicConstraintsExtension>().Single();
        Assert.True(bc.CertificateAuthority && bc.Critical && !bc.HasPathLengthConstraint);
        var ku = c.Extensions.OfType<X509KeyUsageExtension>().Single();
        Assert.Equal(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, ku.KeyUsages);
        Assert.True(ku.Critical);
        Assert.Single(c.Extensions.OfType<X509SubjectKeyIdentifierExtension>());
        Assert.Equal(T0.AddDays(-1), new DateTimeOffset(c.NotBefore.ToUniversalTime()));
        Assert.Equal(T0.AddDays(1825), new DateTimeOffset(c.NotAfter.ToUniversalTime()));
        Assert.Equal("1.2.840.10045.2.1", c.PublicKey.Oid.Value); // EC
        Assert.Equal(384, c.GetECDsaPublicKey()!.KeySize);
        Assert.Equal("1.2.840.10045.4.3.3", c.SignatureAlgorithm.Value); // ecdsa-with-SHA384
    }

    [Fact]
    public void Bootstrap_credential_is_a_client_leaf_that_chains_to_the_ca()
    {
        using var ca = CertificateAuthority.Create("DPS Bootstrap CA robots", T0);
        using var cred = ca.IssueBootstrapCredential("robot-01", T0.AddHours(1));
        var leaf = cred.Certificate;

        Assert.Equal("CN=robot-01", leaf.Subject);
        Assert.Equal(ca.Certificate.Subject, leaf.Issuer);
        var bc = leaf.Extensions.OfType<X509BasicConstraintsExtension>().Single();
        Assert.False(bc.CertificateAuthority);
        Assert.True(bc.Critical);
        Assert.Equal(X509KeyUsageFlags.DigitalSignature, leaf.Extensions.OfType<X509KeyUsageExtension>().Single().KeyUsages);
        Assert.Equal(PkiDefaults.ClientAuthOid, leaf.Extensions.OfType<X509EnhancedKeyUsageExtension>().Single().EnhancedKeyUsages[0].Value);
        Assert.Equal(T0.AddHours(1).AddMinutes(-5), new DateTimeOffset(leaf.NotBefore.ToUniversalTime()));
        Assert.Equal(T0.AddHours(1).AddDays(30), new DateTimeOffset(leaf.NotAfter.ToUniversalTime()));
        Assert.Equal(16, leaf.SerialNumberBytes.Length);
        Assert.True((leaf.SerialNumberBytes.Span[0] & 0x80) == 0, "serial must be positive"); // big-endian, as written

        var result = ChainValidator.Validate(leaf, [ca.Certificate], at: T0.AddDays(1));
        Assert.True(result.IsValid, string.Join("; ", result.Problems));
        Assert.Equal(["CN=robot-01", "CN=DPS Bootstrap CA robots"], result.Subjects);

        var chain = Pem.ReadCertificates(cred.ChainPem);
        Assert.Equal(2, chain.Count);
        Assert.Equal(leaf.Thumbprint, chain[0].Thumbprint);
        Assert.Equal(ca.Certificate.Thumbprint, chain[1].Thumbprint);
    }

    [Fact]
    public void Leaf_never_starts_before_its_ca()
    {
        using var ca = CertificateAuthority.Create("CA", T0);
        using var cred = ca.IssueBootstrapCredential("d1", T0.AddDays(-1)); // the "simulated clock" case of WPC
        Assert.Equal(ca.Certificate.NotBefore, cred.Certificate.NotBefore);
    }

    [Fact]
    public void Leaf_from_another_ca_does_not_validate()
    {
        using var ca = CertificateAuthority.Create("CA one", T0);
        using var other = CertificateAuthority.Create("CA two", T0);
        using var cred = other.IssueBootstrapCredential("d1", T0);
        Assert.False(ChainValidator.Validate(cred.Certificate, [ca.Certificate], at: T0.AddHours(1)).IsValid);
    }

    [Fact]
    public void Expired_leaf_does_not_validate()
    {
        using var ca = CertificateAuthority.Create("CA", T0);
        using var cred = ca.IssueBootstrapCredential("d1", T0);
        var r = ChainValidator.Validate(cred.Certificate, [ca.Certificate], at: T0.AddDays(31));
        Assert.False(r.IsValid);
        Assert.Contains(r.Problems, p => p.Contains("NotTimeValid", StringComparison.Ordinal));
    }

    [Fact]
    public void Common_name_cannot_inject_attributes()
    {
        using var ca = CertificateAuthority.Create("CA", T0);
        using var cred = ca.IssueBootstrapCredential("evil, O=Contoso", T0);
        var rdns = cred.Certificate.SubjectName.EnumerateRelativeDistinguishedNames().ToList();
        Assert.Single(rdns);
        Assert.Equal("evil, O=Contoso", rdns[0].GetSingleElementValue());
    }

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
    public void FromPem_refuses_a_non_ca_certificate()
    {
        using var self = ClientCredential.CreateSelfSigned("d1", T0);
        Assert.Throws<ArgumentException>(() => CertificateAuthority.FromPem(self.CertificatePem, self.KeyPem));
    }

    [Fact]
    public void Verification_certificate_has_the_code_as_cn_and_is_signed_by_the_ca()
    {
        using var ca = CertificateAuthority.Create("CA", T0);
        using var v = ca.IssueVerificationCertificate("7F3A9C", T0);
        Assert.Equal("CN=7F3A9C", v.Subject);
        Assert.Equal(T0.AddDays(2), new DateTimeOffset(v.NotAfter.ToUniversalTime()));
        Assert.False(v.HasPrivateKey);
        Assert.True(ChainValidator.Validate(v, [ca.Certificate], at: T0.AddHours(1), requireClientAuth: false).IsValid);
    }

    [Fact]
    public void Csr_has_the_registration_id_and_base64_der_for_dps()
    {
        using var csr = SigningRequest.Create("robot-01");
        Assert.True(SigningRequest.IsValidFor(csr.Der, "robot-01"));
        Assert.False(SigningRequest.IsValidFor(csr.Der, "robot-02"));
        Assert.Equal(csr.Der, Convert.FromBase64String(csr.Base64Der));
        Assert.DoesNotContain("-----", csr.Base64Der);
        Assert.StartsWith("-----BEGIN CERTIFICATE REQUEST-----\n", csr.Pem);
        var tampered = (byte[])csr.Der.Clone();
        tampered[^1] ^= 0xFF;
        Assert.False(SigningRequest.IsValidFor(tampered, "robot-01"));
    }

    [Fact]
    public void Csr_key_binds_to_the_certificate_issued_for_it()
    {
        using var csr = SigningRequest.Create("robot-01");
        using var ca = CertificateAuthority.Create("Issuing CA stand-in", T0);
        using var issued = ca.IssueClientCertificate("robot-01", csr.Key, T0);
        using var bound = csr.Bind(issued);
        Assert.True(bound.HasPrivateKey);
    }

    [Fact]
    public void Self_signed_device_certificate_matches_notebook_05()
    {
        using var cred = ClientCredential.CreateSelfSigned("robot-01", T0);
        var s = CertificateSummary.Of(cred.Certificate, T0);
        Assert.True(s.IsSelfSigned);
        Assert.False(s.IsCa);
        Assert.Equal(365, s.DaysLeft); // NotAfter = T0 + 365 days; the 5-minute backdate moves only NotBefore
        Assert.Equal(40, s.Sha1Thumbprint.Length);
        Assert.Equal(cred.Certificate.Thumbprint, s.Sha1Thumbprint);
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
    public void Summary_of_first_certificate_ignores_keys_in_the_same_file()
    {
        using var ca = CertificateAuthority.Create("CA", T0);
        using var cred = ca.IssueBootstrapCredential("d1", T0);
        var s = CertificateSummary.OfFirstIn(cred.KeyPem + cred.ChainPem, T0);
        Assert.Equal("CN=d1", s.Subject);
        Assert.Equal("CN=CA", s.Issuer);
        Assert.Equal(30, s.DaysLeft);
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
        using var chain = new FakeAdrChain(T0, ChainValidator.AdrExtensionOid);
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
        using var chain = new FakeAdrChain(T0, ChainValidator.AdrExtensionOid, "1.2.3.4.5");
        var r = ChainValidator.Validate(chain.Leaf, [chain.Root], [chain.Ica], ChainValidationOptions.AdrDevice with { At = T0.AddHours(1) });
        Assert.False(r.IsValid);
        Assert.Contains("unknown critical extension 1.2.3.4.5", r.Problems);
    }

    [Fact]
    public void Adr_tolerance_does_not_excuse_an_untrusted_root()
    {
        using var chain = new FakeAdrChain(T0, ChainValidator.AdrExtensionOid);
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
