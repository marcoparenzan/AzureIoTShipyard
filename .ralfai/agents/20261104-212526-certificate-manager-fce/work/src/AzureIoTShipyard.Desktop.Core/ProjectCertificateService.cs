using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;

namespace AzureIoTShipyard.Desktop.Core;

/// <summary>Public certificate inventory. Protected PKCS#12 files are never opened or prompted for passwords.</summary>
public sealed record ProjectCertificateMetadata(string Filename, string Status, string? Subject = null,
    string? Issuer = null, DateTimeOffset? NotBeforeUtc = null, DateTimeOffset? NotAfterUtc = null,
    string? ThumbprintSha256 = null, bool IsExpired = false);

/// <summary>Scopes certificate operations to existing direct children of configurationRoot/projects.
/// Imports exactly one public DER/PEM certificate, storing canonical DER without overwriting files.</summary>
public sealed class ProjectCertificateService
{
    public const long MaximumImportBytes = 10 * 1024 * 1024;
    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly string _projectsRoot;
    private readonly SemaphoreSlim _gate;

    public ProjectCertificateService(string configurationRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(configurationRoot);
        var root = Path.GetFullPath(configurationRoot);
        RejectLinks(root);
        _projectsRoot = Path.Combine(root, "projects");
        RejectLinks(_projectsRoot);
        _gate = Gates.GetOrAdd(_projectsRoot, _ => new(1, 1));
    }

    public IReadOnlyList<ProjectCertificateMetadata> List(ProjectInfo project)
    {
        _gate.Wait();
        try
        {
            var directory = CertificateDirectory(project);
            return EnumerateSafeFiles(directory).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).Select(path =>
            {
                var name = Path.GetRelativePath(directory, path);
                var extension = Path.GetExtension(path);
                if (extension.Equals(".pfx", StringComparison.OrdinalIgnoreCase) || extension.Equals(".p12", StringComparison.OrdinalIgnoreCase))
                    return new ProjectCertificateMetadata(name, "Protected / not parsed");
                if (!IsPublicExtension(extension)) return null;
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var buffer = new MemoryStream();
                    CopyBoundedAsync(stream, buffer, CancellationToken.None).GetAwaiter().GetResult();
                    using var certificate = ParsePublic(buffer.ToArray());
                    return Metadata(name, certificate);
                }
                catch (Exception ex) when (ex is InvalidDataException or CryptographicException or IOException or UnauthorizedAccessException)
                { return new ProjectCertificateMetadata(name, "Invalid / not parsed"); }
            }).OfType<ProjectCertificateMetadata>().ToArray();
        }
        finally { _gate.Release(); }
    }

    public async Task<ProjectCertificateMetadata> ImportAsync(ProjectInfo project, string filename, Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (string.IsNullOrWhiteSpace(filename) || filename.IndexOfAny(['/', '\\', ':', '\0']) >= 0
            || filename is "." or ".." || filename != filename.Trim() || !IsPublicExtension(Path.GetExtension(filename)))
            throw new ArgumentException("Import a public .cer, .crt or .pem filename without a path.", nameof(filename));
        // Validate before consuming untrusted input and again after asynchronous work.
        CertificateDirectory(project);
        using var buffer = new MemoryStream();
        await CopyBoundedAsync(content, buffer, cancellationToken);
        using var certificate = ParsePublic(buffer.ToArray());
        var der = certificate.RawData;
        var fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var directory = Path.Combine(CertificateDirectory(project), "imported");
            RejectLinks(directory);
            Directory.CreateDirectory(directory);
            RejectLinks(directory);
            var destination = Path.Combine(directory, fingerprint + ".cer");
            RejectLinks(destination);
            if (File.Exists(destination))
            {
                // Duplicates are idempotent, but unrelated files are never replaced.
                if (new FileInfo(destination).Length != der.Length || !File.ReadAllBytes(destination).AsSpan().SequenceEqual(der))
                    throw new InvalidDataException("Certificate fingerprint destination already contains different data.");
            }
            else
            {
                var temporary = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    { output.Write(der); output.Flush(true); }
                    cancellationToken.ThrowIfCancellationRequested();
                    RejectLinks(directory);
                    RejectLinks(destination);
                    File.Move(temporary, destination, overwrite: false);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            return Metadata(Path.Combine("imported", fingerprint + ".cer"), certificate);
        }
        finally { _gate.Release(); }
    }

    private static async Task CopyBoundedAsync(Stream source, Stream destination, CancellationToken token)
    {
        byte[] chunk = new byte[81920];
        long total = 0;
        int count;
        while ((count = await source.ReadAsync(chunk, token)) != 0)
        {
            total += count;
            if (total > MaximumImportBytes) throw new InvalidDataException("Certificate exceeds the 10 MB limit.");
            await destination.WriteAsync(chunk.AsMemory(0, count), token);
        }
        token.ThrowIfCancellationRequested();
    }

    private static X509Certificate2 ParsePublic(byte[] bytes)
    {
        if (bytes.Length == 0) throw new InvalidDataException("Empty certificate.");
        var text = Encoding.UTF8.GetString(bytes);
        if (text.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Private key material is not allowed.");
        try
        {
            if (text.Contains("-----BEGIN", StringComparison.Ordinal))
            {
                // Reject bundles, unrelated PEM blocks, comments and trailing data.
                var trimmed = text.Trim();
                if (!PemEncoding.TryFind(trimmed, out var fields) || trimmed[fields.Label] != "CERTIFICATE"
                    || trimmed[fields.Location] != trimmed)
                    throw new InvalidDataException("Provide exactly one public CERTIFICATE PEM block.");
                var decoded = Convert.FromBase64String(trimmed[fields.Base64Data]);
                var pemCertificate = X509CertificateLoader.LoadCertificate(decoded);
                if (pemCertificate.HasPrivateKey || !pemCertificate.RawData.AsSpan().SequenceEqual(decoded))
                { pemCertificate.Dispose(); throw new InvalidDataException("Only a single public certificate is allowed."); }
                return pemCertificate;
            }
            var certificate = X509CertificateLoader.LoadCertificate(bytes);
            if (certificate.HasPrivateKey || !certificate.RawData.AsSpan().SequenceEqual(bytes))
            { certificate.Dispose(); throw new InvalidDataException("Only a single public DER certificate is allowed."); }
            return certificate;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        { throw new InvalidDataException("Invalid public certificate (PFX/PKCS#12 is not supported).", ex); }
    }

    private static ProjectCertificateMetadata Metadata(string filename, X509Certificate2 certificate)
    {
        var expiry = new DateTimeOffset(certificate.NotAfter.ToUniversalTime());
        var expired = expiry <= DateTimeOffset.UtcNow;
        return new(filename, expired ? "Expired" : "Public certificate", certificate.Subject, certificate.Issuer,
            new DateTimeOffset(certificate.NotBefore.ToUniversalTime()), expiry,
            certificate.GetCertHashString(HashAlgorithmName.SHA256), expired);
    }

    private string CertificateDirectory(ProjectInfo project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.Name is null || !Regex.IsMatch(project.Name, "\\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\\z")
            || Regex.IsMatch(project.Name, "\\A(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\\z", RegexOptions.IgnoreCase))
            throw new ArgumentException("Invalid project name.", nameof(project));
        ArgumentException.ThrowIfNullOrWhiteSpace(project.Path);
        var expected = Path.Combine(_projectsRoot, project.Name);
        if (!Path.IsPathFullyQualified(project.Path) || project.Path.Split(['/', '\\']).Any(p => p is "." or "..")
            || !Path.GetFullPath(project.Path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Equals(expected, PathComparison))
            throw new ArgumentException("Project must be a direct existing project under configurationRoot/projects.", nameof(project));
        RejectLinks(expected);
        if (!Directory.Exists(expected)) throw new DirectoryNotFoundException("Project does not exist.");
        var directory = Path.Combine(expected, "certificates");
        RejectLinks(directory);
        return directory;
    }

    private static IEnumerable<string> EnumerateSafeFiles(string directory)
    {
        RejectLinks(directory);
        if (!Directory.Exists(directory)) yield break;
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            RejectLinks(entry);
            if (Directory.Exists(entry))
            { foreach (var file in EnumerateSafeFiles(entry)) yield return file; }
            else yield return entry;
        }
    }

    private static bool IsPublicExtension(string extension) => extension.Equals(".cer", StringComparison.OrdinalIgnoreCase)
        || extension.Equals(".crt", StringComparison.OrdinalIgnoreCase) || extension.Equals(".pem", StringComparison.OrdinalIgnoreCase);

    private static void RejectLinks(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Certificate symbolic links/reparse points are not allowed.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
