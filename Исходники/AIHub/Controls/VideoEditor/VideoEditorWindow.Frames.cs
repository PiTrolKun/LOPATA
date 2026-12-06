using System.Globalization;
using System.Windows.Input;
using AIHub.Services.VideoEditor;

namespace AIHub.Controls.VideoEditor;

internal sealed partial class VideoEditorWindow
{
    private CancellationTokenSource? _frameRun;
    private readonly Queue<int> _frameSteps = new();
    private bool _showFrameIndex;

    private bool HandleTimelineFrameKey(System.Windows.Input.KeyEventArgs e)
    {
        if (e.OriginalSource != _timeline || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Alt)) return false;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is not (Key.Left or Key.Right)) return false;
        QueueFrameStep(key == Key.Left ? -1 : 1);
        return true;
    }

    private void QueueFrameStep(int direction)
    {
        if (_closed || !_preview.Ready) return;
        _frameSteps.Enqueue(direction);
        if (_frameRun is null) Safe(DrainFrameStepsAsync);
    }

    private async Task DrainFrameStepsAsync()
    {
        using var run = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _frameRun = run;
        var wasPlaying = _playing;
        _playing = false;
        UpdatePlayIcon();
        try
        {
            var start = wasPlaying ? await _preview.PauseAtCurrentPositionAsync(run.Token) : _position;
            var last = VideoFramePosition.Last(Project);
            var current = start >= Project.Duration ? last + 1 : VideoFramePosition.At(Project, start);
            while (_frameSteps.Count > 0)
            {
                var next = current;
                while (_frameSteps.TryDequeue(out var direction)) next = Math.Clamp(next + direction, 0, last);
                if (_showFrameIndex && next == current) continue;

                var at = next / Project.Fps;
                await _preview.SeekFrameAsync(at, run.Token);
                if (run.IsCancellationRequested || _closed) return;
                current = next;
                _position = at;
                _showFrameIndex = true;
                UpdatePosition();
                _timeline.RevealPlayhead();
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        finally
        {
            if (_frameRun == run)
            {
                _frameRun = null;
                _frameSteps.Clear();
            }
        }
    }

    private void CancelFrameSteps()
    {
        var run = _frameRun;
        _frameRun = null;
        _frameSteps.Clear();
        _showFrameIndex = false;
        run?.Cancel();
    }

    private string PositionLabel()
    {
        if (!_showFrameIndex)
            return TimeSpan.FromSeconds(_position).ToString(@"hh\:mm\:ss\.fff") + " / " + TimeSpan.FromSeconds(Project.Duration).ToString(@"hh\:mm\:ss");
        var time = TimeSpan.FromMilliseconds(Math.Round(_position * 1000)).ToString(@"hh\:mm\:ss\.fff");
        return time + "   " + string.Format(CultureInfo.CurrentCulture, T("FrameIndex"), VideoFramePosition.At(Project, _position), Project.Fps);
    }
}
