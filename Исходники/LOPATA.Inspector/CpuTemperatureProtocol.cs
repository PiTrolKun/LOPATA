using System.Buffers.Binary;

namespace Lopata.Inspector;

public static class CpuTemperatureProtocol
{
    public const string ServiceName = "LOPATA.CpuSensor";
    public const string PipeName = "LOPATA.CpuSensor.v1";
    public const int PacketSize = sizeof(long) + sizeof(int);

    public static byte[] Encode(DateTimeOffset measuredAt, double? celsius)
    {
        var packet = new byte[PacketSize];
        BinaryPrimitives.WriteInt64LittleEndian(packet, measuredAt.ToUnixTimeMilliseconds());
        var milliCelsius = celsius is > 0 and <= 150 ? (int)Math.Round(celsius.Value * 1000) : 0;
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(sizeof(long)), milliCelsius);
        return packet;
    }

    public static double? Read(ReadOnlySpan<byte> packet, DateTimeOffset now)
    {
        if (packet.Length != PacketSize) return null;
        var time = BinaryPrimitives.ReadInt64LittleEndian(packet);
        var nowMs = now.ToUnixTimeMilliseconds();
        if (time < nowMs - 15_000 || time > nowMs + 1_000) return null;
        var milliCelsius = BinaryPrimitives.ReadInt32LittleEndian(packet[sizeof(long)..]);
        return milliCelsius is > 0 and <= 150_000 ? milliCelsius / 1000d : null;
    }
}
