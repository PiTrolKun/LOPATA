using System.IO;
using System.Windows;
using AIHub.Controls.OfficeReader;
using AIHub.Controls.VideoEditor;
using AIHub.Services;
using AIHub.Services.OfficeReader;
using AIHub.Services.VideoEditor;

namespace AIHub.Controls.OfficeTextEditor;

internal sealed partial class OfficeTextEditorView
{
    private ReaderSpeechSession? _speechSession;
    private ReaderSpeechPlayerWindow? _speechPlayer;
    private CancellationTokenSource? _speechCancellation;
    private Task _speechTask = Task.CompletedTask;
    private bool _speaking;
    private Task SpeakAsync()
    {
        if (_speaking) { _speechCancellation?.Cancel(); return _speechTask; }
        if (_speechSession is { } session && EditorSpeechResume.Offer(session, _speechButton, _l,
            (saved, token) => SpeakCoreAsync(saved, token), work => _speechTask = work, Failure)) return Task.CompletedTask;
        return _speechTask = SpeakCoreAsync();
    }
    private async Task SpeakCoreAsync(ReaderSpeechRequest? saved = null, CancellationToken restoration = default)
    {
        if (!_ready || _closed) return;
        string S(string key) => _l("Reader.Speech." + key);
        _speaking = true; _speechButton.Content = "■";
        try
        {
            var voice = saved?.Voice ?? new ReaderAiSettingsStore().Load().Speech.Choice();
            var journal = CreateAiJournal(T("AiSpeechReason") + " · " + VideoNarratorCatalog.Get(voice.Id).Name);
            string? text = saved?.Text;
            if (saved is null)
            {
                var selected = await RunAsync(new { action = "text", selection = true });
                var selectedText = selected?.GetString();
                var selection = string.IsNullOrWhiteSpace(selectedText) ? null : new ReaderSpeechRange(0, 1);
                var prompt = new ReaderSpeechPrompt(_owner, _l, _pages, selection, voice);
                if (prompt.ShowDialog() != true || prompt.Range is not { } range || _closed) return;
                text = ReferenceEquals(range, selection) ? selectedText : (await RunAsync(new { action = "pageText", first = range.FirstPage, count = range.Count }))?.GetString();
                if (string.IsNullOrWhiteSpace(text)) { _status.Text = S("NoText"); return; }
            }
            var session = _speechSession ??= new();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(session.Token, _lifetime.Token, restoration); _speechCancellation = cancel;
            if (saved is null)
            using (ApplicationBackgroundOperations.Current?.BeginAuxiliary(cancel))
            {
                await ApplicationBackgroundOperations.RetireModelsAsync();
                if (!PrepareSpeech(voice, cancel.Token)) return;
            }
            var request = saved ?? new ReaderSpeechRequest(Guid.NewGuid().ToString("N"), text!, voice, S("Task"));
            var progress = new Progress<(int Done, int Total)>(p => { if (!_closed) _status.Text = string.Format(S("Progress"), p.Done, p.Total); });
            var result = await new ReaderSpeechWork(session).GenerateAsync(request, progress, cancel.Token,
                journal: journal);
            cancel.Token.ThrowIfCancellationRequested();
            if (_speechPlayer is { } old) { old.Close(); await old.PendingSave; }
            _speechPlayer = new ReaderSpeechPlayerWindow(_owner, _l, result, TargetPath ?? SourcePath ?? T("NewDocument")); _speechPlayer.Show();
            ApplicationBackgroundOperations.Current?.Acknowledge(request.Id); _status.Text = S("Ready");
        }
        catch (OperationCanceledException) { if (!_closed) _status.Text = S("Cancelled"); }
        catch (Exception error) { Failure(error); }
        finally { _speaking = false; _speechCancellation = null; _speechButton.Content = "🔊"; }
    }
    private bool PrepareSpeech(VideoNarratorChoice voice, CancellationToken token)
    {
        var library = new ManagedModelLibraryStore();
        var root = library.Load(VideoNarratorCatalog.ArtifactId(voice.Id))?.ModelsRoot;
        if (string.IsNullOrWhiteSpace(root)) root = new StorageSettingsStore().LoadOrCreate().Models.Locations.Select(p => p.Path).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
        if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Reader.Speech.StorageRequired");
        using var preparation = new VideoModelPreparation(library);
        preparation.ParallelConnections = new AppSettingsStore().LoadOrCreate().ModelDownloads.MaximumParallelConnections;
        return new VideoPreparationWindow(_owner, _l, VideoNarratorCatalog.Get(voice.Id).Name,
            (download, progress, ct) => preparation.PrepareAsync(root, new("speech", [voice.Id]), download, progress, ct), token).ShowDialog() == true;
    }
    private async Task CloseSpeechAsync()
    {
        _speechCancellation?.Cancel(); _speechSession?.Cancel();
        if (_speechPlayer is { } player) { player.Close(); await player.PendingSave; _speechPlayer = null; }
        await _speechTask; EditorSpeechResume.Forget(_speechSession); _speechSession?.Dispose(); _speechSession = null;
    }
}
