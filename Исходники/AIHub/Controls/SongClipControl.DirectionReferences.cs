using System.IO;
using System.Windows;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private Button? _directionEdit;
    private DockPanel? _legacyType;
    private string DirRefText(string key) => _l(SongClipDirectionReferenceWindow.Prefix + key);

    private string ReferenceLabel(SongClipReference reference)
    {
        if (reference.Direction is not { } card) return ReferenceKindName(reference.Kind);
        var name = string.IsNullOrWhiteSpace(card.Name) ? DirRefText("Category." + card.Category) : card.Name;
        return name + " · " + DirRefText(SongClipDirectionReference.Active(reference) is null ? "Unseen" : "Analyzed");
    }

    private async Task<bool> ImportDirectionFileAsync(string path, CancellationToken token)
    {
        var existing = SongClipReferences.For(_project).FirstOrDefault(r =>
            string.Equals(_store.Resolve(_project.Id, r.File), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
        return await ShowDirectionReferenceAsync(existing ?? new("", "performer", ""), path, existing is not null, token);
    }

    private async Task ImportDirectionCharacterAsync(SongClipReference[] references)
    {
        var existing = SongClipReferences.For(_project);
        foreach (var addition in references.Skip(existing.Length))
        {
            var actor = SongClipReferences.For(_project).FirstOrDefault(r => r.CharacterId == addition.CharacterId);
            var source = actor?.Direction is { } card
                ? addition with { Direction = card with { Reading = null, Notes = "", Layout = "single", GroupPart = null,
                    CastReview = null, Views = 1, Subjects = 1 } }
                : addition;
            if (!await ShowDirectionReferenceAsync(source, _store.Resolve(_project.Id, addition.File),
                    editing: false, ApplicationBackgroundOperations.ExitToken)) break;
        }
    }

    private async Task EditDirectionReferenceAsync()
    {
        if (_busy || OwnOperation || !IsNewDirection || _generationAttempt is not null || !Checkpoint()
            || SongClipReferences.For(_project).ElementAtOrDefault(_referenceIndex) is not { } current) return;
        _busy = true; SetInputs(false); RefreshActions();
        try
        {
            await ShowDirectionReferenceAsync(current, _store.Resolve(_project.Id, current.File), editing: true,
                ApplicationBackgroundOperations.ExitToken);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _status.Text = FormatEngineProgress(error.Message); }
        finally { _busy = false; SetInputs(true); LoadFields(); }
    }

    private async Task<bool> ShowDirectionReferenceAsync(SongClipReference source, string path, bool editing, CancellationToken token)
    {
        var project = _project;
        var owner = Window.GetWindow(this);
        if (editing && source.Direction is null)
            source = SongClipDirectionMigration.Cards(SongClipReferences.For(project)).First(item => item.File == source.File);
        // A multi-select import can reach its next card while the previous
        // inspection has completed in the tray. Keep the remaining selection.
        if (!CanReviewDirectionVision(owner)) await WaitForDirectionWindowAsync(owner, token);
        if (source.Direction?.Reading is not null && !SongClipDirectionReference.IsCurrent(source, path))
        {
            source = source with { Direction = source.Direction with { Reading = null } };
            System.Windows.MessageBox.Show(owner, DirRefText("SourceChanged"), DirRefText("Title"));
        }
        while (true)
        {
            var form = new SongClipDirectionReferenceWindow(owner, _l, path, source, SongClipReferences.For(project), editing);
            if (source.Direction?.Reading is not null)
                form.ContentRendered += (_, _) => AcknowledgeDirectionVision(project.Id, source);
            if (BackgroundUserDecision.ShowDialog(form, this, token) != true) return editing;
            var saved = form.Saved;
            if (saved.File.Length == 0) saved = saved with { File = await _store.ImportAsync(project.Id, path, token) };
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(project, _project) || !IsNewDirection) return false;
            SaveDirectionReference(saved);
            if (!form.Analyze) return true;
            var result = await InspectDirectionReferenceAsync(owner, saved, token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(project, _project) || !IsNewDirection) return false;
            if (!CanReviewDirectionVision(owner)) return true;
            if (result is null) return true;
            source = result;
            // Show the actual result for review; cancelling only abandons subsequent edits.
            editing = true;
        }
    }

    private void SaveDirectionReference(SongClipReference saved)
    {
        var references = SongClipReferences.For(_project).ToList();
        var index = references.FindIndex(r => r.File == saved.File);
        if (index < 0) { index = references.Count; references.Add(saved); }
        else references[index] = saved;
        SongClipDirectionReference.SaveEvidence(_store, _project.Id, saved);
        SaveReferences(references.ToArray(), index);
        RefreshReference();
    }

    // Before freezing a new attempt, an edited external image invalidates only visual observations.
    // The user's description, constraints, corrections and identity stay intact.
    private bool VerifyDirectionReferences()
    {
        var references = SongClipReferences.For(_project).ToArray();
        var updated = false;
        try
        {
            for (var i = 0; i < references.Length; i++)
            {
                var current = references[i];
                SongClipDirectionReference.Validate(current);
                if (current.Direction!.Reading is null ||
                    SongClipDirectionReference.IsCurrent(current, _store.Resolve(_project.Id, current.File))) continue;
                references[i] = current with { Direction = current.Direction with { Reading = null } };
                SongClipDirectionReference.SaveEvidence(_store, _project.Id, references[i]);
                updated = true;
            }
            if (updated)
            {
                SaveReferences(references, _referenceIndex);
                RefreshReference();
                AppendDirectionWarning(DirRefText("SourceChanged"));
            }
            return true;
        }
        catch (Exception ex) { _status.Text = FormatEngineProgress(ex.Message); return false; }
    }

    private void AppendDirectionWarning(string message)
    {
        _status.Text = message;
        _log.AppendText(message + Environment.NewLine);
    }

    private async Task<SongClipReference?> InspectDirectionReferenceAsync(Window owner, SongClipReference reference,
        CancellationToken token)
    {
        if (DirectionVisionState is not null) { _status.Text = _l("SongClip.OtherOperation"); return null; }
        if (ApplicationBackgroundOperations.Current is { BlocksNewWork: true } controller)
        {
            controller.ReportBlocked();
            return null;
        }
        if (string.IsNullOrWhiteSpace(_root)) throw new InvalidDataException("SongClip.PlannerModelMissing");
        var cards = SongClipDirectionReference.VisionCards(_root);
        var library = new ManagedModelLibraryStore();
        foreach (var card in cards) library.Upsert(card);
        if (SongClipAutomaticPreparation.NeedsDownload(cards) &&
            new SongClipDownloadWindow(owner, _l, _root, _connections, autoDownload: true,
                requestedCards: cards, store: library).ShowDialog() != true) return null;
        var russian = Language.IetfLanguageTag.StartsWith("ru", StringComparison.OrdinalIgnoreCase);
        var state = await SongClipReferenceVisionJob.StartAsync(_store, _project.Id, reference,
            russian, DirRefText("VisionJob"), token);
        return await RunDirectionVisionAsync(state, library, token);
    }
}
