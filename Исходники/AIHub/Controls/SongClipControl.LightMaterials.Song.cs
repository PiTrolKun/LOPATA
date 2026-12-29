using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;
using W = System.Windows.Controls;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private BitmapImage? _materialCover;
    private VideoWaveform? _materialWave;
    private Task<VideoWaveform>? _materialWaveRead;
    private Task? _songFacts;
    private int _materialStream;
    private string SongFile => _store.Resolve(_project.Id, _project.Song);

    private void ResetLightAudio()
    {
        _songFacts = null;
        _materialCover = null;
        _materialWave = null;
        _materialWaveRead = null;
        _materialStream = 0;
    }

    private static BitmapImage MaterialBitmap(Stream stream, int width = 480)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = width;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private Task ReadLightAudioAsync() => _songFacts ??= ReadFactsAsync(_project, Mat);
    private async Task ReadFactsAsync(SongClipProject project, LightProMaterials materials)
    {
        var token = ApplicationBackgroundOperations.ExitToken;
        try
        {
            var path = _store.Resolve(project.Id, project.Song);
            await MusicAudioRuntime.Default.PrepareAsync(token);
            var info = await AudioConversionMetadata.ReadAsync(MusicAudioRuntime.Default, path, token);
            if (project != _project || _project.LightPro?.Materials != materials) return;
            if (info.Duration > 0 && double.IsFinite(info.Duration)) materials.Duration = info.Duration;
            materials.Title = info.Tags.GetValueOrDefault("title") ?? "";
            materials.Artist = info.Tags.GetValueOrDefault("artist") ?? "";
            _materialStream = info.Probe.GetProperty("streams").EnumerateArray()
                .First(s => s.GetProperty("codec_type").GetString() == "audio").GetProperty("index").GetInt32();
            if (materials.CueEnds.Count == 0 && !string.IsNullOrEmpty(project.Timings) &&
                info.Tags.ContainsKey(MusicLyricsTimingMetadata.JsonTag) &&
                await SongClipSourceMetadata.TryReadVerifiedAsync(path, token) is { } timing &&
                MusicLyricsTimingMetadata.Lrc(timing).ReplaceLineEndings() == project.Timings.ReplaceLineEndings())
            {
                foreach (var line in SongClipSourceMetadata.ConfirmedLines(timing))
                    if (line.StartSeconds is { } start && line.EndSeconds is { } end)
                    {
                        long key = (long)Math.Round(start * 100, MidpointRounding.AwayFromZero);
                        materials.CueEnds[key] = Math.Max(end, materials.CueEnds.GetValueOrDefault(key));
                    }
            }
            if (_project != project || _project.LightPro?.Materials != materials) return;
            if (info.Covers.FirstOrDefault() is { } cover)
            {
                using var buffer = new MemoryStream(cover.Data, writable: false);
                _materialCover = MaterialBitmap(buffer);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            OwnedProcessRegistry.Log("lightpro_song_metadata_unavailable", "SongClip", detail: e.GetType().Name);
        }
    }

    private async Task ChooseLightSongAsync(bool external, string? dropped = null)
    {
        if (_materialImport || _busy || Window.GetWindow(this) is not { } owner) return;
        _materialImport = true;
        try
        {
            var source = dropped ?? ExternalSongImportWindow.Pick(owner, _l, external);
            if (source is null) return;
            if (_project.Song.Length > 0 && !MaterialDialog(MT("ChangeSong"),
                MS(LightText(MT("ChangeSongHint")), LightText(VoiceReview(), 14)))) return;
            if (!Checkpoint()) return;
            var original = external ? source : null;
            if (external)
            {
                if (ExternalSongImportWindow.Open(owner, source, _l) is not { } prepared) return;
                source = prepared.Path;
            }
            LightNotice(MT("LoadingSong"));
            // The common importer mutates the first draft before probing its metadata.
            // Stage a copy so a failed read cannot leave a broken track in the active wizard.
            var staged = JsonSerializer.Deserialize<SongClipProject>(JsonSerializer.SerializeToUtf8Bytes(_project))!;
            if (_project.Song.Length > 0) LightStopWork();
            await ImportPreparedSongAsync(staged, source, original);
            var imported = _project;
            imported.LightPro ??= new();
            EnsureMaterialOwner();
            LoadFields();
            await ReadLightAudioAsync();
            if (_project != imported || _lightHost == null) return;
            if (Mat.Spans.Count == 0) Mat.Lines(_project.Timings, suggest: true);
            LightSongChanged();
            Checkpoint();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { LightNotice(FormatEngineProgress(error.Message)); }
        finally { _materialImport = false; }
    }

    private UIElement MaterialSongPage()
    {
        bool ready = _project.Song.Length > 0;
        W.Button Source(string key, string symbol, Action action)
        {
            var button = MB(key, action);
            if (!ready)
            {
                button.HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch;
                button.Padding = new(18, 14, 18, 14);
                button.SetResourceReference(W.Control.BackgroundProperty, "PanelBrush");
                var icon = MaterialBadge(symbol, System.Windows.Media.Color.FromRgb(39, 82, 149), 24);
                icon.Margin = new(2, 0, 15, 0);
                button.Content = MG((0, icon),
                    (1, MS(MH(MT(key)), MaterialHint(MT(key + "Hint")))), (0, LightText("›", 28)));
            }
            return button;
        }
        var buttons = new[] {
            Source("Local", "♫", () => _ = ChooseLightSongAsync(false)),
            Source("External", "↥", () => _ = ChooseLightSongAsync(true)),
            Source("Projects", "▤", LightChooseProject)
        };
        var body = MS(MH(MT("ChooseSong")), MaterialHint(MT("ChooseSongHint")), ready ? MW(buttons) : MS(buttons));
        var right = MS();
        if (ready)
        {
            var detail = MB("Detail", () => { });
            detail.IsEnabled = false;
            W.ToolTipService.SetShowOnDisabled(detail, true);
            detail.ToolTip = MT("DetailWhy");
            // Disabled until context and quality checks in lightPRO specification §5 are complete.
            // detail.IsEnabled = true;
            // detail.Click += (_, _) => SelectDetailLevel(detail, value => { Mat.DescriptionDetail = value; LightChanged(); });
            body.Children.Add(Panel(MS(MaterialSongCard(), MaterialPlayer(), detail)));
            body.Children.Add(LightText(MT("NameProject"), 16, true));
            body.Children.Add(MaterialInput("NameProject", _project.Name, value => _project.Name = _name.Text = value));
            right.Children.Add(MH(MT("FoundSong")));
            void Check(string key, bool found) => right.Children.Add(MG((0, MaterialBadge(found ? "✓" : "—",
                found ? System.Windows.Media.Color.FromRgb(20, 116, 87) : System.Windows.Media.Color.FromRgb(82, 96, 123))),
                (1, LightText(MT(key)))));
            Check("Lyrics", !string.IsNullOrWhiteSpace(_project.Lyrics));
            Check("Timing", Mat.Lines(_project.Timings).Count > 0);
            Check("Artist", Mat.Artist.Length > 0);
            Check("Art", _materialCover != null);
            right.Children.Add(LightText(MT("NextData"), 15));
        }
        else
        {
            right.Children.Add(MH(MT("StepStart")));
            foreach (var key in new[] { "StepStart1", "StepStart2", "StepStart3" }) right.Children.Add(LightText(MT(key)));
        }
        var page = MG((5, body), (2, Panel(right)));
        page.AllowDrop = true;
        page.Drop += (_, e) =>
        {
            if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] { Length: 1 } files)
            {
                e.Handled = true;
                _ = ChooseLightSongAsync(true, files[0]);
            }
        };
        return page;
    }

    private void SelectDetailLevel(W.Button anchor, Action<string> apply)
    {
        var menu = new W.ContextMenu { PlacementTarget = anchor };
        foreach (var level in new[] { "Brief", "Standard", "Detailed" })
        {
            var item = new W.MenuItem { Header = MT(level) };
            item.Click += (_, _) => apply(level);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private W.Grid MaterialSongCard(double coverSize = 96)
    {
        var picture = new W.Image { Width = coverSize, Height = coverSize, Margin = new(5) };
        var title = LightText("", 17, true);
        var artist = LightText("", 15);
        var card = MG((0, picture), (1, MS(title, artist)));
        var project = _project;
        void Populate()
        {
            picture.Source = _materialCover;
            picture.Visibility = _materialCover == null ? Visibility.Collapsed : Visibility.Visible;
            title.Text = Mat.Title.Length == 0 ? Path.GetFileNameWithoutExtension(project.SongFileName ?? project.Name) : Mat.Title;
            artist.Text = string.Join(" · ", new[] { Mat.Artist, MaterialTime(Mat.Duration) }.Where(s => s.Length > 0));
        }
        Populate();
        card.Loaded += async (_, _) =>
        {
            await ReadLightAudioAsync();
            if (card.IsLoaded && _project == project && project.LightPro != null) Populate();
        };
        return card;
    }

    private static string MaterialTime(double time) =>
        $"{(int)(time / 60):00}:{(int)(time % 60):00}.{(int)(time * 100 + .00001) % 100:00}";

    private static double? ParseMaterialTime(string text)
    {
        var parts = text.Trim().Replace(',', '.').Split(':');
        if (parts.Length is < 1 or > 2 || !double.TryParse(parts[^1], NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var seconds) || !double.IsFinite(seconds)) return null;
        if (parts.Length == 1) return seconds;
        if (seconds >= 60 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var m)) return null;
        return m * 60d + seconds;
    }
}
