using System.IO;
using System.Windows;
using System.Windows.Controls;
using AIHub.Services;
using Button = System.Windows.Controls.Button;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

internal sealed class ExternalSongImportWindow : Window
{
    private readonly Func<string, string> _l;
    private readonly string _source;
    private readonly CancellationTokenSource _lifetime;
    private readonly TextBox _lyrics = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 126, MaxHeight = 200,
        MaxLength = 100_000, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(0, 6, 0, 8)
    };
    private readonly TextBlock _status = MusicWishUi.Text("");
    private readonly ProgressBar _progress = new() { Height = 5, Margin = new(0, 4, 0, 8), Visibility = Visibility.Collapsed };
    private readonly Button _withText, _withoutText, _chinese, _loadText, _accept, _download;
    private TaskCompletionSource? _approval;
    private bool _busy, _closing;
    private PreparedExternalSong? _prepared;

    private ExternalSongImportWindow(Window owner, string source, Func<string, string> l, CancellationToken token)
    {
        _l = l;
        _source = source;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, ApplicationBackgroundOperations.ExitToken);
        MusicWishUi.PrepareWindow(this, l("ExternalSong.Title"), "ExternalSong.Dialog", 640);
        Owner = owner;
        SizeToContent = SizeToContent.Height;
        var root = new StackPanel { Margin = new(18) };
        root.Children.Add(MusicWishUi.Text(Path.GetFileName(source)));
        root.Children.Add(MusicWishUi.Text(l("ExternalSong.HaveLyrics")));
        root.Children.Add(_lyrics);
        var actions = new WrapPanel();
        _loadText = MusicWishUi.Button(l("ExternalSong.LoadText"), "ExternalSong.LoadText", LoadText);
        _withText = MusicWishUi.Button(l("ExternalSong.WithText"), "ExternalSong.WithText", () => _ = AnalyzeAsync(_lyrics.Text));
        _withoutText = MusicWishUi.Button(l("ExternalSong.WithoutText"), "ExternalSong.WithoutText", () => _ = AnalyzeAsync(""));
        _chinese = MusicWishUi.Button(l("ExternalSong.QwenAudio"), "ExternalSong.QwenAudio", () => _ = AnalyzeAsync("", true));
        _download = MusicWishUi.Button(l("ExternalSong.QwenDownload"), "ExternalSong.QwenDownload", () => _approval?.TrySetResult());
        _download.Visibility = Visibility.Collapsed;
        _accept = MusicWishUi.Button(l("ExternalSong.AddWithoutLyrics"), "ExternalSong.AddWithoutLyrics", () => DialogResult = true);
        var cancel = MusicWishUi.Button(l("ExternalSong.Cancel"), "ExternalSong.Cancel", Close);
        foreach (var action in new[] { _loadText, _withText, _withoutText, _chinese, _accept, cancel }) actions.Children.Add(action);
        root.Children.Add(actions);
        root.Children.Add(_status);
        root.Children.Add(_download);
        root.Children.Add(_progress);
        Content = root;
        _lyrics.TextChanged += (_, _) => { _prepared = null; RefreshActions(); };
        Loaded += (_, _) => _ = SuggestAsync();
        Closing += (_, e) =>
        {
            if (!_busy) return;
            e.Cancel = true;
            _closing = true;
            _lifetime.Cancel();
        };
        Closed += (_, _) => { _lifetime.Cancel(); _lifetime.Dispose(); };
        RefreshActions();
    }

    internal static string? Pick(Window owner, Func<string, string> l, bool external, string? initialDirectory = null)
    {
        var picker = new OpenFileDialog
        {
            Title = l(external ? "ExternalSong.Add" : "ExternalSong.AddLopata"),
            Filter = ExternalSongPreparation.AudioFilter + (external ? "" : "|All files|*.*"),
            InitialDirectory = initialDirectory ?? "", CheckFileExists = true, Multiselect = false
        };
        return picker.ShowDialog(owner) == true ? picker.FileName : null;
    }

    internal static PreparedExternalSong? Open(Window owner, string source, Func<string, string> l, CancellationToken token = default)
    {
        var dialog = new ExternalSongImportWindow(owner, source, l, token);
        return dialog.ShowDialog() == true ? dialog._prepared : null;
    }

    private async Task SuggestAsync()
    {
        var token = _lifetime.Token;
        try
        {
            var suggestion = await ExternalSongPreparation.SuggestedLyricsAsync(_source, token);
            if (!token.IsCancellationRequested && !_busy && _lyrics.Text.Length == 0 && suggestion.Length is > 0 and <= 100_000)
                _lyrics.Text = suggestion;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            System.Text.Json.JsonException or UnauthorizedAccessException or OperationCanceledException) { }
    }

    private void LoadText()
    {
        var picker = new OpenFileDialog { Filter = "TXT|*.txt", CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(picker.FileName).Length > 400_000) throw new InvalidDataException("ExternalSong.TextTooLong");
            var text = File.ReadAllText(picker.FileName);
            if (text.Length > 100_000) throw new InvalidDataException("ExternalSong.TextTooLong");
            _lyrics.Text = text;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        { _status.Text = _l(error.Message); }
    }

    private async Task AnalyzeAsync(string lyrics, bool chineseAudio = false)
    {
        if (_busy) return;
        _busy = true;
        _prepared = null;
        _status.Text = _l("ExternalSong.Checking");
        _progress.Visibility = Visibility.Visible;
        _progress.IsIndeterminate = true;
        RefreshActions();
        try
        {
            var token = _lifetime.Token;
            var request = await ExternalSongPreparation.RequestAsync(_source, lyrics, token);
            if (chineseAudio) request = request with { ChineseAudio = true };
            var progress = new Progress<string>(key => { if (_busy && !_closing && _approval is null) _status.Text = _l(key); });
            _prepared = await ExternalSongPreparation.RunAsync(request, _l("ExternalSong.Title"), progress, token,
                confirmDownload: ConfirmDownloadAsync);
            if (ApplicationBackgroundOperations.Current is { State: { Kind: ExternalSongPreparation.Kind } state } controller)
                controller.Acknowledge(state.Id);
            var keepLyrics = ChineseSongTiming.IsChineseProvider(_prepared.Timing.Provider) &&
                _prepared.Timing.SourceLyrics.Length > 0;
            _accept.Content = _l(keepLyrics ? "ExternalSong.AddWithLyrics" : "ExternalSong.AddWithoutLyrics");
            _status.Text = _l(_prepared.Notice ?? (HasWords ? "ExternalSong.Ready" : keepLyrics ? "ExternalSong.NoTimes" : "ExternalSong.NoWords"));
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            _status.Text = _l("ExternalSong.Failed") + " " + _l(error.Message);
        }
        finally
        {
            _busy = false;
            _approval = null;
            _download.Visibility = Visibility.Collapsed;
            _progress.Visibility = Visibility.Collapsed;
            RefreshActions();
            if (_closing) Close();
            else if (HasWords) DialogResult = true;
        }
    }

    private Task ConfirmDownloadAsync(long bytes, CancellationToken token) => Dispatcher.InvokeAsync(async () =>
    {
        token.ThrowIfCancellationRequested();
        _approval = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _progress.Visibility = Visibility.Collapsed;
        _status.Text = string.Format(_l("ExternalSong.QwenSize"), Math.Ceiling(bytes / 1_000_000d));
        _download.Visibility = Visibility.Visible;
        try { await _approval.Task.WaitAsync(token); }
        finally
        {
            _approval = null;
            _download.Visibility = Visibility.Collapsed;
            _status.Text = _l("ExternalSong.Components");
            _progress.Visibility = Visibility.Visible;
        }
    }).Task.Unwrap();

    private void RefreshActions()
    {
        _accept.Visibility = _prepared is not null && !HasWords ? Visibility.Visible : Visibility.Collapsed;
        _lyrics.IsEnabled = _loadText.IsEnabled = _withoutText.IsEnabled = _chinese.IsEnabled = !_busy;
        _withText.IsEnabled = !_busy && !string.IsNullOrWhiteSpace(_lyrics.Text);
    }
    private bool HasWords => _prepared?.Timing.Performance?.Entries.Any(line => line.IsSpoken) == true;
}
