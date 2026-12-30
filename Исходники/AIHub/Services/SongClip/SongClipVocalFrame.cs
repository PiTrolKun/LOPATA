using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Services.SongClip;

// Keep the author's decision on the board, but derive every local offset again from
// the current cut. A merge, a split or a change of photo must not leave stale cues.
internal sealed partial class SongClipVocalFrame
{
    private readonly LightVocalPolicy? _policy;
    private readonly Phrase[] _phrases;
    private sealed record Phrase(double Start, double? End, int[][] Voices, bool Chorus, bool Tagged);
    private const double Epsilon = 0.000001;
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Tag = new(@"\[([^\]\r\n]{1,120})\]", Options);
    private static readonly Regex Part = new(@"^[ЖМХГFM][1-9]\d{0,3}$", Options);
    private static readonly Regex Refrain = new(@"^(?:chorus|refrain|припев)(?:\s*\d+)?$", Options);

    internal static async Task<LightVocalPolicy?> ReadPolicyAsync(SongClipAttempt attempt, SongClipDirectionStory story,
        Func<string, string, object, int, CancellationToken, Task<VideoStructuredAnswer>> generate, CancellationToken token)
    {
        if (!attempt.NewDirection || attempt.LightPro || SongClipVisualProtocol.Source(attempt).Timings.Length == 0)
            return null;
        static IEnumerable<string> Sentences(string? text) => Regex.Split(text ?? "", @"(?<=[.!?])\s+|\r?\n")
            .Select(s => s.Trim()).Where(s => s.Length > 0);
        var brief = attempt.Settings.Prompt == new SongClipSettings().Prompt ? "" : attempt.Settings.Prompt;
        var original = Sentences(story.Original).ToHashSet(StringComparer.Ordinal);
        var decisions = Sentences(brief)
            .Concat(SongClipReferences.For(attempt).Where(p => p.Direction?.CanSing == true)
                .SelectMany(p => Sentences(p.Direction!.Appearances).Concat(Sentences(p.Direction.Rules))))
            .Concat(Sentences(story.Text).Where(s => !original.Contains(s))).ToArray();
        var result = await LightRoom.ExtractVocalPolicyAsync(decisions,
            (system, body, schema, reserve, _, ct) => generate(system, body,
                new { type = "json_schema", json_schema = new { name = "song_vocal_frame", strict = true, schema } },
                reserve, ct), token);
        // A voice description or an instruction to keep it off screen cannot be
        // accepted as evidence, even if the classifier mistakenly cites that line.
        return result is not null && NoCamera.IsMatch(result.Evidence) ? null : result;
    }

    private static readonly Regex NoCamera = new(
        @"^(?:(?:мужской|женский|смешанный)?\s*вокал|(?:male|female|mixed)?\s*vocals?)\s*[.!?]*$" +
        @"|\b(?:по[её]т|поют|вокал|голос|исполнитель(?:ница)?|певец|певица)\s+за\s+кадром\b" +
        @"|\b(?:sings?|singing|vocals?|voice|singer)\s+off[- ]?(?:screen|camera)\b", Options);

    internal static SongClipVocalFrame? Create(SongClipAttempt attempt, LightVocalPolicy? policy) =>
        !attempt.NewDirection || attempt.LightPro || policy == null ? null : new(attempt, policy);

    internal static SongClipVocalFrame? Tagged(SongClipAttempt attempt)
    {
        if (!attempt.NewDirection || attempt.LightPro) return null;
        var map = new SongClipVocalFrame(attempt, null);
        return map._phrases.Any(p => p.Tagged) ? map : null;
    }

    private SongClipVocalFrame(SongClipAttempt attempt, LightVocalPolicy? policy)
    {
        _policy = policy;
        var song = SongClipVisualProtocol.Source(attempt);
        var refrain = policy?.Closer == true ? LightVocalPolicy.Refrains(song).ToHashSet() : [];
        var candidates = SongClipReferences.For(attempt).Select((picture, i) => (picture, index: i + 1))
            .Where(p => p.picture.Kind == "performer" && p.picture.Direction is { CanSing: true } card
                && SongClipDirectionReference.Vocal(card.Role))
            .GroupBy(p => p.picture.Direction!.EntityId)
            .Select(g => new
            {
                Images = g.Select(x => x.index).ToArray(),
                Names = g.Select(x => x.picture.Direction!.Name.Trim()).Where(x => x.Length != 0)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase),
                Lead = g.Any(x => x.picture.Direction!.Role == "leadVocal")
            }).ToArray();
        var names = candidates.SelectMany(x => x.Names).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var primary = candidates.Length == 1 ? candidates : candidates.Where(p => p.Lead).ToArray();

        // The normal LRC reader strips stage directions. Recover only explicit labels
        // from the matching authored row. Never guess a duet from gender or order.
        var tags = new Dictionary<(long Start, string Text), List<string>>();
        static (long, string) Key(SongClipLyricCue c) => ((long)Math.Round(c.StartSeconds * 1000), c.Text.Trim());
        foreach (var line in attempt.Timings.Split('\n'))
        {
            if (!line.Contains('[')) continue;
            var labels = Labels(line);
            if (labels.Length == 0) continue;
            var parsed = new List<SongClipLyricCue>();
            SongClipVisualProtocol.ReadTimingRow(line, parsed);
            foreach (var cue in parsed)
            {
                if (!tags.TryGetValue(Key(cue), out var list)) tags.Add(Key(cue), list = []);
                list.AddRange(labels);
            }
        }
        string[] Labels(string text) => Tag.Matches(text).SelectMany(m => Regex.Split(m.Groups[1].Value, @"\s*[+,/]\s*"))
            .Select(s => s.Trim()).Where(s => Part.IsMatch(s) || names.Contains(s) || Refrain.IsMatch(s)).ToArray();

        _phrases = song.Timings.Select(cue =>
        {
            var labels = Labels(cue.Text).Concat(tags.GetValueOrDefault(Key(cue)) ?? [])
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var parts = labels.Where(p => !Refrain.IsMatch(p)).ToArray();
            int[][] voices = parts.Length == 0 ? primary.Length == 1 ? [primary[0].Images] : []
                : parts.Select(p =>
                {
                    var assigned = candidates.Where(c => c.Names.Contains(p)).ToArray();
                    return assigned.Length == 1 ? assigned[0].Images : Array.Empty<int>();
                }).ToArray();
            return new Phrase(cue.StartSeconds, cue.EndSeconds, voices,
                policy?.Closer == true && (refrain.Contains(cue) || labels.Any(Refrain.IsMatch)), parts.Length > 0);
        }).ToArray();
    }

    internal object Guide(Board.Cell[] cells) => cells.Select(c => new
    {
        slot = c.Id,
        pictures = During(c.Start, c.End).SelectMany(p => p.Voices).Where(v => v.Length > 0)
            .Select(v => v[0]).Distinct().ToArray()
    }).Where(c => c.pictures.Length > 0).ToArray();

    private IEnumerable<Phrase> During(double start, double end) => _phrases.Where(c => c.Start < end - Epsilon
        && (c.End is { } stop ? stop > start + Epsilon : c.Start >= start - Epsilon));

    internal Shot? At(SongClipMontageSlot slot)
    {
        var phrases = During(slot.StartSeconds, slot.EndSeconds).ToArray();
        if (phrases.Length == 0 || _policy is null) return null;
        if (phrases.Any(p => p.Voices.Length == 0 || p.Voices.Any(images => images.Length == 0)))
            throw Error(slot, "Unlinked");
        return new(slot, _policy, phrases.Select(c => Local(slot, c)).ToArray());
    }

    private static Window Local(SongClipMontageSlot slot, Phrase c) => new(Math.Max(0, c.Start - slot.StartSeconds),
        c.End is { } end ? Math.Min(slot.EndSeconds, end) - slot.StartSeconds : null, c.Voices, c.Chorus);

    // A named part is evidence for who sings, not a request for a portrait.
    // Return null to keep the original direction, empty text for off-screen vocals.
    internal string? OptionalCommand(SongClipMontageSlot slot, SongClipMontageShot shot)
    {
        var phrases = During(slot.StartSeconds, slot.EndSeconds).ToArray();
        if (!phrases.Any(p => p.Tagged)) return null;
        var selected = shot.ReferenceIndices;
        var variantsOnly = SongClipSubjectVariants.Portrayals(shot.Prompt)
            .Where(x => !x.IncludesOriginal).Select(x => x.Source).ToHashSet();
        var visible = phrases.Select(c => Local(slot, c) with
        {
            Voices = c.Voices.Where(v => v.Any(i => selected.Contains(i) && !variantsOnly.Contains(i))).ToArray()
        }).Where(w => w.Voices.Length > 0).ToArray();
        return visible.Length == 0 ? "" : Shot.VoiceCommand(visible, selected);
    }

    private static InvalidDataException Error(SongClipMontageSlot slot, string reason, bool retry = false)
    {
        var error = retry ? SongClipPlannerIssue.Error(SongClipPlannerRule.VocalConflict, slot.Index) :
            new InvalidDataException("SongClip.VocalFrame." + reason);
        var time = TimeSpan.FromSeconds(slot.StartSeconds).ToString(@"mm\:ss\.ff", CultureInfo.InvariantCulture)
            + " – " + TimeSpan.FromSeconds(slot.EndSeconds).ToString(@"mm\:ss\.ff", CultureInfo.InvariantCulture);
        error.Data[nameof(SongClipReferenceIssue)] = new SongClipReferenceIssue("Vocal" + reason, slot.Index, time);
        if (retry) error.Data[SongClipPlannerRecovery.RepairInstruction] =
            $"Shot {slot.Index} requires a visible vocalist. Keep the story action, allow an unobstructed view of the vocalist's face and lips, omit off-screen voice and rear views.";
        return error;
    }

    internal static void Validate(SongClipAttempt attempt, Board.Prepared? board, SongClipMontageShot shot,
        SongClipMontageSlot slot) => Create(attempt, board?.VocalPolicy)?.At(slot)?.Check(shot);

    internal static void Validate(SongClipAttempt attempt, Board.Prepared? board, SongClipMontagePlan plan,
        SongClipMontageAnalysis analysis)
    {
        if (Create(attempt, board?.VocalPolicy) is not { } vocals) return;
        if (analysis.Slots.Length != plan.Shots.Length) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        for (int i = 0; i < plan.Shots.Length; ++i) vocals.At(analysis.Slots[i])?.Check(plan.Shots[i]);
    }
}
