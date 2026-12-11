using System.Globalization;
using System.IO;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Controls;

internal sealed class SongClipScenePlayback
{
    private readonly MusicAudioPlayer _audio = new();
    private CancellationTokenSource? _loading;
    private string? _source, _clip;
    private bool _opening;
    internal SongClipMontageSlot? Range { get; private set; }
    internal bool Playing { get; private set; }
    internal event Action? Changed;
    internal event Action? Failed;

    internal SongClipScenePlayback()
    {
        _audio.Changed += MediaChanged;
        _audio.Failed += _ => PlaybackFailed();
    }

    internal void Toggle(string source, SongClipMontageSlot range)
    {
        if (Range != range || _source != source)
        {
            Replace(source, range, play: true);
            return;
        }
        Playing = !Playing;
        if (!Playing) _audio.Pause();
        else if (_audio.IsReady) _audio.Toggle();
        else if (_loading is null && !_opening) BeginRender(source, range);
        Changed?.Invoke();
    }

    internal void UpdateRange(SongClipMontageSlot range)
    {
        if (Range is not { } previous || previous == range || _source is not { } source) return;
        if (previous.StartSeconds == range.StartSeconds && previous.EndSeconds == range.EndSeconds)
        {
            Range = range;
            Changed?.Invoke();
        }
        else Replace(source, range, Playing);
    }

    internal void Stop()
    {
        Range = null;
        _source = null;
        Playing = false;
        CloseClip();
        Changed?.Invoke();
    }

    private void Replace(string source, SongClipMontageSlot range, bool play)
    {
        CloseClip();
        _source = source;
        Range = range;
        Playing = play;
        BeginRender(source, range);
        Changed?.Invoke();
    }

    private void CloseClip()
    {
        _loading?.Cancel();
        _loading = null;
        _opening = false;
        _audio.Open(null);
        DeleteClip(_clip);
        _clip = null;
    }

    private void BeginRender(string source, SongClipMontageSlot range)
    {
        var loading = new CancellationTokenSource();
        _loading = loading;
        _ = LoadAsync(source, range, loading);
    }

    private async Task LoadAsync(string source, SongClipMontageSlot range, CancellationTokenSource loading)
    {
        var directory = Path.Combine(AppDataPaths.BaseDirectory, "Music", "Playback");
        string? temporary = Path.Combine(directory, "scene-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            Directory.CreateDirectory(directory);
            await RenderSegmentAsync(source, range, temporary, loading.Token);
            if (_loading != loading) return;
            _loading = null;
            _clip = temporary;
            temporary = null;
            _opening = true;
            _audio.Open(_clip);
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or TimeoutException)
        {
            if (_loading != loading) return;
            _loading = null;
            OwnedProcessRegistry.Log("scene_preview_failed", SongClipScreenwriter.Kind, detail: error.GetType().Name);
            PlaybackFailed();
        }
        finally
        {
            DeleteClip(temporary);
            loading.Dispose();
        }
    }

    internal static async Task RenderSegmentAsync(string source, SongClipMontageSlot range, string target, CancellationToken token)
    {
        var runtime = MusicAudioRuntime.Default;
        await runtime.PrepareAsync(token);
        await runtime.RunAsync(false, ["-nostdin", "-v", "error", "-n", "-ss", Seconds(range.StartSeconds),
            "-i", source, "-map", "0:a:0", "-t", Seconds(range.DurationSeconds), "-map_metadata", "-1",
            "-c:a", "pcm_s16le", "-ar", "48000", "-ac", "2", "-f", "wav", target], token);
    }

    private static string Seconds(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);

    private void MediaChanged()
    {
        if (_audio.IsReady)
        {
            if (_opening)
            {
                _opening = false;
                if (Playing) _audio.Toggle();
            }
            else if (!_audio.IsPlaying) Playing = false;
        }
        Changed?.Invoke();
    }

    private void PlaybackFailed()
    {
        _opening = false;
        Playing = false;
        DeleteClip(_clip);
        _clip = null;
        Failed?.Invoke();
        Changed?.Invoke();
    }

    private static void DeleteClip(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { OwnedProcessRegistry.Log("scene_preview_cleanup_failed", SongClipScreenwriter.Kind, detail: error.GetType().Name); }
    }
}
