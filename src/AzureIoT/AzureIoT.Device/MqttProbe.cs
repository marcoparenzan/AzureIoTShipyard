using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace AzureIoT.Device;

/// <summary>
/// The first moment of an MQTT 3.1.1 client: TLS with a client certificate, CONNECT, CONNACK. Enough to prove whether a
/// broker accepts a certificate; nothing is published or subscribed.
/// </summary>
public static class MqttProbe
{
    /// <summary>The CONNECT packet: clean session, keep alive 60 s, user name, no password.</summary>
    public static byte[] ConnectPacket(string clientId, string username)
    {
        var body = new List<byte> { 0x00, 0x04, (byte)'M', (byte)'Q', (byte)'T', (byte)'T', 0x04, 0x82, 0x00, 0x3C };
        foreach (var text in new[] { clientId, username })
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(bytes.Length, ushort.MaxValue);
            body.Add((byte)(bytes.Length >> 8));
            body.Add((byte)bytes.Length);
            body.AddRange(bytes);
        }

        var packet = new List<byte> { 0x10 };
        var length = body.Count;
        do
        {
            var digit = (byte)(length % 128);
            length /= 128;
            packet.Add(length > 0 ? (byte)(digit | 0x80) : digit);
        }
        while (length > 0);
        packet.AddRange(body);
        return [.. packet];
    }

    /// <summary>
    /// As <see cref="ConnectAsync"/>, but a connection that fails, is closed or times out gives the reason instead of throwing:
    /// a broker that has just been created, or that rejects a certificate, can close the connection without a CONNACK.
    /// </summary>
    public static async Task<(int? Code, string? Failure)> TryConnectAsync(string host, string clientId, string username, X509Certificate2 certificate, int port = 8883, CancellationToken ct = default)
    {
        try
        {
            return (await ConnectAsync(host, clientId, username, certificate, port, ct).ConfigureAwait(false), null);
        }
        catch (Exception e) when (e is IOException or SocketException or AuthenticationException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return (null, e is OperationCanceledException ? "no answer in time" : e.Message.TrimEnd('.'));
        }
    }

    /// <summary>
    /// Connects and returns the CONNACK return code: 0 accepted, 5 not authorised. A TLS or socket failure throws.
    /// </summary>
    public static async Task<int> ConnectAsync(string host, string clientId, string username, X509Certificate2 certificate, int port = 8883, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
        await using var tls = new SslStream(tcp.GetStream());
        // Windows TLS cannot use a key that exists only in memory: reload it through PKCS#12 (as DeviceHttp does).
        using var usable = X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = host,
            ClientCertificateContext = SslStreamCertificateContext.Create(usable, null, offline: true),
        }, timeout.Token).ConfigureAwait(false);
        await tls.WriteAsync(ConnectPacket(clientId, username), timeout.Token).ConfigureAwait(false);
        var answer = new byte[4];
        await tls.ReadExactlyAsync(answer, timeout.Token).ConfigureAwait(false);
        return answer[0] == 0x20 ? answer[3] : throw new InvalidDataException($"The broker did not answer with CONNACK (first byte 0x{answer[0]:x2}).");
    }
}
