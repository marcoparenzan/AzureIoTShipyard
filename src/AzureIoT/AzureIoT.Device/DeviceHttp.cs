using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace AzureIoT.Device;

/// <summary>An <see cref="HttpClient"/> that presents a client certificate (mutual TLS). The server certificate is verified as usual.</summary>
public static class DeviceHttp
{
    /// <summary>Creates the client. Dispose it after use.</summary>
    /// <param name="certificate">The device certificate with its private key.</param>
    /// <param name="intermediates">
    /// Optional CA certificates to send with it. On Windows, TLS may copy them into the current user's
    /// intermediate store; leave them out when the service already knows the issuer.
    /// </param>
    public static HttpClient Create(X509Certificate2 certificate, IEnumerable<X509Certificate2>? intermediates = null)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        if (!certificate.HasPrivateKey)
            throw new ArgumentException("The certificate has no private key.", nameof(certificate));
        // Windows TLS cannot use a key that exists only in memory (as freshly generated ones do): reload it through PKCS#12.
        var usable = X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
        var chain = new X509Certificate2Collection((intermediates ?? []).ToArray());
        var handler = new SocketsHttpHandler
        {
            SslOptions = new SslClientAuthenticationOptions
            {
                ClientCertificateContext = SslStreamCertificateContext.Create(usable, chain, offline: true),
            },
        };
        return new HttpClient(handler, disposeHandler: true);
    }
}
