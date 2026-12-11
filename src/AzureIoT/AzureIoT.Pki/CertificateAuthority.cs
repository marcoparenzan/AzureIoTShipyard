using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AzureIoT.Pki;

/// <summary>
/// A CA that lives on this machine: your own CA (classic DPS), a stand-in for the ADR Issuing CA, or the DPS bootstrap CA
/// of a fleet. ECC P-384 / SHA-384, BasicConstraints CA (critical), KeyUsage KeyCertSign + CrlSign (critical), SubjectKeyIdentifier.
/// </summary>
public sealed class CertificateAuthority : IDisposable
{
    private CertificateAuthority(X509Certificate2 certificate, ECDsa key)
    {
        Certificate = certificate;
        Key = key;
    }

    /// <summary>The CA certificate, bound to its private key.</summary>
    public X509Certificate2 Certificate { get; }

    /// <summary>The CA private key.</summary>
    public ECDsa Key { get; }

    /// <summary>The CA certificate, PEM.</summary>
    public string CertificatePem => Pem.Certificate(Certificate);

    /// <summary>The CA private key, PKCS#8 PEM. In production it belongs in a Key Vault or HSM, never on a device.</summary>
    public string PrivateKeyPem => EcKeys.ExportPrivateKeyPem(Key);

    /// <summary>Creates a new self-signed CA.</summary>
    public static CertificateAuthority Create(string commonName, DateTimeOffset? now = null, TimeSpan? validity = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        var key = EcKeys.CreateP384();
        try
        {
            var request = PkiDefaults.Request(commonName, key);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            var cert = request.CreateSelfSigned(at - PkiDefaults.CaBackdate, at + (validity ?? PkiDefaults.CaValidity));
            return new CertificateAuthority(cert, key);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>Loads a CA from its certificate and private key.</summary>
    public static CertificateAuthority FromPem(string certificatePem, string privateKeyPem)
    {
        var key = EcKeys.ImportPem(privateKeyPem);
        try
        {
            using var publicOnly = X509CertificateLoader.LoadCertificate(Pem.ReadFirst(certificatePem, Pem.CertificateLabel));
            if (publicOnly.BasicConstraints() is not { CertificateAuthority: true })
                throw new ArgumentException("The certificate is not a CA (BasicConstraints CA=false or missing).", nameof(certificatePem));
            return new CertificateAuthority(publicOnly.CopyWithPrivateKey(key), key);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Loads <c>ca.pem</c> + <c>ca-key.pem</c> from <paramref name="directory"/>, or creates them when either is missing.
    /// An existing CA is never regenerated: it may already be verified on DPS, and a new key would no longer match.
    /// </summary>
    public static (CertificateAuthority Ca, bool Created) LoadOrCreate(string directory, string commonName, DateTimeOffset? now = null, TimeSpan? validity = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        var certPath = Path.Combine(directory, PkiFiles.CaCert);
        var keyPath = Path.Combine(directory, PkiFiles.CaKey);
        if (File.Exists(certPath) && File.Exists(keyPath))
            return (FromPem(File.ReadAllText(certPath), File.ReadAllText(keyPath)), false);
        var ca = Create(commonName, now, validity);
        ca.Save(directory);
        return (ca, true);
    }

    /// <summary>
    /// The DPS bootstrap CA of a fleet: CN <c>DPS Bootstrap CA {group}</c> in <c>{outDir}/bootstrap-ca-{group}</c>.
    /// One per fleet, because DPS chooses the enrollment group (and so the Hub) from the CA that signed the device credential.
    /// </summary>
    public static (CertificateAuthority Ca, bool Created) LoadOrCreateBootstrap(string outDir, string group, DateTimeOffset? now = null, TimeSpan? validity = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        return LoadOrCreate(Path.Combine(outDir, PkiFiles.BootstrapCaFolder(group)), "DPS Bootstrap CA " + group, now, validity);
    }

    /// <summary>Writes <c>ca.pem</c> and <c>ca-key.pem</c>.</summary>
    public void Save(string directory)
    {
        Pem.WriteFile(Path.Combine(directory, PkiFiles.CaKey), PrivateKeyPem);
        Pem.WriteFile(Path.Combine(directory, PkiFiles.CaCert), CertificatePem);
    }

    /// <summary>
    /// Signs a TLS client certificate for <paramref name="subjectKey"/>: BasicConstraints CA=false (critical),
    /// KeyUsage DigitalSignature (critical), EKU clientAuth, random positive 128-bit serial.
    /// The validity is clipped so it never starts before nor ends after this CA.
    /// </summary>
    public X509Certificate2 IssueClientCertificate(string commonName, ECDsa subjectKey, DateTimeOffset? now = null, TimeSpan? validity = null)
    {
        var request = PkiDefaults.Request(commonName, subjectKey);
        PkiDefaults.AddClientLeafExtensions(request);
        var (from, to) = Clip(now ?? DateTimeOffset.UtcNow, validity ?? PkiDefaults.BootstrapValidity);
        return request.Create(Certificate, from, to, PkiDefaults.NewSerialNumber());
    }

    /// <summary>A new device key and a bootstrap certificate (30 days) signed by this CA, CN = registration id.</summary>
    public ClientCredential IssueBootstrapCredential(string registrationId, DateTimeOffset? now = null, TimeSpan? validity = null)
    {
        var key = EcKeys.CreateP384();
        try
        {
            var cert = IssueClientCertificate(registrationId, key, now, validity);
            return new ClientCredential(key, cert, X509CertificateLoader.LoadCertificate(Certificate.RawData));
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The proof-of-possession certificate DPS (or IoT Hub) asks for when a CA is verified: CN = the verification code,
    /// signed by this CA, throw-away key, valid 2 days. No extensions, as in WPC.
    /// </summary>
    public X509Certificate2 IssueVerificationCertificate(string verificationCode, DateTimeOffset? now = null)
    {
        using var key = EcKeys.CreateP384();
        var request = PkiDefaults.Request(verificationCode, key);
        var (from, to) = Clip(now ?? DateTimeOffset.UtcNow, PkiDefaults.VerificationValidity);
        return request.Create(Certificate, from, to, PkiDefaults.NewSerialNumber());
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Certificate.Dispose();
        Key.Dispose();
    }

    private (DateTimeOffset From, DateTimeOffset To) Clip(DateTimeOffset now, TimeSpan validity)
    {
        var caFrom = new DateTimeOffset(Certificate.NotBefore.ToUniversalTime());
        var caTo = new DateTimeOffset(Certificate.NotAfter.ToUniversalTime());
        var from = now - PkiDefaults.LeafBackdate;
        var to = now + validity;
        if (from < caFrom)
            from = caFrom;
        if (to > caTo)
            to = caTo;
        if (to <= from)
            throw new InvalidOperationException($"The CA '{Certificate.Subject}' is not valid at {now:u}.");
        return (from, to);
    }
}

internal static class CertificateExtensions
{
    public static X509BasicConstraintsExtension? BasicConstraints(this X509Certificate2 c) =>
        c.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault();
}
