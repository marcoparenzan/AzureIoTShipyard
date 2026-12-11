using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AzureIoT.Pki;

/// <summary>
/// The device's operational key and its PKCS#10 request. CN = registration id (ADR and DPS require it). Only the request
/// is sent to the service; the private key stays in the device folder.
/// </summary>
public sealed class SigningRequest : IDisposable
{
    private SigningRequest(string commonName, ECDsa key, byte[] der)
    {
        CommonName = commonName;
        Key = key;
        Der = der;
    }

    /// <summary>The common name, equal to the registration id.</summary>
    public string CommonName { get; }

    /// <summary>The device private key (P-384).</summary>
    public ECDsa Key { get; }

    /// <summary>The request, DER.</summary>
    public byte[] Der { get; }

    /// <summary>The request, PEM (<c>CERTIFICATE REQUEST</c>).</summary>
    public string Pem => AzureIoT.Pki.Pem.Encode(AzureIoT.Pki.Pem.CsrLabel, Der);

    /// <summary>The <c>csr</c> field of a DPS registration: base64 DER without PEM armor.</summary>
    public string Base64Der => Convert.ToBase64String(Der);

    /// <summary>The private key, PKCS#8 PEM.</summary>
    public string KeyPem => EcKeys.ExportPrivateKeyPem(Key);

    /// <summary>Creates a new P-384 key and its request.</summary>
    public static SigningRequest Create(string registrationId)
    {
        var key = EcKeys.CreateP384();
        try
        {
            return new SigningRequest(registrationId, key, PkiDefaults.Request(registrationId, key).CreateSigningRequest());
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>Writes <c>device-key.pem</c> and <c>device.csr.pem</c>.</summary>
    public (string Key, string Csr) Save(string directory)
    {
        var key = Path.Combine(directory, PkiFiles.DeviceKey);
        var csr = Path.Combine(directory, PkiFiles.DeviceCsr);
        AzureIoT.Pki.Pem.WriteFile(key, KeyPem);
        AzureIoT.Pki.Pem.WriteFile(csr, Pem);
        return (key, csr);
    }

    /// <summary>
    /// Checks a request the way the Azure CLI does before sending it: valid signature and exactly one CN equal to the registration id.
    /// </summary>
    public static bool IsValidFor(byte[] der, string registrationId)
    {
        try
        {
            var request = CertificateRequest.LoadSigningRequest(der, HashAlgorithmName.SHA384, CertificateRequestLoadOptions.Default);
            var cns = request.SubjectName.EnumerateRelativeDistinguishedNames()
                .Where(r => r.GetSingleElementType().Value == "2.5.4.3")
                .Select(r => r.GetSingleElementValue())
                .ToList();
            return cns.Count == 1 && cns[0] == registrationId;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Binds the certificate issued by ADR to this key, for TLS client authentication.</summary>
    public X509Certificate2 Bind(X509Certificate2 issuedLeaf) => issuedLeaf.CopyWithPrivateKey(Key);

    /// <inheritdoc />
    public void Dispose() => Key.Dispose();
}
