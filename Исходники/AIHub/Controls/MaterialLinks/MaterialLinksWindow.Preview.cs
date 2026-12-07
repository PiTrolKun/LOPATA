using System.IO;
using System.Net.Http;
using Lopata.Network;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.MaterialLinks;
using Image = System.Windows.Controls.Image;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls.MaterialLinks;

internal sealed partial class MaterialLinksWindow
{
    private static readonly HttpClient PreviewHttp = new(NetworkHttp.CreateHandler(new SocketsHttpHandler { UseCookies = false })) { Timeout = TimeSpan.FromSeconds(20) };
    private readonly MediaElement _media = new() { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, Stretch = Stretch.Uniform };
    private readonly Image _cover = new() { Stretch = Stretch.Uniform, MaxHeight = 220 };
    private readonly TextBox _previewText = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private CancellationTokenSource? _previewRequest;
    private bool _previewPlaying;

    private UIElement CreatePreview()
    {
        var host = new Grid { Height = 200, Margin = new(0, 6, 0, 2) };
        host.SetResourceReference(BackgroundProperty, "InputBrush");
        _media.Visibility = _previewText.Visibility = Visibility.Collapsed;
        host.Children.Add(_media);
        host.Children.Add(_cover);
        host.Children.Add(_previewText);
        _media.MediaFailed += (_, _) => { ResetPreview(); _previewText.Text = T("PreviewUnavailable"); _previewText.Visibility = Visibility.Visible; };
        _media.MediaEnded += (_, _) => { _previewPlaying = false; _media.Position = TimeSpan.Zero; };
        return host;
    }

    private CancellationToken ResetPreview()
    {
        _previewRequest?.Cancel();
        _previewRequest?.Dispose();
        _previewRequest = new CancellationTokenSource();
        _previewPlaying = false;
        _media.Close();
        _media.Source = null;
        _media.Visibility = Visibility.Collapsed;
        _previewText.Text = "";
        _previewText.Visibility = Visibility.Collapsed;
        _cover.Source = null;
        _cover.Visibility = Visibility.Visible;
        return _previewRequest.Token;
    }

    private async void ShowCover(Uri? source)
    {
        if (source is null) return;
        var token = _previewRequest?.Token ?? ResetPreview();
        try
        {
            var bytes = source.IsFile ? await ReadPreviewFileAsync(source.LocalPath, 8 * 1024 * 1024, token)
                : await FetchPreviewAsync(source, 8 * 1024 * 1024, token);
            token.ThrowIfCancellationRequested();
            using var stream = new MemoryStream(bytes, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 720;
            image.StreamSource = stream;
            image.EndInit();
            _cover.Source = image;
        }
        catch (Exception exception) when (PreviewFailure(exception))
        {
            if (!token.IsCancellationRequested) _cover.Source = null;
        }
    }

    private void ShowRemoteMedia(MaterialKind kind)
    {
        var info = Current?.Info;
        if (info is null) return;
        var options = kind == MaterialKind.Video ? info.Video : info.Audio;
        var selected = ((kind == MaterialKind.Video ? _video : _audio).SelectedItem as Option<MaterialFormat>)?.Value;
        var playable = selected?.Preview is not null ? selected : options.FirstOrDefault(format => format.Preview is not null);
        if (playable?.Preview is not { } source) { _status.Text = T("PreviewUnavailable"); return; }
        _status.Text = T("PreviewQuality") + " · " + FormatLabel(playable);
        ShowMedia(source);
    }

    private async Task ShowRemoteTextAsync()
    {
        if (Current?.Info is not { } info) return;
        var track = (_language.SelectedItem as Option<MaterialCaption>)?.Value ?? info.Captions.FirstOrDefault();
        if (track?.Preview is not { } source) { _status.Text = T("PreviewUnavailable"); return; }
        var token = ResetPreview();
        try
        {
            var bytes = await FetchPreviewAsync(source, 1024 * 1024, token);
            token.ThrowIfCancellationRequested();
            _cover.Visibility = Visibility.Collapsed;
            _previewText.Text = MaterialLinkDownload.CaptionText(Encoding.UTF8.GetString(bytes));
            _previewText.Visibility = Visibility.Visible;
        }
        catch (Exception exception) when (PreviewFailure(exception))
        {
            if (!token.IsCancellationRequested) _status.Text = T("PreviewUnavailable");
        }
    }

    private async void PreviewLocal(MaterialOutput? output)
    {
        if (output is null || !File.Exists(output.Path)) return;
        var token = ResetPreview();
        try
        {
            var uri = new Uri(output.Path, UriKind.Absolute);
            switch (output.Choice.Kind)
            {
                case MaterialKind.Video:
                case MaterialKind.Audio:
                    ShowMedia(uri, play: false);
                    break;
                case MaterialKind.Cover:
                    ShowCover(uri);
                    break;
                default:
                    var bytes = await ReadPreviewFileAsync(output.Path, 1024 * 1024, token);
                    token.ThrowIfCancellationRequested();
                    _previewText.Text = Encoding.UTF8.GetString(bytes);
                    _cover.Visibility = Visibility.Collapsed;
                    _previewText.Visibility = Visibility.Visible;
                    break;
            }
        }
        catch (Exception exception) when (PreviewFailure(exception))
        {
            if (!token.IsCancellationRequested) _status.Text = T("PreviewUnavailable");
        }
    }

    private void ShowMedia(Uri source, bool play = true)
    {
        ResetPreview();
        _cover.Visibility = Visibility.Collapsed;
        _media.Visibility = Visibility.Visible;
        _media.Source = source;
        if (play) { _media.Play(); _previewPlaying = true; }
    }

    private void TogglePreview()
    {
        if (_media.Source is null) return;
        if (_previewPlaying) _media.Pause(); else _media.Play();
        _previewPlaying = !_previewPlaying;
    }

    private static async Task<byte[]> FetchPreviewAsync(Uri source, int maxBytes, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await PreviewHttp.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
        return await ReadLimitedAsync(stream, maxBytes, limit.Token);
    }

    private static async Task<byte[]> ReadPreviewFileAsync(string path, int maxBytes, CancellationToken token)
    {
        await using var file = File.OpenRead(path);
        return await ReadLimitedAsync(file, maxBytes, token);
    }

    private static async Task<byte[]> ReadLimitedAsync(Stream stream, int maxBytes, CancellationToken token)
    {
        using var output = new MemoryStream();
        var buffer = new byte[16384];
        while (output.Length < maxBytes)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, maxBytes - output.Length)), token);
            if (read == 0) break;
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static bool PreviewFailure(Exception exception) => exception is IOException or HttpRequestException or OperationCanceledException
        or NotSupportedException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException;
}
