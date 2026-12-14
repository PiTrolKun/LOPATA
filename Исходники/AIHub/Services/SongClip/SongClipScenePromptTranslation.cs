using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.SongClip;

/// <summary>Translate only the writer's visual description. Never send the song or its timing to the translator.</summary>
internal static class SongClipScenePromptTranslation
{
    private static readonly Regex Quotes = new(
        """(?<!\w)'[^'\r\n]*'(?!\w)|"[^"]*"|“[^”]*”|‘[^’]*’|«[^»]*»|「[^」]*」|『[^』]*』""",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    internal static async Task<SongClipSceneRevision?> TranslateAsync(SongClipMontageShot shot, SongClipReferenceRole[]? roles,
        SongClipLyricSource source, OutputModelUse model,
        Func<string, string, object, int, CancellationToken, Task<VideoStructuredAnswer>> generate, CancellationToken token)
    {
        var text = shot.Prompt.Trim();
        // A quotation inside an English description stays with the existing exact, timed lyric check.
        if (!SongClipScreenwriterTranslation.HasHan(text) || !SongClipScreenwriterTranslation.HasHan(Quotes.Replace(text, ""))
            || source.Lines.Contains(text, StringComparer.Ordinal) || source.Timings.Any(cue => cue.Text == text))
            return null;

        SongClipMontageProtocol.ValidateEditedShot(shot, roles);
        token.ThrowIfCancellationRequested();
        var english = await SongClipScreenwriterTranslation.TranslateAsync(text, false, generate, token);
        if (english.Model is not { } translator || translator with { Role = model.Role } != model)
            throw new InvalidDataException(SongClipMontageProtocol.InvalidReply);
        SongClipMontageProtocol.ValidateEditedShot(shot with { Prompt = english.Text }, roles);
        return english with { Model = model, RelatedModels = [translator] };
    }

    internal static async Task<(string Raw, Dictionary<int, SongClipSceneRevision>? Originals)> PrepareBatchAsync(
        string raw, SongClipMontageSlot[] slots, SongClipReferenceRole[]? roles, SongClipLyricSource source, OutputModelUse model,
        Func<string, string, object, int, CancellationToken, Task<VideoStructuredAnswer>> generate, CancellationToken token)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(raw, documentOptions: new() { AllowDuplicateProperties = false }); }
        catch (JsonException) { return (raw, null); }
        if (root is not JsonObject obj || obj["shots"] is not JsonArray rows) return (raw, null);
        var translatedStyle = false;
        if (obj["globalStyle"] is JsonValue style && style.TryGetValue<string>(out var description) &&
            description.Length <= 1200 && SongClipScreenwriterTranslation.HasHan(Quotes.Replace(description, "")))
        {
            try
            {
                var english = await SongClipScreenwriterTranslation.TranslateAsync(description, false, generate, token);
                if (english.Model is not { } translator || translator with { Role = model.Role } != model)
                    throw new InvalidDataException(SongClipMontageProtocol.InvalidReply);
                obj["globalStyle"] = english.Text;
                translatedStyle = true;
            }
            catch (InvalidDataException error) when (error.Message == "SongClip.Screenwriter.TranslationInvalid")
            { throw new InvalidDataException(SongClipMontageProtocol.InvalidReply, error); }
        }
        Dictionary<int, SongClipSceneRevision>? originals = null;
        for (var i = 0; i < Math.Min(rows.Count, slots.Length); i++)
        {
            if (rows[i] is not JsonObject row || row["prompt"] is not JsonValue prompt
                || !prompt.TryGetValue<string>(out var text) || !SongClipScreenwriterTranslation.HasHan(text)) continue;
            try
            {
                var shot = row.Deserialize<SongClipMontageShot>();
                if (shot?.Index != slots[i].Index || shot.ReferenceIndices is null) break;
                var prepared = SongClipSubjectVariants.ResolveDraft(shot, roles);
                var revision = await TranslateAsync(prepared, roles, source, model, generate, token);
                if (revision is null) continue;
                row["prompt"] = revision.Text;
                if (!ReferenceEquals(prepared.ReferenceIndices, shot.ReferenceIndices))
                    row["referenceIndices"] = JsonSerializer.SerializeToNode(prepared.ReferenceIndices);
                (originals ??= [])[shot.Index] = revision;
            }
            // Leave this row intact for normal validation, prefix retention and targeted repair.
            catch (JsonException) { break; }
            catch (InvalidDataException error) when (error.Message is SongClipMontageProtocol.InvalidReply
                or "SongClip.Screenwriter.TranslationInvalid") { break; }
        }
        return (originals is null && !translatedStyle ? raw : obj.ToJsonString(), originals);
    }

    internal static SongClipMontagePlan WithOriginals(SongClipMontagePlan plan, Dictionary<int, SongClipSceneRevision>? originals)
    {
        if (originals is null) return plan;
        Dictionary<int, SongClipSceneRevision>? accepted = null;
        foreach (var shot in plan.Shots)
        {
            if (!originals.TryGetValue(shot.Index, out var revision)) continue;
            // Never replace an accepted English prompt with data from the display history.
            if (revision?.ChineseText is not { Length: > 0 } source || revision.Model != plan.Assistants[0]
                || !SongClipScreenwriterTranslation.HasHan(source)
                || !SongClipScreenwriterTranslation.ReferenceMarkers(source).SequenceEqual(
                    SongClipScreenwriterTranslation.ReferenceMarkers(shot.Prompt)))
                throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            (accepted ??= [])[shot.Index] = revision with { Text = shot.Prompt };
        }
        return plan with { TranslatedScenes = accepted };
    }
}
