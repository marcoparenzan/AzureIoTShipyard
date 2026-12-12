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
}
