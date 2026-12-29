using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    // One playlist per selection. Only generated parts are owned. The original stays in the project.
    private sealed class PreviewParts(bool expanded) : IDisposable
    {
        private readonly List<Uri> _files = [];
        private readonly List<SongClipIntro.Preview> _owned = [];
        private int _index;
        internal bool Expanded = expanded;
        internal MediaElement? Waiting;
        internal Uri? Current => _index < _files.Count ? _files[_index] : null;
        internal void Add(Uri original) => _files.Add(original);
        internal void Add(SongClipIntro.Preview part)
        {
            _owned.Add(part);
            _files.Add(new Uri(part.File));
        }

        internal bool Advance()
        {
            if (_index + 1 >= _files.Count) return false;
            _index++;
            return true;
        }

        internal void Rewind()
        {
            Waiting = null;
            _index = 0;
        }

        public void Dispose()
        {
            foreach (var file in _owned) file.Dispose();
            _owned.Clear();
            _files.Clear();
            Waiting = null;
        }
    }

    private async Task PrepareIntroPreviewAsync(bool expanded = false)
    {
        if (_busy || !IsVisible || !_introRequested || IncludeIntro && _project.Song.Length == 0) return;
        if (_introPreparation != null)
        {
            if (expanded && _previewParts != null) _previewParts.Expanded = true;
            return;
        }

        var project = _project;
        var parts = _previewParts = new PreviewParts(expanded);
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        var token = preparation.Token;
        _introPreparation = preparation;
        _status.Text = _preparingArtwork = _l("SongClip.Intro.Preparing");
        bool Active() => ReferenceEquals(_previewParts, parts) && ReferenceEquals(_introPreparation, preparation)
            && !token.IsCancellationRequested && ReferenceEquals(_project, project) && !_busy && IsVisible;
        var progress = new Progress<SongClipIntro.ExportProgress>(update =>
        {
            if (!Active()) return;
            _status.Text = _preparingArtwork = update.Fraction is { } fraction
                ? string.Format(_l(update.Stage), fraction) : _l(update.Stage);
        });
        bool Accept(SongClipIntro.Preview part)
        {
            if (!Active()) { part.Dispose(); return false; }
            parts.Add(part);
            return true;
        }
        void Start()
        {
            if (parts.Expanded) OpenExpandedPreview();
            else PlayPreview(parts.Current!);
        }
        try
        {
            var song = project.Song.Length == 0 ? "" : _store.Resolve(project.Id, project.Song);
            var size = OutputSize;
            var original = _selectedPreviewSource;
            var id = SelectedResult()?.Id;
            var options = project.Credits ?? new();
            bool credits = ArtworkRequired || options.Enabled;
            if (IncludeIntro)
            {
                string title = IntroSongTitle(project, song);
                var opening = original == null && !project.IntroAge18
                    ? await SongClipIntro.PreviewAsync(song, title, size.Width, size.Height, token)
                    : await SongClipIntro.PreviewPartAsync(new(true, project.IntroAge18, new([])),
                        song, title, size.Width, size.Height, token, original?.LocalPath, progress);
                if (!Accept(opening)) return;
            }
            if (original != null) parts.Add(original);
            bool started = parts.Current != null;
            if (started) Start();
            if (!credits) return;

            // Playback has already started whenever a title or a finished clip is available.
            var metadata = await ReadCreditsAsync(project, song, original?.LocalPath, options, id, token);
            if (!Active()) return;
            var plan = CreditPlan.Create(metadata.Text.Apply(options, id), options.SpeedPercent);
            if (plan.Frames == 0)
            {
                _status.Text = _l("SongClip.Credits.Empty");
                return;
            }
            var ending = await SongClipIntro.PreviewPartAsync(new(false, false, plan),
                "", "", size.Width, size.Height, token, original?.LocalPath, progress);
            if (!Accept(ending)) return;
            if (!started) Start();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (Active()) _status.Text = IntroError("SongClip.Intro.PreviewFailed", error);
        }
        finally
        {
            if (ReferenceEquals(_introPreparation, preparation))
            {
                bool active = Active();
                _introPreparation = null;
                ClearIntroPreparingStatus();
                if (!active || parts.Current == null) ReleaseWorkspacePreview();
                else if (parts.Waiting is { } media) AdvancePreview(media);
            }
        }
    }

    private void OnPreviewMediaFailed(MediaElement media)
    {
        if (_previewParts == null || media.Source == null || media.Source != PreviewSource ||
            media != _preview && media != _expandedPreviewMedia) return;
        ReleaseWorkspacePreview();
        _status.Text = _l("SongClip.Intro.PlaybackFailed");
    }
}
