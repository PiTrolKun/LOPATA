using System.Buffers;
using System.IO;
using System.Net.WebSockets;
using System.Security;
using System.Text.Json;
using Microsoft.Win32;

namespace AIHub.Services;

internal static class StreamDockCpuTemperatureSource
{
    private const int DefaultServicePort = 15500;
    private const int MaxPacketBytes = 512 * 1024;
    private const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\MiraboxCraftPersistentService";
    private static readonly string[] PackageSensors =
        ["CPU Package [Temperature]", "CPU (Tctl/Tdie) [Temperature]", "CPU Die (average) [Temperature]"];

    internal static async Task<double?> ReadAsync()
    {
        try
        {
            using var service = Registry.LocalMachine.OpenSubKey(ServiceKey);
            if (service?.GetValue("ImagePath") is not string path
                || !path.Contains("HWInfoSever.exe", StringComparison.OrdinalIgnoreCase)) return null;

            var endpoint = new UriBuilder("ws", "127.0.0.1", ServicePort()).Uri;
            using var client = new ClientWebSocket();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));
            await client.ConnectAsync(endpoint, timeout.Token).ConfigureAwait(false);

            var packet = new ArrayBufferWriter<byte>(16 * 1024);
            while (packet.WrittenCount < MaxPacketBytes)
            {
                var room = Math.Min(16 * 1024, MaxPacketBytes - packet.WrittenCount);
                var fragment = await client.ReceiveAsync(packet.GetMemory(room)[..room], timeout.Token).ConfigureAwait(false);
                if (fragment.MessageType != WebSocketMessageType.Text) return null;
                packet.Advance(fragment.Count);
                if (!fragment.EndOfMessage) continue;

                var temperature = ParsePackageTemperature(packet.WrittenMemory);
                try
                {
                    await client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is WebSocketException or OperationCanceledException) { }
                return temperature;
            }
        }
        catch (Exception error) when (error is WebSocketException or OperationCanceledException or JsonException
            or IOException or UnauthorizedAccessException or SecurityException) { }
        return null;
    }

    internal static double? ParsePackageTemperature(ReadOnlyMemory<byte> packet)
    {
        using var document = JsonDocument.Parse(packet);
        if (document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("getAllSensorsData", out var devices)
            || devices.ValueKind != JsonValueKind.Object) return null;

        double? directSensor = null, package = null;
        foreach (var device in devices.EnumerateObject())
        {
            if (!device.Name.StartsWith("CPU [#", StringComparison.OrdinalIgnoreCase)
                || device.Value.ValueKind != JsonValueKind.Object) continue;

            foreach (var name in PackageSensors)
            {
                if (!device.Value.TryGetProperty(name, out var readings) || readings.ValueKind != JsonValueKind.Array) continue;
                foreach (var reading in readings.EnumerateArray())
                {
                    if (reading.ValueKind != JsonValueKind.Object
                        || !reading.TryGetProperty("units", out var units) || units.ValueKind != JsonValueKind.String
                        || !units.ValueEquals("C")
                        || !reading.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Number
                        || !value.TryGetDouble(out var degrees) || degrees is <= 0 or > 150) continue;

                    package = Math.Max(package ?? 0, degrees);
                    if (device.Name.EndsWith(": DTS", StringComparison.OrdinalIgnoreCase))
                        directSensor = Math.Max(directSensor ?? 0, degrees);
                }
            }
        }
        return directSensor ?? package;
    }

    private static int ServicePort()
    {
        var config = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "HotSpot", "hwinfo", "Version.ini");
        if (!File.Exists(config)) return DefaultServicePort;

        var inServiceSection = false;
        foreach (var line in File.ReadLines(config))
        {
            var value = line.Trim();
            if (value.StartsWith('['))
                inServiceSection = value.Equals("[Service]", StringComparison.OrdinalIgnoreCase);
            if (inServiceSection && value.StartsWith("port=", StringComparison.OrdinalIgnoreCase)
                && ushort.TryParse(value.AsSpan(5), out var port) && port > 0) return port;
        }
        return DefaultServicePort;
    }
}
