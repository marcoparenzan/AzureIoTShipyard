using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotNetAzureHarness.Pki;

namespace AzureIoT.Pki;

/// <summary>The certificate chain ADR issues to a device through DPS: device, Issuing CA, Root CA.</summary>
public static class IssuedChain
{
    /// <summary>
    /// Reads <c>issuedCertificateChain</c> from a DPS registration response, flat or wrapped in <c>registrationState</c>.
    /// Each element is base64 DER; elements that are not certificates are skipped and counted (the preview API does not guarantee them).
    /// </summary>
    public static (IReadOnlyList<X509Certificate2> Certificates, int Skipped) FromRegistration(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        var root = JsonNode.Parse(json);
        var state = root?["registrationState"] ?? root;
        var certs = new List<X509Certificate2>();
        var skipped = 0;
        if (state?["issuedCertificateChain"] is JsonArray array)
        {
            foreach (var item in array)
            {
                try
                {
                    var der = Convert.FromBase64String(item?.GetValue<string>() ?? "");
                    certs.Add(X509CertificateLoader.LoadCertificate(der));
                }
                catch (Exception ex) when (ex is FormatException or CryptographicException or InvalidOperationException or JsonException)
                {
                    skipped++;
                }
            }
        }

        return (certs, skipped);
    }

    /// <summary>Writes <c>issued-01.pem</c>, <c>issued-02.pem</c>… and <c>issued-chain.pem</c> (all of them, in order).</summary>
    public static IReadOnlyList<string> Save(string directory, IReadOnlyList<X509Certificate2> certificates)
    {
        ArgumentNullException.ThrowIfNull(certificates);
        var paths = new List<string>();
        for (var i = 0; i < certificates.Count; i++)
        {
            var path = Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"issued-{i + 1:D2}.pem"));
            Pem.WriteFile(path, Pem.Certificate(certificates[i]));
            paths.Add(path);
        }

        if (certificates.Count > 0)
        {
            var chain = Path.Combine(directory, PkiFiles.IssuedChain);
            Pem.WriteFile(chain, Pem.Chain(certificates));
            paths.Add(chain);
        }

        return paths;
    }
}

/// <summary>
/// The two public ADR CA certificates taken from an issued chain. Other services need them to trust device certificates:
/// Event Grid wants the Issuing CA alone, the certificate API reads Issuing CA + Root CA.
/// </summary>
public sealed class AdrCaCertificates
{
    private AdrCaCertificates(X509Certificate2 issuingCa, X509Certificate2 rootCa)
    {
        IssuingCa = issuingCa;
        RootCa = rootCa;
    }

    /// <summary>The ADR Issuing CA (the immediate parent of the device certificate).</summary>
    public X509Certificate2 IssuingCa { get; }

    /// <summary>The ADR Root CA.</summary>
    public X509Certificate2 RootCa { get; }

    /// <summary>The Issuing CA, PEM <b>without</b> the final line feed (Event Grid refuses it otherwise).</summary>
    public string IssuingCaPem => Pem.Chain([IssuingCa], trailingNewline: false);

    /// <summary>The Root CA, PEM without the final line feed.</summary>
    public string RootCaPem => Pem.Chain([RootCa], trailingNewline: false);

    /// <summary>Issuing CA then Root CA, without the final line feed.</summary>
    public string TrustPem => Pem.Chain([IssuingCa, RootCa], trailingNewline: false);

    /// <summary>Takes elements 2 and 3 of a chain (device, Issuing CA, Root CA).</summary>
    public static AdrCaCertificates FromIssuedChain(IReadOnlyList<X509Certificate2> chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        if (chain.Count < 3)
            throw new ArgumentException($"The chain has {chain.Count} certificate(s): the device, the Issuing CA and the Root CA are expected.", nameof(chain));
        return new AdrCaCertificates(X509CertificateLoader.LoadCertificate(chain[1].RawData), X509CertificateLoader.LoadCertificate(chain[2].RawData));
    }

    /// <summary>Writes <c>adr-ica.pem</c>, <c>adr-root.pem</c>, <c>adr-trust.pem</c>.</summary>
    public (string Ica, string Root, string Trust) Save(string directory)
    {
        var ica = Path.Combine(directory, PkiFiles.AdrIca);
        var root = Path.Combine(directory, PkiFiles.AdrRoot);
        var trust = Path.Combine(directory, PkiFiles.AdrTrust);
        Pem.WriteFile(ica, IssuingCaPem);
        Pem.WriteFile(root, RootCaPem);
        Pem.WriteFile(trust, TrustPem);
        return (ica, root, trust);
    }
}
