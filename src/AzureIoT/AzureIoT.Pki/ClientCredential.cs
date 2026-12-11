using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AzureIoT.Pki;

/// <summary>A device key and its certificate (and the issuing CA certificate, when there is one).</summary>
public sealed class ClientCredential : IDisposable
{
    /// <summary>Creates the credential. It takes ownership of <paramref name="key"/> and <paramref name="certificate"/>.</summary>
    public ClientCredential(ECDsa key, X509Certificate2 certificate, X509Certificate2? issuer = null)
    {
        Key = key ?? throw new ArgumentNullException(nameof(key));
        Certificate = certificate ?? throw new ArgumentNullException(nameof(certificate));
        Issuer = issuer;
    }

    /// <summary>The device private key.</summary>
    public ECDsa Key { get; }

    /// <summary>The device certificate (public part only).</summary>
    public X509Certificate2 Certificate { get; }

    /// <summary>The certificate of the CA that signed it; null for a self-signed certificate.</summary>
    public X509Certificate2? Issuer { get; }

    /// <summary>The private key, PKCS#8 PEM.</summary>
    public string KeyPem => EcKeys.ExportPrivateKeyPem(Key);

    /// <summary>The certificate, PEM.</summary>
    public string CertificatePem => Pem.Certificate(Certificate);

    /// <summary>Leaf then issuer: what a device presents to DPS so that DPS finds the CA it trusts.</summary>
    public string ChainPem => Issuer is null ? CertificatePem : Pem.Chain([Certificate, Issuer]);

    /// <summary>A certificate bound to the private key, for TLS client authentication (dispose it after use).</summary>
    public X509Certificate2 WithPrivateKey() => Certificate.CopyWithPrivateKey(Key);

    /// <summary>
    /// Writes the WPC bootstrap layout: <c>bootstrap-key.pem</c>, <c>bootstrap-cert.pem</c>, <c>bootstrap-chain.pem</c>.
    /// </summary>
    public BootstrapFiles SaveAsBootstrap(string directory)
    {
        var files = new BootstrapFiles(Path.Combine(directory, PkiFiles.BootstrapKey), Path.Combine(directory, PkiFiles.BootstrapCert), Path.Combine(directory, PkiFiles.BootstrapChain));
        Pem.WriteFile(files.Key, KeyPem);
        Pem.WriteFile(files.Certificate, CertificatePem);
        Pem.WriteFile(files.Chain, ChainPem);
        return files;
    }

    /// <summary>Writes <c>device-key.pem</c> and <c>device-cert.pem</c> (self-signed or own-CA device, notebook 05).</summary>
    public (string Key, string Certificate) SaveAsDevice(string directory)
    {
        var key = Path.Combine(directory, PkiFiles.DeviceKey);
        var cert = Path.Combine(directory, PkiFiles.DeviceCert);
        Pem.WriteFile(key, KeyPem);
        Pem.WriteFile(cert, CertificatePem);
        return (key, cert);
    }

    /// <summary>Loads a key and a certificate (or chain: the first certificate is the leaf, the second the issuer).</summary>
    public static ClientCredential FromPem(string certificateOrChainPem, string keyPem)
    {
        var certs = Pem.ReadCertificates(certificateOrChainPem);
        if (certs.Count == 0)
            throw new FormatException("No certificate in the PEM text.");
        return new ClientCredential(EcKeys.ImportPem(keyPem), certs[0], certs.Count > 1 ? certs[1] : null);
    }

    /// <summary>
    /// A self-signed client certificate: the IoT Hub stores only its thumbprint (notebook 05, case 2).
    /// No extensions, as in WPC.
    /// </summary>
    public static ClientCredential CreateSelfSigned(string commonName, DateTimeOffset? now = null, TimeSpan? validity = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        var key = EcKeys.CreateP384();
        try
        {
            var cert = PkiDefaults.Request(commonName, key).CreateSelfSigned(at - PkiDefaults.LeafBackdate, at + (validity ?? PkiDefaults.SelfSignedValidity));
            using (cert)
                return new ClientCredential(key, X509CertificateLoader.LoadCertificate(cert.RawData));
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Key.Dispose();
        Certificate.Dispose();
        Issuer?.Dispose();
    }
}

/// <summary>Paths written by <see cref="ClientCredential.SaveAsBootstrap"/>.</summary>
public sealed record BootstrapFiles(string Key, string Certificate, string Chain);

/// <summary>The file names of the WPC device and CA folders, kept so existing folders keep working.</summary>
public static class PkiFiles
{
    /// <summary>CA certificate.</summary>
    public const string CaCert = "ca.pem";

    /// <summary>CA private key.</summary>
    public const string CaKey = "ca-key.pem";

    /// <summary>Bootstrap private key.</summary>
    public const string BootstrapKey = "bootstrap-key.pem";

    /// <summary>Bootstrap certificate.</summary>
    public const string BootstrapCert = "bootstrap-cert.pem";

    /// <summary>Bootstrap certificate followed by its CA.</summary>
    public const string BootstrapChain = "bootstrap-chain.pem";

    /// <summary>Device operational private key (never leaves the device folder).</summary>
    public const string DeviceKey = "device-key.pem";

    /// <summary>Device certificate (self-signed or own CA).</summary>
    public const string DeviceCert = "device-cert.pem";

    /// <summary>Certificate signing request sent to DPS/ADR.</summary>
    public const string DeviceCsr = "device.csr.pem";

    /// <summary>The chain issued by ADR: device, Issuing CA, Root CA.</summary>
    public const string IssuedChain = "issued-chain.pem";

    /// <summary>ADR Issuing CA alone (what Event Grid wants).</summary>
    public const string AdrIca = "adr-ica.pem";

    /// <summary>ADR Root CA alone.</summary>
    public const string AdrRoot = "adr-root.pem";

    /// <summary>ADR Issuing CA + Root CA (what the certificate API reads).</summary>
    public const string AdrTrust = "adr-trust.pem";

    /// <summary>The folder of a fleet's bootstrap CA.</summary>
    public static string BootstrapCaFolder(string group) => "bootstrap-ca-" + group;
}
