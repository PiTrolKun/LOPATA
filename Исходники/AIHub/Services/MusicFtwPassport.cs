using System.Text.Json;

namespace AIHub.Services;

internal static class MusicFtwPassport
{
    internal const string Tag = "LOPATA_FTW_RENDER";

    internal static string Create(MusicGenerationJob job, MusicGenerationVariant variant)
    {
        var decoder = MusicFtwDecoders.Get(job.Expert.Ftw!.Decoder);
        JsonElement receipt = default;
        if (variant.ExecutionReceipt is { Length: > 0 } saved)
        {
            using var document = JsonDocument.Parse(saved);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
                receipt = document.RootElement.Clone();
        }

        return JsonSerializer.Serialize(new
        {
            schema = 1,
            operation = job.Resing is null ? "music/generate" : MusicResingWork.Kind,
            variation = job.Variation,
            modelRevision = job.ModelRevision,
            decoderId = decoder.Id,
            decoderRevision = job.DecoderRevision,
            runtimeRevision = job.RuntimeRevision,
            runtimePack = variant.UsedRuntimePack,
            device = variant.Hardware,
            durationSeconds = variant.DurationSeconds,
            languageSeed = variant.LanguageSeed,
            soundSeed = variant.SoundSeed,
            scoreSeed = MusicFtwWorker.ReadScoreSeed(variant.ExecutionReceipt),
            scoreHash = variant.EffectivePlanHash ?? variant.PlanHash,
            steps = Number("steps"),
            solver = Option("solver", ["multistep", "midpoint"]),
            cot = Option("cot", ["full", "melody", "off"]),
            guidance = Number("cfg_scale"),
            lyricsGuidance = Number("cfg_lyrics"),
            pieces = Flag("nar_pieces"),
            scoreGuard = Flag("score_guard")
        });

        JsonElement Field(string name) =>
            receipt.ValueKind == JsonValueKind.Object && receipt.TryGetProperty(name, out var value) ? value : default;

        double? Number(string name) =>
            Field(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var number) &&
            double.IsFinite(number) ? number : null;

        string? Option(string name, string[] allowed) =>
            Field(name) is { ValueKind: JsonValueKind.String } value && value.GetString() is { } option &&
            allowed.Contains(option) ? option : null;

        bool? Flag(string name) => Field(name).ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null
        };
    }
}
