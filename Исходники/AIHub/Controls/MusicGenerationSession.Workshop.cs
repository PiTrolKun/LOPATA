using System.IO;
using System.Windows;
using AIHub.Models;
using AIHub.Services;
using MessageBox = System.Windows.MessageBox;

namespace AIHub.Controls;

public sealed partial class MusicGenerationSession
{
    private bool _openingWorkshop;

    private void WorkshopCopyAdded(string jobId, int variant, MusicTrack copy)
    {
        if (_disposed) return;
        var source = _view.Tracks.SessionTracks.FirstOrDefault(x => x.JobId == jobId && x.Variant == variant);
        if (source is not null) _view.Tracks.AddCopy(source, copy);
    }

    private async void OpenWorkshop(MusicTrack track)
    {
        if (_openingWorkshop || _disposed || track.IsExample || Window.GetWindow(_view) is not MainWindow owner) return;
        if (_working || _starting) { _view.Status.AppendLog(_l("Music.Generation.OtherOperation")); return; }
        _openingWorkshop = true;
        try {
            var position = _view.Player.CurrentTrack is { } playing && (playing.Path == track.Path ||
                track.JobId is not null && playing.JobId == track.JobId && playing.Variant == track.Variant)
                ? _view.Player.PlaybackPosition.TotalSeconds : 0;
            SoundWorkshopSource source;
            if (track.JobId is { } id) {
                try {
                    var job = _jobs.Load(id);
                    if ((uint)track.Variant >= (uint)job.Variants.Length ||
                        !string.Equals(job.Variants[track.Variant].ResultPath, track.Path, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Music.Workshop.MissingHistory");
                    source = await MusicWorkshopBridge.SourceAsync(_jobs, job, track.Variant, position, ApplicationBackgroundOperations.ExitToken);
                }
                catch (Exception ex) when (!track.IsLayered && File.Exists(track.Path)
                    && ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException) {
                    // A standalone audio file is still editable when its old job can no longer be loaded.
                    source = Standalone();
                }
            }
            else source = Standalone();
            if (_disposed || !_view.IsVisible) return;
            _view.Player.Pause();
            owner.OpenSoundWorkshop(source);

            SoundWorkshopSource Standalone() => new(Guid.NewGuid().ToString("N"), track.Title, track.Path!,
                PositionSeconds: position, CreatedAt: track.CreatedAt);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) {
            _view.Status.AppendLog(error.Message);
            MessageBox.Show(owner, _l("Music.Workshop.MissingPair"), _l("Music.Workshop.Open"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _openingWorkshop = false; }
    }

    private async void RepeatLayers(MusicTrack track)
    {
        if (_disposed || track.JobId is not { } id || Window.GetWindow(_view) is not MainWindow owner) return;
        if (_working || _starting || _openingWorkshop || _controller?.IsRunning == true || _controller?.BlocksNewWork == true) {
            _view.Status.AppendLog(_l("Music.Generation.OtherOperation"));
            return;
        }
        var reason = "Music.Workshop.MissingHistory";
        var openInstead = false;
        MusicGenerationJob? submitted = null;
        try {
            _starting = true;
            RefreshButtons();
            var token = ApplicationBackgroundOperations.ExitToken;
            var original = MusicWorkshopRepeat.ReadSource(_jobs, id, track.Variant);
            if (!string.Equals(track.Path, original.Variants[track.Variant].ResultPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(reason);
            _view.Status.AppendLog(_l("Music.Preparation.Checking"));
            reason = "Music.Workshop.ModelMissing";
            using (var preparation = new MusicPreparationService { Variation = original.Variation }) {
                var cards = await preparation.CheckAsync(original.ModelsRoot, null, token);
                if (cards.Count == 0 || cards.Any(x => x.Status != ManagedModelStatuses.Installed))
                    throw new InvalidDataException(reason);
            }
            reason = "Music.Workshop.InputMissing";
            await MusicWorkshopRepeat.VerifyInputsAsync(_jobs, original, track.Variant, token);
            if (_disposed || !_view.IsVisible || !MusicOutputFolderPrompt.EnsureSelected(_view.Tracks, _l)) return;
            if (!await MusicStemsPreparationWindow.EnsureAsync(_view, _l, token) ||
                !await MusicAudioTaskPreparationWindow.EnsureAsync(_view, original.AudioTask, original.Variation, _l, token, original.ModelsRoot)) return;
            await MusicAudioRuntime.Default.PrepareAsync(token);
            if (_disposed || !_view.IsVisible || _controller?.BlocksNewWork == true) return;
            reason = "Music.Workshop.Failed";
            var repeat = await MusicWorkshopRepeat.CreateAsync(_jobs, original, track.Variant, _view.Tracks.OutputFolder, token);
            submitted = _view.Projects.RecordResing(repeat, original.Id);
            _starting = false;
            await RunAsync(submitted.Id);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) {
            if (submitted is not null) Outcome(submitted, MusicProjectOutcome.Failed, error.Message);
            if (error.Message.StartsWith("Music.Workshop.", StringComparison.Ordinal)) reason = error.Message;
            _view.Status.AppendLog(_l(reason) + " " + error.Message);
            if (!_disposed && _view.IsVisible) {
                var available = File.Exists(track.Path) && (!track.IsLayered || File.Exists(track.MusicPath));
                var question = available ? "\n\n" + _l(track.IsLayered ? "Music.Workshop.OpenPair" : "Music.Workshop.OfferSplit") : "";
                openInstead = MessageBox.Show(owner, _l(reason) + question, _l("Music.Workshop.Repeat"),
                    available ? MessageBoxButton.YesNo : MessageBoxButton.OK, MessageBoxImage.Warning) == MessageBoxResult.Yes;
            }
        }
        finally { _starting = false; if (!_disposed) RefreshButtons(); }
        if (openInstead) OpenWorkshop(track);
    }

    private async Task RegisterWorkshopAsync(string id)
    {
        try {
            await MusicWorkshopBridge.RegisterAsync(_jobs, id, SoundWorkshopStore.Register);
            _view.Status.AppendLog(_l("Music.Workshop.Registered"));
        }
        catch (Exception error) {
            // Audio delivery is already complete and must never be treated as a failed generation.
            _view.Status.AppendLog(_l("Music.Workshop.Pending") + " " + error.Message);
            if (!_disposed && _view.IsVisible && Window.GetWindow(_view) is { } owner)
                MessageBox.Show(owner, _l("Music.Workshop.Pending"), _l("Music.Workshop.Repeat"),
                    MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
