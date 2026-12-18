using AIHub.Models;
using AIHub.Services;

namespace AIHub.Controls;

/// <summary>Connect one Flash job to the player. Delivery can precede completion of the player's decode.</summary>
internal sealed class MusicFlashListening : IDisposable
{
    private readonly string _jobId;
    private readonly MusicPlayerControl _player;
    private readonly MusicTracksControl _tracks;
    private readonly IMusicPreviewSource _worker;
    private readonly MusicGenerationRunner _runner;
    private MusicFlashPreview? _preview;
    private MusicTrack? _pending;
    private bool _selecting, _transferring, _preserveSelection;

    internal MusicFlashListening(string jobId, IMusicPreviewSource worker, MusicGenerationRunner runner,
        MusicPlayerControl player, MusicTracksControl tracks, MusicFlashPreview preview)
    {
        _jobId = jobId;
        _worker = worker;
        _runner = runner;
        _player = player;
        _tracks = tracks;
        _preserveSelection = player.IsPlaying;
        _preview = preview;
        runner.Synthesizing += preview.BeginVariant;
        worker.Preview += preview.Push;
        player.VolumeChanged += SetVolume;
        player.TrackChanged += TrackChanged;
        player.PlaybackChanged += PlaybackChanged;
        player.ManualPlayback += Dispose;
        player.PositionChanged += FollowTake;
    }

    internal bool Enabled {
        set {
            if (_preview is null) return;
            if (_preview.Attached) { if (!value) Dispose(); return; }
            _preview.Enabled = value && !_player.IsPlaying;
            if (!value) _pending = null;
        }
    }

    private void SetVolume(double volume)
    {
        if (_preview is not null) _preview.Volume = volume;
    }

    internal void Publish(MusicTrack track)
    {
        if (_tracks.HasTrack(track.Path!)) return;
        var normal = !_preserveSelection && _pending is null && track.JobId == _jobId &&
            _preview is { Attached: false, AudibleVariant: null };
        _selecting = true;
        try { _tracks.AddTrack(track, select: normal); }
        finally { _selecting = false; }
        FollowTake();
    }

    // The device can cross a take boundary while an earlier file is still opening.
    // Follow the player's existing UI clock and cancel the obsolete decode via Select.
    private void FollowTake()
    {
        if (_preserveSelection || _selecting || _transferring || _preview?.AudibleVariant is not { } variant ||
            _pending?.Variant == variant) return;
        var track = _tracks.SessionTracks.FirstOrDefault(t => t.JobId == _jobId && t.Variant == variant);
        if (track is null) return;
        _pending = track;
        _selecting = true;
        try { _tracks.SelectDelivered(track); }
        finally { _selecting = false; }
    }

    private void TrackChanged(MusicTrack? track)
    {
        if (!_selecting) Dispose();
    }

    private void PlaybackChanged()
    {
        if (_transferring || _selecting || _preview is { Attached: true }) return;
        if (_player.IsPlaying) { Dispose(); return; }
        if (_preview is not { } preview || _pending is not { } track) return;
        _transferring = true;
        try {
            if (_player.TryContinue(preview, track)) {
                _pending = null;
                if (!preview.HasFollowing) Release(preview);
            }
        }
        finally { _transferring = false; }
    }

    internal void Finish()
    {
        if (_preview is not { } preview) return;
        UnsubscribeWorker(preview);
        preview.Finish();
    }

    private void UnsubscribeWorker(MusicFlashPreview preview)
    {
        _worker.Preview -= preview.Push;
        _runner.Synthesizing -= preview.BeginVariant;
    }

    private void Release(MusicFlashPreview preview)
    {
        _preserveSelection = true;
        _preview = null;
        _pending = null;
        UnsubscribeWorker(preview);
        _player.VolumeChanged -= SetVolume;
        _player.TrackChanged -= TrackChanged;
        _player.PlaybackChanged -= PlaybackChanged;
        _player.ManualPlayback -= Dispose;
        _player.PositionChanged -= FollowTake;
    }

    public void Dispose()
    {
        if (_preview is not { } preview) return;
        Release(preview);
        if (preview.Attached) preview.StopAfterTrack = true;
        else preview.Dispose();
    }
}
