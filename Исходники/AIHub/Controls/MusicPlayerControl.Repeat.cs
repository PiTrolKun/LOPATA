using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AIHub.Models;
using Color = System.Windows.Media.Color;
using Path = System.Windows.Shapes.Path;

namespace AIHub.Controls;

internal readonly record struct MusicRepeatState(bool Flash, bool Enabled, bool Missing = false, bool Hybrid = false);

public sealed partial class MusicPlayerControl
{
    private const string RepeatGeometry = "M20,7 A9,9 0 1 0 21,16 M20,2 V7 H15 M9,8 L15,12 L9,16 Z";
    private readonly object _ordinaryRepeat;
    private Viewbox? _soundIcon;
    private Func<MusicTrack?, MusicRepeatState>? _repeatState;
    private Action<MusicTrack>? _requestRepeat;
    private bool _flashRepeat, _repeatWarning, _pulsing;

    public void ConfigureRepeat(Func<MusicTrack, bool> canRepeat, Action<MusicTrack> request) =>
        ConfigureTake(track => new(false, track is not null && canRepeat(track)), request);

    internal void ConfigureTake(Func<MusicTrack?, MusicRepeatState> state, Action<MusicTrack> request)
    {
        _repeatState = state;
        _requestRepeat = request;
        RefreshRepeat();
    }

    private void RequestRepeat()
    {
        RefreshRepeat();
        if (!_disposed && _repeat.IsEnabled && _track is { } track) _requestRepeat?.Invoke(track);
    }

    public void RefreshRepeat()
    {
        if (_disposed) return;
        var state = _repeatState?.Invoke(_track) ?? default;
        if (_flashRepeat != state.Flash)
        {
            _flashRepeat = state.Flash;
            _repeat.Content = _flashRepeat ? _soundIcon ??= SoundIcon() : _ordinaryRepeat;
        }
        _repeat.IsEnabled = state.Enabled && _track is { IsExample: false } && File.Exists(_track.Path);
        var key = state.Hybrid ? state.Missing ? "Music.Hybrid.MissingTake" : "Music.Hybrid.Sound"
            : !_flashRepeat ? "Music.Audio.Repeat" : state.Missing ? "Music.Flash.SoundMissing"
            : _repeatWarning ? "Music.Flash.SoundWarning" : "Music.Flash.Sound";
        MusicAudioUi.Label(_repeat, _l(key));
        UpdateRepeatPulse();
    }

    private void SetRepeatWarning(bool warning)
    {
        if (_repeatWarning == warning) return;
        _repeatWarning = warning;
        RefreshRepeat();
    }

    private void UpdateRepeatPulse()
    {
        var active = !_disposed && _flashRepeat && _repeatWarning && _repeat.IsEnabled &&
            _repeat.IsVisible && SystemParameters.ClientAreaAnimation;
        if (_pulsing == active) return;
        _pulsing = active;
        _repeat.BeginAnimation(OpacityProperty, active
            ? new DoubleAnimation(1, .4, TimeSpan.FromMilliseconds(800))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            } : null);
    }

    private static Viewbox SoundIcon()
    {
        // Keep the familiar return arrow. A small waveform replaces the play triangle.
        var canvas = new Canvas { Width = 24, Height = 24 };
        var arrow = new Path
        {
            Data = Geometry.Parse("M20,7 A9.3,9.3 0 1 0 21,15 M20,2 V7 H15"),
            StrokeThickness = 2.2, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        arrow.SetResourceReference(Path.StrokeProperty, "ChatUserTextBrush");
        canvas.Children.Add(arrow);
        canvas.Children.Add(new Path
        {
            Data = Geometry.Parse("M7.5,11 V14 M11.5,8 V17 M15.5,10 V15"),
            StrokeThickness = 2.4, Stroke = new SolidColorBrush(Color.FromRgb(14, 167, 146)),
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        });
        return new Viewbox { Child = canvas, Width = 19, Height = 19 };
    }
}
