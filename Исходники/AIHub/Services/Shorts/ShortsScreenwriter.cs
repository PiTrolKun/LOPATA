using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.Shorts;

internal sealed record ShortsBeat(string Action, string Sound, string LineId, string Speaker,
    double Rate, string TextId, string Surface, double MotionSeconds)
{
    internal double SpeechSeconds { get; init; }
    internal double Seconds => Math.Max(MotionSeconds, SpeechSeconds);
}

internal sealed record ShortsScript(string[] Roles, ShortsBeat[] Beats)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };

    internal static ShortsScript Read(ShortsScriptText source, string json)
    {
        // With no reference photos the schema omits the roles field.
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("intervals", out var rows))
            throw Invalid();
        var roles = root.TryGetProperty("roles", out var roleArray) ? roleArray.Deserialize<string[]>(Options) : [];
        var raw = rows.Deserialize<ShortsBeat[]>(Options);
        if (raw is not { Length: > 0 } || raw.Any(x => x is null) || roles is null ||
            roles.Length != source.Roles.Length || roles.Any(x => x is null || UnsafeProse(x)))
            throw Invalid();
        List<ShortsBeat> beats = [];
        var remaining = new HashSet<string>(source.Fragments.Keys);
        var spoken = new Queue<string>(source.Fragments.Keys.Where(k => !k.StartsWith('T')));
        for (var i = 0; i < raw.Length; i++)
        {
            var b = raw[i];
            if (i + 1 < raw.Length && SameMoment(b, raw[i + 1]))
                b = b with { Action = Sentence(b.Action) + " " + raw[++i].Action };
            if (!double.IsFinite(b.MotionSeconds) || b.MotionSeconds < 0 || !double.IsFinite(b.Rate))
                throw Invalid();
            if (b.LineId.Length > 0)
            {
                if (b.Rate <= 0 || !spoken.TryDequeue(out var next) || next != b.LineId ||
                    !remaining.Remove(b.LineId) || !Regex.IsMatch(b.Speaker, @"^S[1-9]\d*\z")) throw Invalid();
                var line = source.Fragments[b.LineId];
                if (line.Speaker.Length > 0 && b.Speaker != line.Speaker) throw Invalid();
                b = b with { SpeechSeconds = line.ReadingSeconds(b.Rate) };
            }
            else if (b.Speaker.Length != 0) throw Invalid();
            if (b.TextId.Length > 0)
            {
                if (!b.TextId.StartsWith('T') || !remaining.Remove(b.TextId) || string.IsNullOrWhiteSpace(b.Surface))
                    throw Invalid();
            }
            else if (!string.IsNullOrWhiteSpace(b.Surface)) throw Invalid();

            var action = b.Action;
            foreach (var key in new[] { b.LineId, b.TextId }.Where(k => k.Length > 0))
            {
                var token = new Regex(@"[(«“""{]?\b" + Regex.Escape(key) + @"\b[)»”""}]?");
                if (token.Matches(action).Count > 1) throw Invalid();
                action = token.Replace(action, key == b.TextId ? "the lettering" : "the line");
            }
            if (b.Seconds <= 0 || !double.IsFinite(b.Seconds) || UnsafeProse(action) ||
                UnsafeProse(b.Sound) || UnsafeProse(b.Surface) || string.IsNullOrWhiteSpace(action) && b.LineId.Length == 0)
                throw Invalid();
            beats.Add(b with { Action = Sentence(action), Sound = Sentence(b.Sound) });
        }
        if (remaining.Count != 0) throw Invalid();
        return new(roles, [.. beats]);
    }

    private static bool UnsafeProse(string value) =>
        Regex.IsMatch(value, @"[<>""«»“”]|\b[LQT]\d+\b") || value.Any(c => c > 127 && char.IsLetter(c));

    private static string Sentence(string text) => text.Trim() is { Length: > 0 } value
        ? value + (".?!".Contains(value[^1]) ? "" : ".") : "";

    // A movement and its simultaneous speech sometimes arrive as two descriptions.
    // Only coalesce identical source occurrences. Two authored repetitions have distinct IDs.
    private static bool SameMoment(ShortsBeat a, ShortsBeat b) =>
        a.MotionSeconds > 0 && b.MotionSeconds == 0 && a.LineId.Length > 0 && a.TextId.Length > 0 &&
        (a.LineId, a.Speaker, a.Rate, a.TextId, a.Surface, a.Sound) ==
        (b.LineId, b.Speaker, b.Rate, b.TextId, b.Surface, b.Sound);

    internal static InvalidDataException Invalid() => new("Shorts.ScriptFailed");
}

internal static class ShortsScreenwriter
{
    internal static string Instructions(ShortsScriptText? source = null)
    {
        using var reader = new StreamReader(typeof(ShortsScreenwriter).Assembly.GetManifestResourceStream("AIHub.ShortsScreenwriter")!);
        // A pause example can bias an unrelated silent scene or a single monologue.
        // Count authored lines, including repetitions, before H3 splits long lines.
        var parts = reader.ReadToEnd().Trim().Split(["[[dialogue]]", "[[/dialogue]]"], StringSplitOptions.None);
        if (parts.Length != 3) throw ShortsScript.Invalid();
        var dialogue = source?.Fragments.Keys.Count(k => !k.StartsWith('T')) >= 2;
        return parts[0] + (dialogue ? parts[1].ReplaceLineEndings("\n") : "") + parts[2];
    }

    internal static async Task<ShortsJob> PrepareAsync(ShortsJob job, Action<string> report, CancellationToken token)
    {
        if (!job.NeedsScript) return job;
        var source = ShortsScriptText.Parse(job.Script!);
        var request = new VideoConceptModelRequest(ManagedModelCatalog.LetItOutArtifactId,
            LetItOutModel.ModelPath(job.ModelsRoot), EngineSetSelection.ActiveId)
        { SongPlannerModelsRoot = Path.GetFullPath(job.ModelsRoot), SongPlannerContext = VideoConceptModels.Context };
        var assistant = new VideoConceptAssistant(new UserContextService(new UserProfileStore(), new IpLocationService()),
            adaptiveContext: true);
        var instructions = Instructions(source);
        var input = source.Input();
        var schema = source.ResponseSchema();
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                report(attempt == 0 ? "Shorts.ScriptPlanning" : "Shorts.ScriptRetry");
                try
                {
                    var answer = await assistant.GenerateStructuredAsync(request, instructions, input, schema,
                        2400, token, temperature: 0);
                    token.ThrowIfCancellationRequested();
                    var script = ShortsScript.Read(source, answer.Text);
                    var prepared = job.WithScript(source, script, answer.Model with { Role = "shorts screenwriter" });
                    token.ThrowIfCancellationRequested();
                    prepared.Save();
                    return prepared;
                }
                catch (Exception e) when (e is JsonException or InvalidDataException { Message: "Shorts.ScriptFailed" })
                {
                    if (attempt != 0) throw new InvalidDataException("Shorts.ScriptFailed", e);
                    // If the extra example confused the planner, retry with the original prompt.
                    instructions = Instructions() + "\nПроверь, что каждому ключу соответствует ровно одна строка. " +
                        "Не копируй слова, метки и теги в описание. Все описания и роли только на английском.";
                }
            }
        }
        finally { await assistant.RetireAsync(); }
    }
}
