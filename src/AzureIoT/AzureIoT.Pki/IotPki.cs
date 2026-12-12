using System.Security.Cryptography.X509Certificates;
using DotNetAzureHarness.Pki;

namespace AzureIoT.Pki;

/// <summary>Paths written by <c>SaveAsBootstrap</c>.</summary>
public sealed record BootstrapFiles(string Key, string Certificate, string Chain);

/// <summary>The file names of the device and CA folders, kept so existing folders keep working.</summary>
public static class PkiFiles
{
    /// <summary>CA certificate.</summary>
    public const string CaCert = CertificateAuthority.CertificateFile;

    /// <summary>CA private key.</summary>
    public const string CaKey = CertificateAuthority.KeyFile;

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

/// <summary>What Azure IoT adds to the generic PKI of DotNetAzureHarness.Pki.</summary>
public static class IotPkiExtensions
{
    /// <summary>The critical Microsoft extension found in ADR device certificates (2026-11-22).</summary>
    public const string AdrExtensionOid = "1.3.6.1.4.1.311.133.1.1.1";

    extension(ChainValidationOptions)
    {
        /// <summary>
        /// The settings for a device certificate issued by ADR: its critical Microsoft extension, which a strict validator
        /// (.NET, and apparently Event Grid when the client is registered by CA) refuses, is accepted on the leaf by name.
        /// </summary>
        public static ChainValidationOptions AdrDevice => new() { ToleratedLeafExtensions = [AdrExtensionOid] };
    }

    extension(CertificateAuthority)
    {
        /// <summary>
        /// The DPS bootstrap CA of a fleet: CN <c>DPS Bootstrap CA {group}</c> in <c>{outDir}/bootstrap-ca-{group}</c>.
        /// One per fleet, because DPS chooses the enrollment group (and so the Hub) from the CA that signed the device credential.
        /// </summary>
        public static (CertificateAuthority Ca, bool Created) LoadOrCreateBootstrap(string outDir, string group, DateTimeOffset? now = null, TimeSpan? validity = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(group);
            return CertificateAuthority.LoadOrCreate(Path.Combine(outDir, PkiFiles.BootstrapCaFolder(group)), "DPS Bootstrap CA " + group, now, validity);
        }
    }

    /// <summary>A new device key and a bootstrap certificate (30 days) signed by this CA, CN = registration id.</summary>
    public static ClientCredential IssueBootstrapCredential(this CertificateAuthority ca, string registrationId, DateTimeOffset? now = null, TimeSpan? validity = null) =>
        ca.IssueCredential(registrationId, now, validity);

    /// <summary>Writes <c>bootstrap-key.pem</c>, <c>bootstrap-cert.pem</c>, <c>bootstrap-chain.pem</c>.</summary>
    public static BootstrapFiles SaveAsBootstrap(this ClientCredential credential, string directory)
    {
        var files = new BootstrapFiles(Path.Combine(directory, PkiFiles.BootstrapKey), Path.Combine(directory, PkiFiles.BootstrapCert), Path.Combine(directory, PkiFiles.BootstrapChain));
        credential.Save(files.Key, files.Certificate, files.Chain);
        return files;
    }

    /// <summary>Writes <c>device-key.pem</c> and <c>device-cert.pem</c> (self-signed or own-CA device).</summary>
    public static (string Key, string Certificate) SaveAsDevice(this ClientCredential credential, string directory)
    {
        var key = Path.Combine(directory, PkiFiles.DeviceKey);
        var cert = Path.Combine(directory, PkiFiles.DeviceCert);
        credential.Save(key, cert);
        return (key, cert);
    }

    /// <summary>Writes <c>device-key.pem</c> and <c>device.csr.pem</c>.</summary>
    public static (string Key, string Csr) Save(this SigningRequest request, string directory)
    {
        var key = Path.Combine(directory, PkiFiles.DeviceKey);
        var csr = Path.Combine(directory, PkiFiles.DeviceCsr);
        request.Save(key, csr);
        return (key, csr);
    }
}
