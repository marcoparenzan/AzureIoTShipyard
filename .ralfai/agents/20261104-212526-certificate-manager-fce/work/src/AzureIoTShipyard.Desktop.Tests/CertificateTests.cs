using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AzureIoTShipyard.Desktop.Core;
using Xunit;

namespace AzureIoTShipyard.Desktop.Tests;

public sealed class CertificateTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "shipyard-cert-" + Guid.NewGuid().ToString("N"));
    private readonly ProjectInfo project;
    private readonly ProjectCertificateService service;
    public CertificateTests()
    {
        project = new("one", Path.Combine(root, "projects", "one"));
        Directory.CreateDirectory(project.Path);
        service = new(root);
    }

    private static X509Certificate2 Certificate(bool expired = false)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Shipyard public test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(expired ? -1 : 10));
    }
    private Task<ProjectCertificateMetadata> Import(byte[] bytes, string name = "test.cer", ProjectInfo? target = null, CancellationToken token = default)
        => service.ImportAsync(target ?? project, name, new MemoryStream(bytes), token);

    [Fact]
    public async Task DerAndPemDeduplicateCanonicalPublicBytesAndExposeUtcMetadata()
    {
        using var cert = Certificate();
        var der = cert.Export(X509ContentType.Cert);
        var first = await Import(der);
        var second = await Import(Encoding.UTF8.GetBytes(cert.ExportCertificatePem()), "public.pem");
        Assert.Equal(first, second);
        Assert.Equal(cert.GetCertHashString(HashAlgorithmName.SHA256), first.ThumbprintSha256);
        Assert.Equal(cert.Subject, first.Subject);
        Assert.Equal(cert.Issuer, first.Issuer);
        Assert.Equal(TimeSpan.Zero, first.NotBeforeUtc!.Value.Offset);
        Assert.Equal(TimeSpan.Zero, first.NotAfterUtc!.Value.Offset);
        Assert.False(first.IsExpired);
        Assert.Equal(first, Assert.Single(service.List(project)));
        var file = Assert.Single(Directory.GetFiles(Path.Combine(project.Path, "certificates", "imported")));
        Assert.Equal(first.ThumbprintSha256 + ".cer", Path.GetFileName(file));
        Assert.Equal(der, File.ReadAllBytes(file));
        using var persisted = X509CertificateLoader.LoadCertificateFromFile(file);
        Assert.False(persisted.HasPrivateKey);
        var other = new ProjectInfo("two", Path.Combine(root, "projects", "two"));
        Directory.CreateDirectory(other.Path);
        Assert.Empty(service.List(other));
    }

    [Fact]
    public async Task ExpiryMalformedInventoryAndProtectedPfxAreListedWithoutParsingKeys()
    {
        using var cert = Certificate(true);
        var imported = await Import(cert.RawData);
        Assert.True(imported.IsExpired);
        Assert.Equal("Expired", imported.Status);
        var directory = Path.Combine(project.Path, "certificates");
        File.WriteAllText(Path.Combine(directory, "broken.pem"), "-----BEGIN CERTIFICATE-----\n!\n-----END CERTIFICATE-----");
        File.WriteAllBytes(Path.Combine(directory, "protected.pfx"), cert.Export(X509ContentType.Pfx, "never-ask"));
        var items = service.List(project);
        Assert.Equal(3, items.Count);
        var pfx = Assert.Single(items.Where(i => i.Filename == "protected.pfx"));
        Assert.Equal("Protected / not parsed", pfx.Status);
        Assert.Null(pfx.Subject); Assert.Null(pfx.ThumbprintSha256);
        Assert.Equal("Invalid / not parsed", items.Single(i => i.Filename == "broken.pem").Status);
    }

    [Theory]
    [InlineData("../test.cer")][InlineData("a\\test.pem")][InlineData("/test.crt")]
    [InlineData("x.pfx")][InlineData("x.p12")][InlineData("C:x.cer")][InlineData("x.key")]
    public async Task UnsafeOrNonPublicFilenamesAreRejected(string filename)
    {
        using var cert = Certificate();
        await Assert.ThrowsAsync<ArgumentException>(() => Import(cert.RawData, filename));
        Assert.False(Directory.Exists(Path.Combine(project.Path, "certificates")));
    }

    [Fact]
    public async Task RejectsPrivateKeysPfxBundlesMalformedAndTrailingBytesWithoutPersisting()
    {
        using var cert = Certificate();
        using var key = RSA.Create(2048);
        byte[][] bad = [[], Encoding.UTF8.GetBytes("not a certificate"),
            Encoding.UTF8.GetBytes("-----BEGIN CERTIFICATE-----\n!!!!\n-----END CERTIFICATE-----"),
            Encoding.UTF8.GetBytes(cert.ExportCertificatePem() + "\n" + key.ExportPkcs8PrivateKeyPem()),
            Encoding.UTF8.GetBytes(key.ExportEncryptedPkcs8PrivateKeyPem("password", new(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000))),
            Encoding.UTF8.GetBytes(cert.ExportCertificatePem() + "\n" + cert.ExportCertificatePem()),
            cert.Export(X509ContentType.Pfx, "password"), [..cert.RawData, 1, 2, 3]];
        foreach (var bytes in bad) await Assert.ThrowsAsync<InvalidDataException>(() => Import(bytes, "bad.pem"));
        Assert.False(Directory.Exists(Path.Combine(project.Path, "certificates")));
    }

    [Fact]
    public async Task BoundedAndCancelledStreamsNeverCreateFiles()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Import(new byte[ProjectCertificateService.MaximumImportBytes + 1]));
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Import([1], token: cancellation.Token));
        Assert.False(Directory.Exists(Path.Combine(project.Path, "certificates")));
    }

    [Fact]
    public async Task InvalidProjectsAndTraversalAreRejectedBeforeImport()
    {
        ProjectInfo[] invalid = [new("one", Path.Combine(root, "projects", "two", "..", "one")),
            new("one", root), new("two", project.Path), new("../one", project.Path), new("nested", Path.Combine(project.Path, "nested"))];
        foreach (var item in invalid)
        {
            Assert.Throws<ArgumentException>(() => service.List(item));
            await Assert.ThrowsAsync<ArgumentException>(() => Import([1], target: item));
        }
        var missing = new ProjectInfo("missing", Path.Combine(root, "projects", "missing"));
        Assert.Throws<DirectoryNotFoundException>(() => service.List(missing));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => Import([1], target: missing));
    }

    [Theory]
    [InlineData("project")][InlineData("certificates")][InlineData("imported")][InlineData("file")][InlineData("dangling")]
    public async Task RejectsDirectoryAndDestinationLinksIncludingDanglingLinks(string location)
    {
        using var cert = Certificate();
        var entry = await Import(cert.RawData);
        var outside = Path.Combine(root, "outside"); Directory.CreateDirectory(outside);
        var destination = Path.Combine(project.Path, "certificates", entry.Filename);
        string link;
        if (location is "file" or "dangling")
        {
            link = destination;
            File.Delete(link);
            var target = Path.Combine(outside, "public.cer");
            if (location == "file") File.WriteAllBytes(target, cert.RawData);
            File.CreateSymbolicLink(link, target);
        }
        else
        {
            link = location switch { "project" => project.Path, "certificates" => Path.Combine(project.Path, "certificates"), _ => Path.Combine(project.Path, "certificates", "imported") };
            Directory.Delete(link, true); Directory.CreateSymbolicLink(link, outside);
        }
        try
        {
            Assert.Throws<InvalidDataException>(() => service.List(project));
            await Assert.ThrowsAsync<InvalidDataException>(() => Import(cert.RawData));
        }
        finally { if (location is "file" or "dangling") File.Delete(link); else Directory.Delete(link); }
    }

    [Fact]
    public async Task ExistingDestinationIsNeverOverwrittenAndRootLinksAreRejected()
    {
        using var cert = Certificate();
        var entry = await Import(cert.RawData);
        var path = Path.Combine(project.Path, "certificates", entry.Filename);
        File.WriteAllText(path, "unrelated data");
        await Assert.ThrowsAsync<InvalidDataException>(() => Import(cert.RawData));
        Assert.Equal("unrelated data", File.ReadAllText(path));
        var alias = Path.Combine(root, "alias"); Directory.CreateSymbolicLink(alias, Path.Combine(root, "projects"));
        try { Assert.Throws<InvalidDataException>(() => new ProjectCertificateService(alias)); }
        finally { Directory.Delete(alias); }
    }

    [Fact]
    public async Task ConcurrentInstancesDeduplicate()
    {
        using var cert = Certificate();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => new ProjectCertificateService(root).ImportAsync(project, "one.cer", new MemoryStream(cert.RawData))));
        Assert.Single(service.List(project));
        Assert.Single(Directory.GetFiles(Path.Combine(project.Path, "certificates", "imported")));
    }
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
