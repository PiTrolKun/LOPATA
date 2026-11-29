using System.IO;
using System.Windows;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.LyricVideo;
using Button = System.Windows.Controls.Button;
using ListBox = System.Windows.Controls.ListBox;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;

namespace AIHub;

public partial class MainWindow
{
    private readonly ClipWork _clipWork = new();
    private readonly List<LyricVideoWindow> _clipWindows = [];
    private readonly Dictionary<string, string> _stemClipSources = [];
    private void OpenLyricVideoUtility()
    {
        var chooser = new Window { Owner = this, SizeToContent = SizeToContent.Height };
        MusicWishUi.PrepareWindow(chooser, L("LyricVideo.ChooseFile"), "LyricVideo.ChooseSource", 440);
        chooser.Resources.MergedDictionaries.Add(Resources);
        var panel = new StackPanel { Margin = new(16) };
        var external = false;
        panel.Children.Add(MusicWishUi.Button(L("ExternalSong.AddLopata"), "LyricVideo.ImportSong",
            () => chooser.DialogResult = true));
        panel.Children.Add(MusicWishUi.Button(L("ExternalSong.Add"), "LyricVideo.ImportExternalSong",
            () => { external = true; chooser.DialogResult = true; }));
        chooser.Content = panel;
        var initial = Directory.Exists(_appSettings.MusicOutputFolder) ? _appSettings.MusicOutputFolder : null;
        if (chooser.ShowDialog() != true || ExternalSongImportWindow.Pick(this, L, external, initial) is not { } source) return;
        if (external)
        {
            if (ExternalSongImportWindow.Open(this, source, L) is not { } prepared) return;
            source = prepared.Path;
        }
        OpenLyricVideo(source);
    }
    private async void OpenMusicLyricVideo(MusicWorkspaceControl workspace)
    {
        var tracks = workspace.Tracks.SessionTracks.Where(t => !t.IsExample && File.Exists(t.Path)).ToArray();
        if (tracks.Length == 0) { MessageBox.Show(this, L("LyricVideo.NoTracks"), L("LyricVideo.Title")); return; }
        var chooser = new Window { Owner = this, Title = L("LyricVideo.ChooseTrack"), Width = 620, Height = 410,
            MinWidth = 420, MinHeight = 280, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        MusicWishUi.PrepareWindow(chooser, L("LyricVideo.ChooseTrack"), "Music.Video.ChooseTrack", 620);
        chooser.Height = 410; chooser.MinHeight = 280;
        chooser.Resources.MergedDictionaries.Add(Resources);
        var panel = new DockPanel { Margin = new(18) }; chooser.Content = panel;
        var use = new Button { Content = L("LyricVideo.Continue"), Padding = new(14, 8, 14, 8),
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 12, 0, 0) };
        DockPanel.SetDock(use, Dock.Bottom); panel.Children.Add(use);
        var list = new ListBox { DisplayMemberPath = "Title", ItemsSource = tracks, SelectedIndex = 0 };
        panel.Children.Add(list);
        use.Click += (_, _) => { if (list.SelectedItem is not null) chooser.DialogResult = true; };
        if (chooser.ShowDialog() == true && list.SelectedItem is AIHub.Models.MusicTrack track)
        {
            workspace.Player.Pause();
            try {
                var key = track.JobId + ":" + track.Variant + ":" + Path.GetExtension(track.Path);
                var path = track.Path!;
                var token = ApplicationBackgroundOperations.ExitToken;
                if (_stemClipSources.TryGetValue(key, out var cached) && _clipWindows.Any(w => w.SourcePath == cached))
                    path = cached;
                else if (track.IsLayered)
                    path = _stemClipSources[key] = await MusicStemPlayback.ForClipAsync(track, MusicGenerationJobs.Default, token);
                else if (workspace.Player.ReadLyricsForExportAsync is { } read &&
                    await read(track, token) is { Performance: not null } timing)
                {
                    var portable = await MusicLyricsTimingMetadata.ReadVerifiedAsync(path, token);
                    if (System.Text.Json.JsonSerializer.Serialize(portable) != System.Text.Json.JsonSerializer.Serialize(timing.Portable()))
                    {
                        var directory = ManagedWorkStorage.Current.ScratchRoot("LyricVideoSources");
                        Directory.CreateDirectory(directory);
                        var copy = Path.Combine(directory, Guid.NewGuid().ToString("N") + Path.GetExtension(path));
                        await MusicTrackFiles.CopyWithTimingAsync(path, copy, timing, token);
                        path = _stemClipSources[key] = copy;
                    }
                }
                OpenLyricVideo(path, !string.Equals(path, track.Path, StringComparison.OrdinalIgnoreCase));
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException) {
                MessageBox.Show(this, L("Music.Audio.FileError") + " " + error.Message, L("LyricVideo.Title"));
            }
        }
    }
    private void OpenLyricVideo(string path, bool ownsSource = false)
    {
        path = Path.GetFullPath(path);
        var previous = _clipWindows.FirstOrDefault(w => w.SourcePath.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (previous is not null) { previous.Show(); previous.Activate(); return; }
        var window = new LyricVideoWindow(path, _clipWork, L, _localizationService.CurrentLanguageCode) { Owner = this };
        window.Resources.MergedDictionaries.Add(Resources);
        window.ViewFileRequested += result => _fileViewerService.Open(this, result, _appSettings.FileViewer, _isDarkTheme, _localizationService);
        window.Closed += (_, _) => {
            _clipWindows.Remove(window);
            foreach (var key in _stemClipSources.Where(p => p.Value == path).Select(p => p.Key).ToArray()) _stemClipSources.Remove(key);
            // A pending clip still references its owned source for durable recovery.
            if (ownsSource && _backgroundOperations?.HasPending != true) {
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        };
        _clipWindows.Add(window); window.Show();
    }
    private void RegisterLyricVideoBackgroundOperation()
    {
        _backgroundOperations!.Register(ClipWork.Kind, async (state, token) => await _clipWork.ResumeAsync(state, token));
    }
}
