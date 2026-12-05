using System.Globalization;
using System.Text.Json;

namespace AIHub.Services.VideoUpscale;

internal readonly record struct KandinskyFrameProgress(int Processed, int Total)
{
    internal double Fraction => Processed / (double)Total;

    internal string Format(Func<string, string> localize) =>
        string.Format(CultureInfo.CurrentCulture, localize("DenoQuality.Frames"), Processed, Total);

    internal static bool TryRead(string message, out KandinskyFrameProgress progress)
    {
        progress = default;
        if (!message.StartsWith('{') || !message.Contains("\"kandinsky-progress\"", StringComparison.Ordinal)) return false;
        try
        {
            using var json = JsonDocument.Parse(message);
            var value = json.RootElement;
            if (!value.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String
                || kind.GetString() != "kandinsky-progress"
                || !ReadInt("index", out var index) || !ReadInt("total", out var total)
                || total <= 0 || index < 0 || index > total) return false;
            progress = new(index, total);
            return true;

            bool ReadInt(string key, out int number)
            {
                number = 0;
                return value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number && item.TryGetInt32(out number);
            }
        }
        catch (JsonException) { return false; }
    }
}
