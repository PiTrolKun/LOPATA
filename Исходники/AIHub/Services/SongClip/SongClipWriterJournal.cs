using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lopata.Updates;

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
    private enum Problem { None, MissingPerformer, HiddenPerformer, UnlinkedPicture, UnknownPicture, InvalidPortrayal, InvalidPlan, UseFreshCut, IncompleteJson, UnresolvedVisibility }
    private enum Cut { None, Visibility, Pictures, Portrayal, Capacity, PreviousRevision, FirstShot }
    private sealed record Entry(long Number, DateTimeOffset Time, Guid Operation, Guid Run, Guid Version,
        int Model, bool Reasoning, Action Event, int Saved, int Scene, int Count, int Pass, int Revision, int PriorRevision,
        int[]? Selected, int[]? Mentioned, int[]? Variants, bool? PerformerVisible, int[]? Performers,
        int[]? Available, Problem Problem, Cut Cut, bool? Linked, int? Marker = null, int? Variant = null,
        int? Phase = null, Review? Correction = null);
    private static readonly JsonSerializerOptions Options = new()
    {
        Converters = { new JsonStringEnumConverter() }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private static readonly object Gate = new();
    private const int MaxBytes = 4 * 1024 * 1024;
    private const string History = "writer-events.jsonl";
    private readonly Guid _run = Guid.NewGuid();
    private int _saved;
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

    internal void Record(Action action, int scene = 0, int count = 0, int pass = 0, int? saved = null,
        SongClipMontageShot? shot = null, SongClipReferenceRole[]? roles = null, int revision = -1,
        int priorRevision = -1, SongClipReferenceIssue? issue = null, SongClipMontageShot? prior = null,
        int? phase = null, Review? correction = null, bool incomplete = false)
    {
        try
        {
            lock (Gate)
            {
                if (saved.HasValue) _saved = saved.Value;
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
                    Enum.TryParse<Problem>(issue?.Key, out var problem) ? problem
                        : incomplete ? Problem.IncompleteJson
                        : action is Action.Rejected or Action.Retry ? Problem.InvalidPlan : Problem.None,
                    cut, (issue?.Transition ?? shot?.Transition) switch { "fresh" => false, "match" or "continue" => true, _ => null },
                    marker?.Success == true ? SongClipSubjectVariants.SourceIndex(marker) : null,
                    marker?.Groups[2].Success == true && int.TryParse(marker.Groups[2].Value.AsSpan(1), out var variant) ? variant : null, phase, correction);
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

    internal string Failure(Exception error)
    {
        var issue = error.Data[nameof(SongClipReferenceIssue)] as SongClipReferenceIssue;
        Record(Action.Failed, issue: issue);
        var name = SongClipScreenwriterChoice.All.ElementAtOrDefault(model)?.Name ?? "unknown";
        var body = new StringBuilder().AppendLine($"Сценарист · {name} · {error.GetType().Name}");
        if (SongClipRecovery.SavedPlanCells(error) is int cells)
            body.AppendLine($"Сохранено отрезков режиссёрского плана — {cells}. Продолжение с отрезка {cells + 1}.");
        else if (_whole) body.AppendLine($"Сохранено сцен — {_saved}. Продолжение со сцены {_saved + 1}.");
        if (issue is not null)
        {
            var problem = Enum.TryParse<Problem>(issue.Key, out var key) ? key : Problem.InvalidPlan;
            body.AppendLine($"Сцена {issue.Scene}. Проверка {problem}. Фото [{string.Join(", ", issue.Selected)}]. Метки [{string.Join(", ", issue.Mentioned)}].");
            body.AppendLine(problem switch
            {
                Problem.MissingPerformer => "Исполнитель в кадре, но его фото не выбрано. Фото исполнителей — " + string.Join(", ", issue.Performers),
                Problem.HiddenPerformer => "Исполнитель за кадром, выбраны его фото № " + string.Join(", ", issue.Selected.Intersect(issue.Performers)),
                Problem.UnresolvedVisibility => "Не удалось согласовать видимость и привязки для фото № " + string.Join(", ", issue.Mentioned),
                Problem.UnlinkedPicture => "Для меток не выбраны фото № " + string.Join(", ", issue.Mentioned.Except(issue.Selected)),
                Problem.UnknownPicture => "Номер фото вне списка. Доступны номера " + string.Join(", ", issue.Available),
                Problem.InvalidPortrayal => "Неверная метка образа. Нужен вариант .1 для фото исполнителя из списка " + string.Join(", ", issue.Performers),
                _ => "Привязки не прошли проверку."
            });
        }
        lock (Gate)
            foreach (var row in _recent) body.AppendLine(JsonSerializer.Serialize(row, Options));
        return body.ToString();
    }

    internal static bool Available(SongClipStore store, string project)
    {
        try { return File.Exists(store.Resolve(project, "screenwriter/" + History)) || File.Exists(store.Resolve(project, "screenwriter/script.json")); }
        catch (Exception error) when (SongClipStore.LibraryReadError(error)) { return false; }
    }

    internal static Task ExportAsync(SongClipStore store, string project, string target, CancellationToken token) =>
        Task.Run(async () =>
        {
            if (SongClipLibraryEntry.Writing(project)) throw new IOException("SongClip.Library.RunningShare");
            var file = store.Resolve(project, "screenwriter/" + History);
            var body = new StringBuilder().AppendLine($"LOPATA {ApplicationBuildVersion.Value} · SongClip screenwriter");
            foreach (var choice in SongClipScreenwriterChoice.All)
                body.AppendLine($"Model {ModelIndex(choice.Id)} = {choice.Name}");
            body.AppendLine("История охватывает только записанные события. События до обновления могут отсутствовать.");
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
                            body.AppendLine(JsonSerializer.Serialize(row, Options));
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
                { body.AppendLine("[gap] Не удалось прочитать сохранённый сценарий."); }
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
