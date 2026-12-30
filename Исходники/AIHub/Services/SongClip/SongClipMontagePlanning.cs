using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.SongClip;

/// <summary>Checkpointed Any Song director. Retires the resident planner before video inference.</summary>
internal static class SongClipMontagePlanning
{
    private sealed record Binding(int Schema, string InputHash, string PlanSha256);
    private sealed record Progress(int Schema, string InputHash, string ReferenceHash, string StoryHash,
        string BatchesSha256, SongClipMontagePlan[] Batches);

    internal static async Task<SongClipMontagePlan> EnsureAsync(SongClipAttempt attempt, SongClipStore store, string job,
        SongClipMontageAnalysis analysis, Action<double, string> progress, CancellationToken token,
        SongClipPlannerSession? warmedSession = null, string? plannerId = null)
    {
        var boundInput = await PrepareAsync(attempt, store, analysis, token, plannerId);
        var completed = await ReadAsync(attempt, job, analysis, boundInput, token);
        if (completed is not null) { progress(0, "SongClip.PlanReused"); return completed; }
        var session = warmedSession;
        try {
            async Task<VideoStructuredAnswer> Generate(string system, string body, object schema, int reserve, CancellationToken ct)
            {
                session ??= await SongClipPlannerModel.OpenForPlanningAsync(attempt, progress, ct, plannerId);
                return await session.GenerateAsync(system, body, schema, reserve, ct);
            }
            return await EnsureCoreAsync(attempt, job, analysis, boundInput,
                (system, body, schema, ct) => Generate(system, body, schema, SongClipPlannerRecovery.Reserve(body), ct),
                progress, token, prepareStory: true, growBatches: true, translate: Generate);
        }
        finally { if (session is not null && session != warmedSession) await session.DisposeAsync(); }
    }

    internal static async Task<SongClipMontagePlan> ReadCompletedAsync(SongClipAttempt attempt, SongClipStore store, string job,
        SongClipMontageAnalysis analysis, CancellationToken token, string? plannerId = null)
    {
        var boundInput = await PrepareAsync(attempt, store, analysis, token, plannerId);
        return await ReadAsync(attempt, job, analysis, boundInput, token) ?? throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
    }

    internal static async Task<string> PrepareAsync(SongClipAttempt attempt, SongClipStore store,
        SongClipMontageAnalysis analysis, CancellationToken token, string? plannerId)
    {
        token.ThrowIfCancellationRequested(); SongClipMontageProtocol.ValidateInput(attempt, analysis);
        var song = store.Resolve(attempt.ProjectId, attempt.Song);
        using var probe = await VideoRuntime.ProbeAsync(song, token);
        if (!double.TryParse(probe.RootElement.GetProperty("format").GetProperty("duration").GetString(),
            NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) || !double.IsFinite(duration)
            || Math.Abs(duration - analysis.DurationSeconds) > .1) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        return await SourceHashAsync(attempt, store, analysis, token, plannerId);
    }

    // Archive inspection can bind the original bytes without invoking a media tool.
    // The full duration probe in PrepareAsync remains mandatory on actual resume.
    internal static async Task<string> SourceHashAsync(SongClipAttempt attempt, SongClipStore store,
        SongClipMontageAnalysis analysis, CancellationToken token, string? plannerId)
    {
        var song = store.Resolve(attempt.ProjectId, attempt.Song);
        return SongClipMontageProtocol.Hash(new { schema = 1, source = SongClipMontageProtocol.InputHash(attempt, analysis),
            songHash = await FileHashAsync(song, token), referenceHash = await SongClipReferences.HashAsync(attempt, store, token),
            planner = plannerId ?? SongClipPlannerModel.ModelIdFor(attempt) });
    }

    // The pure hook exercises immutable analysis, repair, checkpoints and resume without a model/runtime.
    internal static async Task<SongClipMontagePlan> EnsureCoreAsync(SongClipAttempt attempt, string job,
        SongClipMontageAnalysis analysis, string boundInput,
        Func<string, string, object, CancellationToken, Task<VideoStructuredAnswer>> generate,
        Action<double, string> report, CancellationToken token, bool prepareStory = false, bool growBatches = false,
        Action<SongClipMontagePlan>? acceptedPrefix = null, Action<int, int>? workingRange = null,
        string? plannerId = null, bool englishPrompts = false,
        Func<string, string, object, int, CancellationToken, Task<VideoStructuredAnswer>>? translate = null,
        SongClipDirectionProduction? direction = null, SongClipMontageShot[]? revised = null,
        Func<SongClipMontageShot[]?>? latestRevisions = null, Func<int, int>? revisionPosition = null)
    {
        token.ThrowIfCancellationRequested(); SongClipMontageProtocol.ValidateInput(attempt, analysis);
        if (attempt.NewDirection != (direction is not null)
            || direction is not null && (!direction.Story.Approved
                || SongClipMontageProtocol.Hash(direction.Board.Analysis) != SongClipMontageProtocol.Hash(analysis)))
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        var deno = SongClipModes.IsDeno(attempt);
        var scored = direction is not null && SongClipScoreMemory.Enabled(direction.Board);
        var keepOriginals = englishPrompts && deno;
        englishPrompts |= deno;
        translate ??= (system, body, schema, _, ct) => generate(system, body, schema, ct);
        if (boundInput is null || boundInput.Length != 64 || boundInput.Any(character => !Uri.IsHexDigit(character)))
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        var completed = await ReadAsync(attempt, job, analysis, boundInput, token);
        if (completed is not null) { acceptedPrefix?.Invoke(completed); return completed; }
        var reference = await SongClipReferencePlanning.EnsureAsync(attempt, job, boundInput, generate, report, token);
        SongClipStoryPlanning.Prepared? story = null;
        if (direction is null && prepareStory && SongClipStoryBrief.Lines(attempt).Length > 0)
            story = await SongClipStoryPlanning.EnsureAsync(attempt, job, boundInput, reference, generate, report, token);
        var progressFile = Path.Combine(job, "montage-plan-progress.json");
        var referenceHash = SongClipMontageProtocol.Hash(reference.Roles);
        var storyHash = direction is null ? SongClipMontageProtocol.Hash(story) : SongClipMontageProtocol.Hash(direction);
        var batches = new List<SongClipMontagePlan>();
        // A direction film may open on cutaways. Check the combined sequence before
        // saving its final batch, while the planner can still correct that batch.
        SongClipMontageShot Current(SongClipMontageShot shot) => revised?.FirstOrDefault(r => r.Index == shot.Index) ?? shot;
        string? FinalIssue(SongClipMontagePlan candidate, bool current = false) =>
            direction is not null && batches.Count > 0 && candidate.Shots[^1].Index == analysis.Slots.Length
                ? SongClipMontageProtocol.SequenceRepair(batches.SelectMany(batch => batch.Shots)
                    .Select(shot => current ? Current(shot) : shot).Concat(candidate.Shots).ToArray(), reference.Roles)
                : null;
        if (File.Exists(progressFile)) {
            var previous = await DeserializeAsync<Progress>(progressFile, token);
            if (previous is null || previous.Schema != 1 || previous.InputHash != boundInput
                || previous.ReferenceHash != referenceHash || previous.StoryHash != storyHash || previous.Batches is null
                || previous.Batches.Length > analysis.Slots.Length
                || previous.BatchesSha256 != SongClipMontageProtocol.Hash(previous.Batches))
                throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            foreach (var batch in previous.Batches) {
                var offset = batches.Sum(item => item.Shots.Length);
                if (batch?.Shots is not { Length: > 0 } || batch.Shots.Length > analysis.Slots.Length - offset)
                    throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
                var expected = analysis.Slots.AsSpan(offset, batch.Shots.Length).ToArray();
                var validated = SongClipMontageProtocol.Validate(batch, attempt, analysis, expected,
                    batches.LastOrDefault()?.Shots.LastOrDefault(), englishPrompts: englishPrompts);
                validated = SongClipScoreReview.Resume(batch, validated, scored);
                if (keepOriginals) validated = SongClipScenePromptTranslation.WithOriginals(validated, batch.TranslatedScenes);
                RequireModel(reference, story, validated.Assistants[0]);
                if (!EqualsRoles(reference.Roles, validated.ReferenceRoles)) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
                var frozen = Freeze(batches, validated);
                if (FinalIssue(frozen) is not null)
                {
                    // A previously failed automatic attempt can redo just its ending.
                    // Never replace a draft that may already contain the user's edits.
                    if (acceptedPrefix is null && batches.Count + 1 == previous.Batches.Length) break;
                    throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
                }
                batches.Add(frozen);
            }
        }
        SongClipMontagePlan Prefix() => new()
        {
            InputHash = SongClipMontageProtocol.InputHash(attempt, analysis),
            GlobalStyle = (story is null ? "" : story.Anchor + "\n") + batches[0].GlobalStyle,
            Shots = batches.SelectMany(batch => batch.Shots).ToArray(),
            ScoreChanges = batches.Any(batch => batch.ScoreChanges is { Length: > 0 })
                ? batches.SelectMany(batch => batch.ScoreChanges ?? []).ToArray() : null,
            TranslatedScenes = batches.Any(batch => batch.TranslatedScenes is not null)
                ? batches.SelectMany(batch => batch.TranslatedScenes ?? []).ToDictionary() : null,
            Assistants = batches[0].Assistants, ReferenceRoles = reference.Roles
        };
        if (batches.Count > 0) acceptedPrefix?.Invoke(Prefix());
        SongClipInspectionFeed.For(attempt)?.Prefix(batches);
        var preferredCount = batches.LastOrDefault()?.Shots.Length ?? SongClipPlannerRecovery.InitialBatch;
        for (var offset = batches.Sum(batch => batch.Shots.Length); offset < analysis.Slots.Length;) {
            token.ThrowIfCancellationRequested();
            var ordinal = batches.Count + 1;
            report(0, JsonSerializer.Serialize(new { kind = "planner", stage = "SongClip.PlanningBatch", current = offset + 1,
                total = analysis.Slots.Length,
                model = plannerId ?? SongClipPlannerModel.ModelIdFor(attempt) }));
            var remaining = analysis.Slots.Length - offset;
            if (acceptedPrefix is not null) remaining = SongClipScreenwriter.NextThreshold(offset, analysis.Slots.Length) - offset;
            var requestedCount = scored ? 1 : Math.Min(direction is null ? preferredCount : Math.Min(preferredCount, 6), remaining);
            var repairDraft = new SongClipDraftRepair();
            SongClipRecovery.Current?.Listen(report);
            SongClipRecovery.Current?.Work("writer", offset + 1, analysis.Slots.Length, saved: offset);
            var (accepted, count) = await SongClipPlannerRecovery.BatchAsync(requestedCount,
                async (length, pass, guidance) => {
                    workingRange?.Invoke(offset + 1, length);
                    // Use one revision snapshot for the request, its reply and both sequence checks.
                    if (latestRevisions is not null) revised = latestRevisions();
                    var writer = scored ? SongClipScoreWriter.For(direction!.Board, analysis.Slots[offset], revised, attempt) : null;
                    var previousBase = batches.LastOrDefault()?.Shots.LastOrDefault();
                    var previousShot = previousBase is null ? null : Current(previousBase);
                    VideoFailureReport.Writer?.Record(SongClipWriterJournal.Action.Request, offset + 1, length, pass, offset);
                    if (previousShot is not null)
                        VideoFailureReport.Writer?.Record(SongClipWriterJournal.Action.Prior, shot: previousShot, roles: reference.Roles,
                            revision: revisionPosition?.Invoke(previousShot.Index) ?? -1);
                    var expected = analysis.Slots.AsSpan(offset, length).ToArray();
                    var system = (direction is null ? SongClipMontageProtocol.DraftInstructions(deno) : SongClipMontageProtocol.DirectionInstructions())
                        + (englishPrompts ? "\nKeep original lyrics only in lyricAnchors. Never quote them in prompt. Describe the action in English." : "")
                        + (scored ? "\n" + SongClipVocalDirection.ScoreRules + "\n" + SongClipScoreWriter.Rules
                            : deno ? "\n" + SongClipVocalDirection.Rules : "")
                        + (guidance is null ? "" : "\n" + guidance)
                        + (direction is null ? "" : "\n" + SongClipDirectionProduction.Instructions)
                        + (direction is null && offset == 0 && length == 1 ? "\nWhen a performer reference is provided, the opening shot must show that performer." : "");
                    var body = SongClipMontageProtocol.Input(attempt, analysis, expected,
                        batches.FirstOrDefault()?.GlobalStyle, batches.SelectMany(batch => batch.Shots).TakeLast(2)
                            .Select(Current).ToArray(),
                        direction?.Context(attempt) ?? story?.Anchor ?? "", reference.Roles, direction?.Board);
                    var schema = SongClipMontageProtocol.Schema(expected.Length, reference.Roles?.Length ?? 0);
                    var requestBody = repairDraft.Input(writer?.Input(body) ?? body, guidance is not null, reference.Roles,
                        previousShot, offset + 1);
                    var format = writer?.Schema(schema) ?? schema;
                    if (writer is not null && guidance is not null)
                        (system, format) = repairDraft.Review(system, format, writer.Score.Phases.Length, reference.Roles);
                    var response = await generate(system, requestBody, format, token);
                    repairDraft.Remember(response.Text);
                    repairDraft.Audit(pass, reference.Roles, previousShot, offset + 1);
                    SongClipStore.Atomic(Path.Combine(job, $"montage-planner-{ordinal:D3}-{pass}.json"), new { response.Text, response.Model, response.IsPartial });
                    RequireModel(reference, story, response.Model);
                    var (raw, availableCount) = response.IsPartial
                        ? SongClipPlannerRecovery.InterruptedPrefix(response.Text, "shots", length) : (response.Text, length);
                    if (writer is not null)
                        raw = writer.Assemble(repairDraft.WithoutReview(raw), vocals: SongClipVocalDirection.For(SongClipVisualProtocol.Source(attempt), expected[0]));
                    Dictionary<int, SongClipSceneRevision>? originals = null;
                    if (deno)
                        (raw, originals) = await SongClipScenePromptTranslation.PrepareBatchAsync(raw, expected, reference.Roles,
                            SongClipVisualProtocol.Source(attempt), response.Model, translate, token);
                    var prefix = SongClipPlannerRecovery.PreserveValidPrefix(raw, "shots", availableCount, (text, available) =>
                        Freeze(batches, SongClipMontageProtocol.Parse(text, attempt, analysis, expected[..available], response.Model,
                            reference.Roles, previousShot, supplyTimedAnchors: true,
                            repairingReply: guidance is not null, englishPrompts: englishPrompts, scoreReview: scored)));
                    if (writer is not null)
                    {
                        prefix = SongClipScoreReview.Apply(prefix, writer.Score, attempt, expected[0]);
                        if (!response.IsPartial)
                            repairDraft.CheckReview(response.Text, prefix.Shots[0], reference.Roles);
                    }
                    // The stored groups are independently replayed without editor history.
                    // A continuation must also be safe if the preceding edit is undone.
                    if (previousBase is not null && previousShot != previousBase && prefix.Shots[0].Transition != "fresh"
                        && !SongClipMontageProtocol.CanContinue(previousBase, prefix.Shots[0]))
                    {
                        VideoFailureReport.Writer?.Record(SongClipWriterJournal.Action.SeparateShot, shot: prefix.Shots[0], prior: previousShot);
                        prefix = prefix with { Shots = [prefix.Shots[0] with { Transition = "fresh" }, .. prefix.Shots.Skip(1)] };
                    }
                    if ((FinalIssue(prefix, current: true) ?? FinalIssue(prefix)) is { } repair)
                    {
                        var error = SongClipMontageProtocol.SequenceIssue(repair, prefix.Shots[^1].Index);
                        error.Data[SongClipPlannerRecovery.RepairInstruction] = repair;
                        throw error;
                    }
                    return keepOriginals ? SongClipScenePromptTranslation.WithOriginals(prefix, originals) : prefix;
                }, report, token, plan => plan.Shots.Length, firstScene: offset + 1);
            batches.Add(accepted);
            offset += count;
            preferredCount = growBatches && count == requestedCount ? count + 1 : count;
            SongClipStore.Atomic(progressFile, new Progress(1, boundInput, referenceHash, storyHash,
                SongClipMontageProtocol.Hash(batches.ToArray()), batches.ToArray()));
            acceptedPrefix?.Invoke(Prefix());
            SongClipInspectionFeed.For(attempt)?.Prefix(batches);
            VideoFailureReport.Writer?.Record(SongClipWriterJournal.Action.Accepted, saved: offset,
                shot: accepted.Shots[^1], roles: reference.Roles, count: count);
            token.ThrowIfCancellationRequested();
        }
        var plan = Prefix();
        _ = SongClipMontageProtocol.Validate(plan, attempt, analysis, englishPrompts: englishPrompts);
        var path = Path.Combine(job, "montage-plan.json"); SongClipStore.Atomic(path, plan);
        SongClipStore.Atomic(Path.Combine(job, "montage-plan-binding.json"), new Binding(1, boundInput, await FileHashAsync(path, token)));
        report(0, "SongClip.PlanReady"); return plan;
    }

    private static void RequireModel(SongClipReferencePlanning.Prepared reference, SongClipStoryPlanning.Prepared? story, OutputModelUse model)
    {
        if (!SongClipMontageProtocol.KnownModel(model) || reference.Model is not null && reference.Model != model
            || story is not null && story.Model != model)
            throw SongClipPlannerIssue.Error(SongClipPlannerRule.ChangedModel, field: SongClipPlannerField.Model);
    }

    private static SongClipMontagePlan Freeze(List<SongClipMontagePlan> previous, SongClipMontagePlan next)
    {
        if (previous.Count == 0) return next;
        var first = previous[0];
        if (!first.Assistants.SequenceEqual(next.Assistants))
            throw SongClipPlannerIssue.Error(SongClipPlannerRule.ChangedModel, field: SongClipPlannerField.Model);
        if (ComparableStyle(first.GlobalStyle) != ComparableStyle(next.GlobalStyle))
        {
            var error = SongClipPlannerIssue.Error(SongClipPlannerRule.ChangedStyle, field: SongClipPlannerField.GlobalStyle);
            error.Data[SongClipPlannerRecovery.RepairInstruction] =
                "Copy acceptedGlobalStyle exactly. Put additional visual details only in the individual shot prompts.";
            throw error;
        }
        return next with { GlobalStyle = first.GlobalStyle };
    }

    private static string ComparableStyle(string text)
    {
        var punctuation = text.Replace('\u2018', '\'').Replace('\u2019', '\'');
        // CRT repeats a property already stated when the light comes from that TV set.
        return Regex.Replace(punctuation, @"(\bcathode-ray light of (?:an?|the) (?:[A-Za-z-]+ )*)CRT (?=TV set\b)",
            "$1", RegexOptions.CultureInvariant);
    }

    internal static async Task<SongClipMontagePlan?> ReadAsync(SongClipAttempt attempt, string job,
        SongClipMontageAnalysis analysis, string boundInput, CancellationToken token)
    {
        var path = Path.Combine(job, "montage-plan.json"); var bindingFile = Path.Combine(job, "montage-plan-binding.json");
        if (!File.Exists(bindingFile)) {
            if (new[] { "request.json", "worker-result.json", "montage-state.json", "motion-state.json", "clip.mp4" }
                .Any(name => File.Exists(Path.Combine(job, name)))) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            return null;
        }
        if (!File.Exists(path)) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        var binding = await DeserializeAsync<Binding>(bindingFile, token);
        if (binding is null || binding.Schema != 1 || binding.InputHash != boundInput || binding.PlanSha256 != await FileHashAsync(path, token))
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        var plan = await DeserializeAsync<SongClipMontagePlan>(path, token) ?? throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        var validated = SongClipMontageProtocol.Validate(plan, attempt, analysis, englishPrompts: SongClipModes.IsDeno(attempt));
        return SongClipScenePromptTranslation.WithOriginals(
            SongClipScoreReview.Resume(plan, validated, attempt.NewDirection), plan.TranslatedScenes);
    }

    private static bool EqualsRoles(SongClipReferenceRole[]? left, SongClipReferenceRole[]? right) => left is null ? right is null
        : right is not null && left.SequenceEqual(right);
    private static async Task<T?> DeserializeAsync<T>(string path, CancellationToken token)
    {
        try { return JsonSerializer.Deserialize<T>(await File.ReadAllTextAsync(path, token)); }
        catch (JsonException error) { throw new InvalidDataException(SongClipMontageProtocol.Mismatch, error); }
    }
    private static async Task<string> FileHashAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token));
    }
}
