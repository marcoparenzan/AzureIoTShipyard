using System.Net;
using System.Net.Sockets;
using DotNetAzureHarness.Pki;
namespace AzureIoT.Device.Tests;

public class MqttTests
{
    [Fact]
    public void Connect_packet_is_mqtt_3_1_1_with_user_name()
    {
        var packet = MqttProbe.ConnectPacket("ab", "cd");
        Assert.Equal(new byte[] { 0x10, 18, 0, 4, 0x4D, 0x51, 0x54, 0x54, 4, 0x82, 0, 0x3C, 0, 2, 0x61, 0x62, 0, 2, 0x63, 0x64 }, packet);
    }

    [Fact]
    public void Long_packets_use_a_two_byte_length()
    {
        var packet = MqttProbe.ConnectPacket(new string('a', 100), new string('b', 100));
        Assert.Equal(214, (packet[1] & 0x7F) + packet[2] * 128);
        Assert.Equal(214 + 3, packet.Length);
    }

    [Fact]
    public async Task A_closed_connection_is_reported_not_thrown()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () => { using var client = await listener.AcceptTcpClientAsync(); });
        using var credential = ClientCredential.CreateSelfSigned("probe");
        using var certificate = credential.WithPrivateKey();

        var (code, failure) = await MqttProbe.TryConnectAsync("127.0.0.1", "probe", "probe", certificate, ((IPEndPoint)listener.LocalEndpoint).Port);

        await server;
        listener.Stop();
        Assert.Null(code);
        Assert.False(string.IsNullOrEmpty(failure));
    }
}
