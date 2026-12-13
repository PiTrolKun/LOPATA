using System.Text.Json;
using AIHub.Services.PhotoNarrator;

namespace AIHub.Controls.PhotoNarrator;

internal sealed record NarratorFeature(double X, double Y, double Width, double Height, double Angle, bool Enabled = true);

internal sealed record NarratorFace(NarratorFeature[] Features, string Style, string EyeState)
{
    private static readonly JsonSerializerOptions GeometryJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal JsonElement Annotation(NarratorImage photo) => JsonSerializer.SerializeToElement(new
    {
        size = new[] { photo.Width, photo.Height }, style = Style, eyeState = EyeState, features = Features
    }, GeometryJson);

    internal static NarratorFace FromSuggestion(NarratorImage photo, JsonElement? suggestion)
    {
        var scale = Math.Min(photo.Width, photo.Height);
        var features = new NarratorFeature[]
        {
            new(photo.Width * .5, photo.Height * .57, Math.Max(3, scale * .065), Math.Max(3, scale * .025), 0),
            new(photo.Width * .46, photo.Height * .45, Math.Max(3, scale * .045), Math.Max(3, scale * .024), 0, false),
            new(photo.Width * .54, photo.Height * .45, Math.Max(3, scale * .045), Math.Max(3, scale * .024), 0, false)
        };
        var style = "photo";
        var eyeState = "partly";
        if (suggestion is { } mark)
        {
            if (mark.TryGetProperty("style", out var value)) style = value.GetString() ?? style;
            if (mark.TryGetProperty("eyeState", out value)) eyeState = value.GetString() ?? eyeState;
            features[0] = Read(mark.GetProperty("mouth"), false);
            if (mark.TryGetProperty("eyes", out var eyes))
            {
                var found = eyes.EnumerateArray().Select(eye => Read(eye, true)).OrderBy(eye => eye.X).Take(2).ToArray();
                if (found.Length == 1) features[found[0].X < features[0].X ? 1 : 2] = found[0];
                if (found.Length == 2) found.CopyTo(features, 1);
            }
        }
        return new(features, style, eyeState);
    }

    private static NarratorFeature Read(JsonElement mark, bool isEye)
    {
        if (mark.TryGetProperty("center", out var center))
        {
            var radii = mark.GetProperty("radii");
            var erase = mark.GetProperty("erase");
            return new(center[0].GetDouble(), center[1].GetDouble(),
                Math.Max(3, Math.Max(radii[0].GetDouble() * 2.2, (erase[2].GetDouble() - erase[0].GetDouble()) * 1.15)),
                Math.Max(3, Math.Max(radii[1].GetDouble() * 2.3, (erase[3].GetDouble() - erase[1].GetDouble()) * 1.3)), 0);
        }
        var points = mark.GetProperty("points");
        var a = points[0];
        var b = points[points.GetArrayLength() - 1];
        var dx = b[0].GetDouble() - a[0].GetDouble();
        var dy = b[1].GetDouble() - a[1].GetDouble();
        var width = Math.Sqrt(dx * dx + dy * dy);
        var x = (a[0].GetDouble() + b[0].GetDouble()) / 2;
        var y = (a[1].GetDouble() + b[1].GetDouble()) / 2;
        double height;
        if (isEye)
        {
            var depths = mark.GetProperty("depth");
            height = Math.Max(width * .32, (depths[0].GetDouble() + depths[1].GetDouble()) * 1.7);
        }
        else
        {
            x = points[1][0].GetDouble();
            y = points[1][1].GetDouble();
            height = Math.Max(width * .40, mark.GetProperty("opening").GetDouble() * 2.2);
        }
        return new(x, y, Math.Max(3, width * 1.10), Math.Max(3, height), Math.Atan2(dy, dx) * 180 / Math.PI);
    }
}
