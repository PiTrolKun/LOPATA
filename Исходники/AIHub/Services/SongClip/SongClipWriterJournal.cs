using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lopata.Updates;
using Problem = AIHub.Services.SongClip.SongClipPlannerRule;

namespace AIHub.Services.SongClip;

// Only typed metadata. Never copy prompts, answers, filenames or exception messages
// to the desktop report or the separate history export.
internal sealed class SongClipWriterJournal(string root, Guid operation, Guid version, int model, bool reasoning)
{
    internal enum Action
    {
        Start, Continue, Request, Retry, Rejected, Accepted, SeparateShot, Concealed, Pause, Stop, Finish,
        ChangeModel, SaveReferences, SaveEdit, Undo, Redo, Failed, Completed, SaveFailed, Leave, CancelEdit,
        Prepare, Warm, Regenerate, Translate, Import, Snapshot, Prior, ModelReply, DraftIssue, FixReview
    }

    internal enum Review { NotApplied, Unrecognized, VisibilityEvidence, Corrected, Uncertain }
    private enum Cut { None, Visibility, Pictures, Portrayal, Capacity, PreviousRevision, FirstShot }
    private sealed record Entry(long Number, DateTimeOffset Time, Guid Operation, Guid Run, Guid Version,
        int Model, bool Reasoning, Action Event, int Saved, int Scene, int Count, int Pass, int Revision, int PriorRevision,
        int[]? Selected, int[]? Mentioned, int[]? Variants, bool? PerformerVisible, int[]? Performers,
        int[]? Available, Problem Problem, Cut Cut, bool? Linked, int? Marker = null, int? Variant = null,
        int? Phase = null, Review? Correction = null, SongClipPlannerField? Field = null);
    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter<SongClipPlannerField>(JsonNamingPolicy.CamelCase, false),
            new JsonStringEnumConverter() }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private static readonly object Gate = new();
    private const int MaxBytes = 4 * 1024 * 1024;
    private const string History = "writer-events.jsonl";
    private readonly Guid _run = Guid.NewGuid();
    private int _saved;
    private (int Scene, int Count, int Pass) _request;
    private bool _whole;
    private readonly Queue<Entry> _recent = new();
    private static long _last;
    internal static int ModelIndex(string id) => Array.FindIndex(SongClipScreenwriterChoice.All, choice => choice.Id == id);
    internal static Guid Id(string? id) => Guid.TryParseExact(id, "N", out var value) ? value : Guid.Empty;
    internal bool IsFor(string directory, string script) =>
        string.Equals(root, directory, StringComparison.OrdinalIgnoreCase) && version == Id(script);

    internal void Begin(bool resume, bool whole, int scene, int saved)
    {
        _whole = whole;
        Record(resume ? Action.Continue : Action.Start, whole ? saved + 1 : scene, saved: saved);
    }

    internal void Reject(Exception error, SongClipMontageShot? shot = null, int scene = 0, int count = 0, int pass = 0)
    {
        // A reference failure can enter via both direct validation and the batch catch.
        // Keep the first event with its complete picture/visibility evidence.
        if (pass == 0) pass = _request.Pass;
        if (error.Data[typeof(SongClipWriterJournal)] is (Guid run, int attempt) && run == _run && attempt == pass) return;
        error.Data[typeof(SongClipWriterJournal)] = (_run, pass);
        Record(Action.Rejected, scene, count, pass, shot: shot,
            issue: error.Data[nameof(SongClipReferenceIssue)] as SongClipReferenceIssue, reason: SongClipPlannerIssue.From(error));
    }

    internal void Record(Action action, int scene = 0, int count = 0, int pass = 0, int? saved = null,
        SongClipMontageShot? shot = null, SongClipReferenceRole[]? roles = null, int revision = -1,
        int priorRevision = -1, SongClipReferenceIssue? issue = null, SongClipMontageShot? prior = null,
        int? phase = null, Review? correction = null, SongClipPlannerIssue? reason = null)
    {
        try
        {
            lock (Gate)
            {
                if (saved.HasValue) _saved = saved.Value;
                if (action == Action.Request) _request = (scene, count, pass);
                if (action == Action.Accepted) _request = default;
                if (action is Action.Rejected or Action.Retry or Action.Failed)
                {
                    if (reason is { Scene: > 0 }) scene = reason.Scene;
                    if (scene == 0) scene = _request.Scene;
                    if (count == 0) count = _request.Count;
                    if (pass == 0) pass = _request.Pass;
                }
                var cut = action != Action.SeparateShot || shot is null ? Cut.None
                    : prior is null ? Cut.FirstShot
                    : shot.ReferenceIndices.Length >= SongClipReferences.MaximumCount ? Cut.Capacity
                    : prior.PerformerVisible != shot.PerformerVisible ? Cut.Visibility
                    : !prior.ReferenceIndices.SequenceEqual(shot.ReferenceIndices) ? Cut.Pictures
                    : !SongClipMontageProtocol.CanContinue(prior, shot) ? Cut.Portrayal : Cut.PreviousRevision;
                var marker = issue is null ? null : SongClipSubjectVariants.Markers().Match(issue.Marker);
                var row = new Entry(_last = Math.Max(_last + 1, DateTime.UtcNow.Ticks), DateTimeOffset.UtcNow,
                    operation, _run, version, model, reasoning, action, _saved, issue?.Scene ?? shot?.Index ?? scene,
                    count, pass, revision, priorRevision, issue?.Selected ?? shot?.ReferenceIndices,
                    issue?.Mentioned ?? (shot is null ? null : SongClipSubjectVariants.Markers().Matches(shot.Prompt)
                        .Select(SongClipSubjectVariants.SourceIndex).Distinct().ToArray()),
                    shot is null ? null : SongClipSubjectVariants.Sources(shot.Prompt),
                    issue?.PerformerVisible ?? shot?.PerformerVisible,
                    issue?.Performers ?? roles?.Where(r => r.Kind == "performer").Select(r => r.Index).ToArray(),
                    issue?.Available ?? roles?.Select(r => r.Index).ToArray(),
                    reason?.Rule ?? (Enum.TryParse<Problem>(issue?.Key, out var problem) ? problem
                        : action is Action.Rejected or Action.Retry ? Problem.InvalidPlan : Problem.None),
                    cut, (issue?.Transition ?? shot?.Transition) switch { "fresh" => false, "match" or "continue" => true, _ => null },
                    marker?.Success == true ? SongClipSubjectVariants.SourceIndex(marker) : null,
                    marker?.Groups[2].Success == true && int.TryParse(marker.Groups[2].Value.AsSpan(1), out var variant) ? variant : null,
                    reason?.Phase ?? phase, correction, reason?.Field);
                if (_recent.Count >= 24) _recent.Dequeue();
                _recent.Enqueue(row);
                var file = Path.Combine(root, History);
                SafeUpdatePath.RejectLinks(file);
                Directory.CreateDirectory(root);
                if (File.Exists(file) && new FileInfo(file).Length >= MaxBytes)
                    File.Move(file, file + ".previous", overwrite: true);
                File.AppendAllText(file, JsonSerializer.Serialize(row, Options) + "\n");
            }
        }
        catch (Exception error)
        {
            OwnedProcessRegistry.Log("screenwriter_history_unavailable", SongClipScreenwriter.Kind, detail: error.GetType().Name);
        }
    }

    internal void Revision(Action action, SongClipScriptVersion script, int scene, int before)
    {
        try
        {
            Record(action, saved: script.Scenes.Count, shot: script.CurrentShot(scene), roles: script.BasePlan?.ReferenceRoles,
                revision: script.Scenes[scene - 1].Position, priorRevision: before);
        }
        catch (Exception error) when (IsInvalidSnapshot(error))
        {
            OwnedProcessRegistry.Log("screenwriter_history_unavailable", SongClipScreenwriter.Kind, detail: error.GetType().Name);
        }
    }

    private static bool IsInvalidSnapshot(Exception error) => error is InvalidDataException or JsonException or InvalidOperationException
        or ArgumentException or IndexOutOfRangeException or NullReferenceException or NotSupportedException;

    private static string Text(LocalizationService language, string key, params object[] values)
    {
        var format = language.T("SongClip.PlannerIssue." + key);
        if (values.Length == 0) return format;
        try { return string.Format(format, values); }
        catch (FormatException) { return string.Join(" · ", values); }
    }

    private static void AppendEntry(StringBuilder body, Entry row, LocalizationService language)
    {
        // Keep old rows intact. A visibility audit alone does not establish a rejection.
        if (row.Event == Action.Rejected && row.Field is { } field && row.Scene > 0 && row.Pass > 0)
        {
            var name = JsonNamingPolicy.CamelCase.ConvertName(field.ToString());
            if (row.Phase is > 0) name += $".phase{row.Phase}";
            body.AppendLine(Text(language, "Summary", row.Version, row.Scene, row.Pass, row.Saved, name,
                Text(language, row.Problem.ToString())));
        }
        body.AppendLine(JsonSerializer.Serialize(row, Options));
    }

    internal string Failure(Exception error)
    {
        var issue = error.Data[nameof(SongClipReferenceIssue)] as SongClipReferenceIssue;
        Record(Action.Failed, issue: issue, reason: SongClipPlannerIssue.From(error));
        var language = LocalizationService.ForCurrentInterface();
        var name = SongClipScreenwriterChoice.All.ElementAtOrDefault(model)?.Name ?? "unknown";
        var body = new StringBuilder().AppendLine($"{Text(language, "Writer")} · {name} · {error.GetType().Name}");
        if (SongClipRecovery.SavedPlanCells(error) is int cells)
            body.AppendLine(Text(language, "SavedPlan", cells, cells + 1));
        else if (_whole) body.AppendLine(Text(language, "Saved", _saved, _saved + 1));
        if (issue is not null)
        {
            body.AppendLine(Text(language, "Photos", string.Join(", ", issue.Selected), string.Join(", ", issue.Mentioned),
                string.Join(", ", issue.Performers), string.Join(", ", issue.Available)));
        }
        lock (Gate)
            foreach (var row in _recent) AppendEntry(body, row, language);
        return body.ToString();
    }

    internal static bool Available(SongClipStore store, string project)
    {
        try { return File.Exists(store.Resolve(project, "screenwriter/" + History)) || File.Exists(store.Resolve(project, "screenwriter/script.json")); }
        catch (Exception error) when (SongClipStore.LibraryReadError(error)) { return false; }
    }

    internal static Task ExportAsync(SongClipStore store, string project, string target, CancellationToken token,
        LocalizationService? language = null) =>
        Task.Run(async () =>
        {
            if (SongClipLibraryEntry.Writing(project)) throw new IOException("SongClip.Library.RunningShare");
            var file = store.Resolve(project, "screenwriter/" + History);
            var body = new StringBuilder().AppendLine($"LOPATA {ApplicationBuildVersion.Value} · SongClip screenwriter");
            foreach (var choice in SongClipScreenwriterChoice.All)
                body.AppendLine($"Model {ModelIndex(choice.Id)} = {choice.Name}");
            language ??= LocalizationService.ForCurrentInterface();
            body.AppendLine(Text(language, "Coverage"));
            foreach (var source in new[] { file + ".previous", file })
            {
                if (!File.Exists(source)) continue;
                SafeUpdatePath.RejectLinks(source);
                if (new FileInfo(source).Length > MaxBytes * 2) throw new InvalidDataException();
                foreach (var line in await File.ReadAllLinesAsync(source, token))
                {
                    try
                    {
                        if (JsonSerializer.Deserialize<Entry>(line, Options) is { } row)
                            AppendEntry(body, row, language);
                    }
                    catch (JsonException) { body.AppendLine("[gap]"); }
                }
            }
            // Older projects may have a script even when it no longer matches the current draft.
            var state = store.Resolve(project, "screenwriter/script.json");
            if (File.Exists(state))
            {
                SafeUpdatePath.RejectLinks(state);
                try
                {
                    if (new FileInfo(state).Length > 64L << 20) throw new InvalidDataException();
                    var saved = JsonSerializer.Deserialize<SongClipScreenwriterState>(await File.ReadAllBytesAsync(state, token))
                        ?? throw new InvalidDataException();
                    foreach (var script in saved.Versions)
                    {
                        token.ThrowIfCancellationRequested();
                        body.AppendLine($"Snapshot {Id(script.Id)} model={ModelIndex(script.Model)} saved={script.Scenes.Count} complete={script.Complete}");
                        if (script.Scenes.Count == 0) continue;
                        if (script.BasePlan?.Shots.Length != script.Scenes.Count) { body.AppendLine("[gap]"); continue; }
                        foreach (var shot in script.CurrentPlan().Shots)
                            body.AppendLine(JsonSerializer.Serialize(new { shot.Index, shot.ReferenceIndices, shot.PerformerVisible,
                                Linked = shot.Transition != "fresh", Revision = script.Scenes[shot.Index - 1].Position,
                                Performers = script.BasePlan.ReferenceRoles?.Where(r => r.Kind == "performer").Select(r => r.Index),
                                Mentioned = SongClipSubjectVariants.Markers().Matches(shot.Prompt).Select(SongClipSubjectVariants.SourceIndex),
                                Variants = SongClipSubjectVariants.Sources(shot.Prompt) }));
                    }
                }
                catch (Exception error) when (IsInvalidSnapshot(error) || error is IOException or UnauthorizedAccessException)
                { body.AppendLine("[gap] " + Text(language, "MissingScript")); }
            }
            SafeUpdatePath.RejectLinks(target);
            var temporary = Path.Combine(Path.GetDirectoryName(target)!, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await File.WriteAllTextAsync(temporary, body.ToString(), Encoding.UTF8, token);
                token.ThrowIfCancellationRequested();
                if (SongClipLibraryEntry.Writing(project)) throw new IOException("SongClip.Library.RunningShare");
                File.Move(temporary, target, overwrite: false);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }, token);
}
