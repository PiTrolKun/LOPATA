using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.LyricVideo;
using AIHub.Services.PhotoNarrator;
using FileDialog = Microsoft.Win32.OpenFileDialog;
using SaveDialog = Microsoft.Win32.SaveFileDialog;

namespace AIHub.Controls.PhotoNarrator;

internal sealed partial class PhotoNarratorWindow
{
    private void ChooseImage(NarratorLayer layer)
    {
        var picker = new FileDialog { Filter = _l("PhotoNarrator.ImageFilter"), CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        _pendingImage = picker.FileName;
        _pendingRole = layer;
        _ = WithOperationAsync(ct => LoadImageAsync(layer, picker.FileName, ct));
    }

    internal async Task LoadImageAsync(NarratorLayer layer, string path, CancellationToken token)
    {
        ShowStatus("PhotoNarrator.ReadingImage");
        var photo = await _session.ReadImageAsync(path, token);
        BitmapImage bitmap = new();
        using (var stream = File.OpenRead(photo.Path))
        {
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
        }
        bitmap.Freeze();
        _images[layer] = (photo, bitmap);
        _layers[layer].SetFile(photo, _l("PhotoNarrator.NoFile"));
        _pendingImage = null;
        if (layer != NarratorLayer.Portrait) { ShowStatus("PhotoNarrator.Ready"); return; }
        _player.Stop();
        _annotation = null;
        _face = null;
        _markMethod = null;
        InvalidateAnimation();
        _blinkSeed = Random.Shared.Next();
        var (width, height) = PhotoNarratorWork.Canvas(photo);
        _size.Text = $"{width} × {height} · 24 fps";
        _preview.SetSize(width, height);
        foreach (var editor in _layers.Values) editor.ResizeCanvas(width, height);
        ShowStatus("PhotoNarrator.Marking");
        var (annotation, method) = await _session.MarkAsync(photo, null, token);
        token.ThrowIfCancellationRequested();
        _face = NarratorFace.FromSuggestion(photo, annotation);
        _markMethod = method;
        ReviewFace();
    }

    private void ReviewFace()
    {
        if (!_images.TryGetValue(NarratorLayer.Portrait, out var current)) return;
        _player.Stop();
        var proposal = _face ?? NarratorFace.FromSuggestion(current.File, null);
        var window = new NarratorFaceWindow(this, current.Bitmap, proposal, _markMethod is null && _annotation is null, _l, _dark);
        _faceWindow = window;
        try
        {
            if (window.ShowDialog() == true)
            {
                _face = window.Face;
                _annotation = _face.Annotation(current.File);
                InvalidateAnimation();
            }
        }
        finally { _faceWindow = null; }
        _hint.Text = _l(_annotation is null ? "PhotoNarrator.FacePending" : "PhotoNarrator.Drag");
        ShowStatus(_annotation is null ? "PhotoNarrator.FacePending" : "PhotoNarrator.Ready");
        RefreshEnabled();
    }

    private void ClearLayer(NarratorLayer layer)
    {
        if (layer == NarratorLayer.Portrait) return;
        _images.Remove(layer);
        _layers[layer].SetFile(null, _l("PhotoNarrator.NoFile"));
    }

    private void SelectAudio()
    {
        var picker = new FileDialog { Filter = _l("PhotoNarrator.AudioFilter"), CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        _ = WithOperationAsync(ct => LoadAudioAsync(picker.FileName, ct));
    }

    internal async Task LoadAudioAsync(string path, CancellationToken token)
    {
        ShowStatus("PhotoNarrator.ReadingAudio");
        _player.Stop();
        var audio = await _session.ReadAudioAsync(path, token);
        _audio = audio;
        _motions.Clear();
        _playingMotion = null;
        _choice = NarratorGuide.Voice;
        _seek.Maximum = audio.Seconds;
        _seek.Value = 0;
        RefreshPlayback();
        _audioName.Text = $"{audio.Name} · {NarratorGuideWindow.Format(audio.Seconds)}";
        _audioName.ToolTip = audio.Name;
        ShowStatus("PhotoNarrator.Ready");
        RefreshEnabled();
    }

    private void Listen()
    {
        if (_player.IsPlayingOriginal) { _player.Stop(); return; }
        _ = WithOperationAsync(async token =>
        {
            if (_audio is not { } audio || _annotation is null) return;
            NarratorAudioLayers? stems = null;
            if (_choice is NarratorGuide.Voice or NarratorGuide.Other) stems = await PrepareLayersAsync(audio, token);
            ShowStatus("PhotoNarrator.PreparingPreview");
            await PrepareAnimationAsync(token);
            _playingMotion = await PrepareMotionAsync(audio, stems, _choice, token);
            token.ThrowIfCancellationRequested();
            var start = _seek.Value >= audio.Seconds - .3 ? 0 : _seek.Value;
            ShowStatus(_choice == NarratorGuide.Voice && _playingMotion.FirstSpeech() is null
                ? "PhotoNarrator.NoVoice" : "PhotoNarrator.Ready");
            _player.PlayOriginal(audio.Path, start);
        });
    }

    private Task OpenGuideAsync() => WithOperationAsync(async token =>
    {
        if (_audio is not { } audio || _annotation is null) return;
        _player.Stop();
        var stems = await PrepareLayersAsync(audio, token);
        ShowStatus("PhotoNarrator.PreparingPreview");
        var animation = await PrepareAnimationAsync(token);
        var vocals = await PrepareMotionAsync(audio, stems, NarratorGuide.Voice, token);
        token.ThrowIfCancellationRequested();
        var window = new NarratorGuideWindow(this, audio, stems, _choice, _preview.CopyComposition(), animation,
            vocals, (role, ct) => PrepareMotionAsync(audio, stems, role, ct), _l, _dark);
        _guideWindow = window;
        try { if (window.ShowDialog() == true) _choice = window.Choice; }
        finally { _guideWindow = null; }
        ShowStatus("PhotoNarrator.Ready");
    });

    private Task<NarratorAudioLayers> PrepareLayersAsync(NarratorAudio audio, CancellationToken token)
    {
        ShowStatus("PhotoNarrator.Separating");
        return PhotoNarratorSession.LayersAsync(audio, line =>
        {
            if (PhotoNarratorSession.SeparationProgress(line) is { } fraction)
                _ = Dispatcher.InvokeAsync(() => ShowStatus("PhotoNarrator.Separating", fraction));
            _session.Log(line);
        }, token);
    }

    private async Task<NarratorAnimation> PrepareAnimationAsync(CancellationToken token) =>
        _animation ??= await NarratorAnimation.PrepareAsync(_session, _images[NarratorLayer.Portrait].File, _annotation!.Value, token);

    private async Task<NarratorMotion> PrepareMotionAsync(NarratorAudio audio, NarratorAudioLayers? stems, NarratorGuide role,
        CancellationToken token)
    {
        if (_motions.TryGetValue(role, out var cached)) return cached;
        var motion = await _session.MotionAsync(audio, PhotoNarratorSession.GuidePath(audio, stems, role),
            _annotation!.Value, _blinkSeed, token);
        token.ThrowIfCancellationRequested();
        return _motions[role] = motion;
    }

    private void InvalidateAnimation()
    {
        _motions.Clear();
        _animation = null;
        _playingMotion = null;
        _preview.Animate(null, null, null);
    }

    private void AdvancePlayback()
    {
        if (_player.Position is not { } time) return;
        _syncSeek = true;
        try { _seek.Value = time.TotalSeconds; }
        finally { _syncSeek = false; }
        RefreshPlayback();
    }

    private void RefreshPlayback()
    {
        _clock.Text = _audio is { } audio ? $"{NarratorGuideWindow.Format(_seek.Value)} / {NarratorGuideWindow.Format(audio.Seconds)}" : "";
        if (_player.IsPlayingOriginal) _preview.Animate(_animation, _playingMotion, _seek.Value);
    }

    private Task ExportAsync()
    {
        if (_annotation is null || _audio is null ||
            !_images.TryGetValue(NarratorLayer.Portrait, out var portrait)) return Task.CompletedTask;
        var picker = new SaveDialog { Filter = _l("PhotoNarrator.VideoFilter"), DefaultExt = ".mp4", AddExtension = true,
            FileName = Path.GetFileNameWithoutExtension(portrait.File.Name) + ".mp4", OverwritePrompt = true };
        if (picker.ShowDialog(this) != true) return Task.CompletedTask;
        return WithOperationAsync(ct => BuildVideoAsync(picker.FileName, ct));
    }

    internal async Task BuildVideoAsync(string output, CancellationToken token)
    {
        if (_annotation is not { } annotation || _audio is not { } audio ||
            !_images.TryGetValue(NarratorLayer.Portrait, out var portrait)) throw new InvalidDataException("PhotoNarrator.InvalidJob");
        _player.Stop();
        var existing = File.Exists(output) ? await ClipRuntime.HashAsync(output, token) : null;
        var request = new NarratorJob(Guid.NewGuid().ToString("N"), _session.Folder, portrait.File,
            _images.GetValueOrDefault(NarratorLayer.Background).File, _images.GetValueOrDefault(NarratorLayer.Frame).File,
            audio, _choice, annotation, _markMethod, _layers.ToDictionary(item => item.Key, item => item.Value.Transform),
            output, existing, _language(), _blinkSeed, DateTimeOffset.UtcNow);
        _result = await PhotoNarratorWork.RunAsync(request, (status, progress) =>
            Dispatcher.InvokeAsync(() => ShowStatus(status, progress)), token);
        ShowStatus("PhotoNarrator.Created");
    }

    private Task InstallAsync() => WithOperationAsync(async token =>
    {
        ShowStatus("PhotoNarrator.Installing");
        await PhotoNarratorRuntime.InstallAsync(token);
        _install.Visibility = Visibility.Collapsed;
        if (_pendingImage is { } image) await LoadImageAsync(_pendingRole, image, token);
        else ShowStatus("PhotoNarrator.Ready");
    });

    private async Task WithOperationAsync(Func<CancellationToken, Task> work)
    {
        if (_operation is not null) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _operation = operation;
        RefreshEnabled();
        try { await work(operation.Token); }
        catch (OperationCanceledException)
        {
            _keepForRecovery = ApplicationBackgroundOperations.IsSuspending(operation.Token);
            ShowStatus("PhotoNarrator.Cancelled");
        }
        catch (PhotoNarratorComponentsRequiredException)
        {
            _install.Visibility = Visibility.Visible;
            ShowStatus("PhotoNarrator.ComponentsRequired");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException
            or TimeoutException or System.Text.Json.JsonException or BackgroundOperationFailedException)
        {
            if (error.Message.StartsWith("PhotoNarrator.", StringComparison.Ordinal)) ShowStatus(error.Message);
            else
            {
                _session.Log(error.Message);
                ShowStatus("PhotoNarrator.Error");
            }
        }
        finally
        {
            _operation = null;
            RefreshEnabled();
            if (_closeWhenStopped) Close();
        }
    }

    private void ShowStatus(string key, double? progress = null)
    {
        _status.Text = _l(key);
        _progress.Visibility = progress.HasValue ? Visibility.Visible : Visibility.Collapsed;
        _progress.Value = progress.HasValue ? Math.Clamp(progress.Value, 0, 1) : 0;
    }

    private void RefreshEnabled()
    {
        var idle = _operation is null;
        _editing.IsEnabled = idle;
        _preview.IsEnabled = idle;
        _listen.IsEnabled = _guide.IsEnabled = _seek.IsEnabled = idle && _audio is not null && _annotation is not null;
        _editFace.IsEnabled = idle && _images.ContainsKey(NarratorLayer.Portrait);
        _create.IsEnabled = idle && _annotation is not null && _audio is not null;
        _cancel.IsEnabled = !idle;
        _install.IsEnabled = idle;
        _guideName.Text = _audio is null ? "" : _l("PhotoNarrator.CurrentGuide") + " — " + _l("PhotoNarrator.Guide." + _choice);
        _view.Visibility = _result is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
