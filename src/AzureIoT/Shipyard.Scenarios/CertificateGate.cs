using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AzureIoT.Pki;
using DotNetAzureHarness.Pki;

namespace Shipyard.Scenarios;

/// <summary>
/// A tiny service of your own that lets in only certificates issued under the given authorities: TLS on the loopback
/// interface, one client, one answer (its common name). No shared secret and no token.
/// </summary>
internal static class CertificateGate
{
    /// <summary>
    /// Calls the service with a client certificate. Returns the name the service recognised, or null and the reasons
    /// of the refusal.
    /// </summary>
    public static async Task<(string? Name, string Reason)> TryAsync(X509Certificate2 client, IReadOnlyList<X509Certificate2> anchors,
        IReadOnlyList<X509Certificate2> intermediates, ChainValidationOptions options, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));

        using var serverCertificate = ServerCertificate();
        using var clientCertificate = X509CertificateLoader.LoadPkcs12(client.Export(X509ContentType.Pkcs12), null);
        var reason = "no certificate";
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var server = ServeAsync();
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, timeout.Token).ConfigureAwait(false);
            string? name = null;
            try
            {
                await using var tls = new SslStream(tcp.GetStream());
                await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = "localhost",
                    ClientCertificateContext = SslStreamCertificateContext.Create(clientCertificate, null, offline: true),
                    // The server certificate is a throw-away one made above: accept exactly that one.
                    RemoteCertificateValidationCallback = (_, c, _, _) => c is not null && c.GetCertHashString() == serverCertificate.GetCertHashString(),
                }, timeout.Token).ConfigureAwait(false);
                using var reader = new StreamReader(tls, Encoding.UTF8);
                name = await reader.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException)
            {
                // With TLS 1.3 a refusal shows up after the client side of the handshake, as a broken connection.
            }

            await server.ConfigureAwait(false);
            return (name, name is null ? reason : "accepted");
        }
        finally
        {
            listener.Stop();
        }

        async Task ServeAsync()
        {
            using var accepted = await listener.AcceptTcpClientAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                string? name = null;
                await using var tls = new SslStream(accepted.GetStream());
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = serverCertificate,
                    ClientCertificateRequired = true,
                    RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    {
                        if (certificate is not X509Certificate2 leaf)
                            return false;
                        var check = ChainValidator.Validate(leaf, anchors, intermediates, options);
                        reason = check.IsValid ? "accepted" : string.Join("; ", check.Problems);
                        name = leaf.GetNameInfo(X509NameType.SimpleName, false);
                        return check.IsValid;
                    },
                }, timeout.Token).ConfigureAwait(false);
                await tls.WriteAsync(Encoding.UTF8.GetBytes(name + "\n"), timeout.Token).ConfigureAwait(false);
                await tls.ShutdownAsync().ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException)
            {
                // The client was refused.
            }
        }
    }

    private static X509Certificate2 ServerCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        // Loaded again: Windows needs a key it can use for TLS.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
    }
}
