using System.IO;
using System.Security.Cryptography;
using System.Windows;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private async Task ReviewSelectedCastAsync()
    {
        if (_busy || _openingScreenwriter || OwnOperation || !IsNewDirection || _generationAttempt is not null ||
            !Checkpoint() || !SongClipCast.CanReview(SongClipReferences.For(_project), _referenceIndex)) return;
        try { await ReviewCastAsync(_referenceIndex); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _status.Text = FormatEngineFailure(ex); }
    }

    private async Task<bool> ReviewCastAsync(int? only = null)
    {
        var source = _project;
        var original = SongClipReferences.For(source);
        if (original.Length == 0) return true;
        // A paused render is bound to the exact previous set of cards.
        if (only is null && !_openingScreenwriter && source.PendingAttemptId.Length > 0 &&
            SelectStartAttempt().Id == source.PendingAttemptId) return true;
        var cards = original.ToArray();
        var token = ApplicationBackgroundOperations.ExitToken;
        var hashes = new Dictionary<int, string>();
        string PathOf(int index) => _store.Resolve(source.Id, cards[index].File);
        string HashOf(int index)
        {
            if (hashes.TryGetValue(index, out var saved)) return saved;
            using var stream = File.OpenRead(PathOf(index));
            return hashes[index] = Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        bool IsCurrent() => ReferenceEquals(_project, source) && IsNewDirection &&
            SongClipReferences.Same(original, SongClipReferences.For(_project));
        var script = File.Exists(_store.Resolve(source.Id, "screenwriter/script.json"));
        var fork = script || source.PendingAttemptId.Length > 0 || source.Results.Count > 0 || source.LastRun is not null;
        var selected = -1;
        for (int i = 0; i < cards.Length; ++i)
        {
            if (only.HasValue && only != i) continue;
            var problem = SongClipCast.Inspect(cards, i, HashOf, manual: only.HasValue);
            if (problem is null) continue;
            _referenceIndex = i;
            RefreshReference();
            if (Window.GetWindow(this) is not { IsVisible: true } owner) return false;
            var review = new SongClipCastWindow(owner, _l, cards, problem, PathOf, HashOf, fork,
                script && _openingScreenwriter);
            if (BackgroundUserDecision.ShowDialog(review, this, token) != true || !IsCurrent()) return false;
            if (review.OpenSaved) return true;
            if (review.Result is not { } result) return false;
            selected = i;
            cards[i] = result;
        }
        if (selected < 0 || SongClipReferences.Same(original, cards)) return true;
        if (fork)
        {
            var wasBusy = _busy;
            _busy = true;
            SetInputs(false);
            RefreshActions();
            try
            {
                var name = string.Format(_l("SongClip.Cast.CopyName"), source.Name);
                var copy = await new SongClipProjectArchive(_store).CopyCastAsync(source, cards, name, token);
                if (!IsCurrent()) return false;
                _project = copy;
                _referenceIndex = selected;
                LoadFields();
            }
            finally
            {
                _busy = wasBusy;
                SetInputs(!wasBusy);
                if (_openingScreenwriter) AllowProjectChanges(false);
                RefreshActions();
            }
        }
        else
        {
            foreach (var item in cards.Where((r, i) => r != original[i]))
                SongClipDirectionReference.SaveEvidence(_store, source.Id, item);
            SaveReferences(cards, selected);
            RefreshReference();
        }
        return true;
    }
}
