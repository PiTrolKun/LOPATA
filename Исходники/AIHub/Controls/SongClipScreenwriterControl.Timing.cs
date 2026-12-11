using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Services.SongClip;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

internal sealed partial class SongClipScreenwriterControl
{
    private sealed record SceneTimingRow(WrapPanel Heading, Button Start, Button End, Button Listen, Button Review, Button Merge,
        TextBlock Duration, TextBlock Lyrics);
    private readonly SongClipScenePlayback _scenePlayback = new();
    private Button _timingUndo = null!;

    private void InitializeSceneTiming()
    {
        _scenePlayback.Changed += () =>
        {
            foreach (var (index, row) in _rows) RefreshListen(row.Timing.Listen, index);
        };
        _scenePlayback.Failed += () => ShowError(new IOException("SongClip.Screenwriter.TimingPlaybackFailed"));
        IsVisibleChanged += (_, _) => { if (!IsVisible && _scenePlayback.Range is not null) _scenePlayback.Stop(); };
    }

    private void AddTimingUndo(WrapPanel commands)
    {
        _timingUndo = ButtonFor("TimingUndo", UndoTiming, "↶");
        commands.Children.Add(_timingUndo);
    }

    private void RefreshTimingUndo(SongClipScriptVersion? version, bool idle)
    {
        var canUndo = version?.Timing is { Previous.Length: > 0 };
        _timingUndo.Visibility = canUndo ? Visibility.Visible : Visibility.Collapsed;
        _timingUndo.IsEnabled = canUndo && idle && !HasUnsaved;
    }

    private SceneTimingRow BuildTimingRow(SongClipScriptVersion version, int scene)
    {
        var heading = new WrapPanel { VerticalAlignment = VerticalAlignment.Top };
        Button Command(string key, Action action, string? content = null)
        {
            var button = ButtonFor(key, action, content);
            AutomationProperties.SetAutomationId(button, $"SongClip.Screenwriter.{key}.{scene}");
            return button;
        }
        var start = Command("TimingStart", () => ChangeTiming(version, scene, SongClipTimingEdge.Start));
        var end = Command("TimingEnd", () => ChangeTiming(version, scene, SongClipTimingEdge.End));
        var listen = Command("TimingListen", () => Listen(version, scene), "▶");
        var review = Command("TimingReviewed", () => { _script.ReviewTiming(version, scene); Refresh(); }, "✓");
        var merge = Command("MergePrevious", () => MergeScenes(version, scene), "↑ ↓");
        listen.VerticalAlignment = review.VerticalAlignment = merge.VerticalAlignment = VerticalAlignment.Top;
        merge.Visibility = scene > 1 ? Visibility.Visible : Visibility.Collapsed;

        var clock = new Grid { VerticalAlignment = VerticalAlignment.Top };
        clock.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        clock.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        clock.RowDefinitions.Add(new() { Height = GridLength.Auto });
        clock.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Place(clock, new TextBlock { Text = $"{T("Scene")} {scene}  ·", FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 4, 0) }, 0);
        Place(clock, Row(start, new TextBlock { Text = "–", VerticalAlignment = VerticalAlignment.Center }, end), 1);
        var duration = new TextBlock { HorizontalAlignment = System.Windows.HorizontalAlignment.Center, Margin = new(0, 1, 0, 0) };
        duration.SetResourceReference(TextBlock.FontSizeProperty, "UiSmallFontSize");
        duration.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetAutomationId(duration, $"SongClip.Screenwriter.TimingDuration.{scene}");
        Grid.SetRow(duration, 1);
        Place(clock, duration, 1);
        heading.Children.Add(clock);
        heading.Children.Add(listen);
        heading.Children.Add(review);
        var lyrics = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(2, 0, 2, 5), FontSize = 14 };
        AutomationProperties.SetAutomationId(lyrics, $"SongClip.Screenwriter.TimingLyrics.{scene}");
        return new(heading, start, end, listen, review, merge, duration, lyrics);
    }

    private void RefreshTimingRow(SceneTimingRow row, SongClipScriptVersion version, SongClipMontageSlot slot, double duration, bool idle)
    {
        var editing = idle && version.Complete && !HasUnsaved;
        var marked = version.UnreviewedTiming.Contains(slot.Index);
        var dark = TryFindResource("WindowBackgroundBrush") is not SolidColorBrush background
            || .2126 * background.Color.R + .7152 * background.Color.G + .0722 * background.Color.B < 128;
        SetTime(row.Start, slot.StartSeconds, "TimingStart", editing && slot.StartSeconds > 0);
        SetTime(row.End, slot.EndSeconds, "TimingEnd", editing && slot.EndSeconds < duration);
        var culture = CultureInfo.GetCultureInfo(RussianInterface ? "ru-RU" : "en-US");
        row.Duration.Text = string.Format(culture, T("TimingDuration"), slot.DurationSeconds);
        row.Listen.IsEnabled = !string.IsNullOrWhiteSpace(_script.Attempt.Song);
        row.Merge.IsEnabled = editing && slot.Index > 1;
        RefreshListen(row.Listen, slot.Index);
        row.Review.Visibility = marked ? Visibility.Visible : Visibility.Collapsed;
        row.Lyrics.Foreground = dark ? Brushes.LightGreen : Brushes.DarkGreen;
        var lyrics = string.Join('\n', SongClipSceneTiming.Lines(_script.Lyrics, slot));
        if (row.Lyrics.Text != lyrics) row.Lyrics.Text = lyrics;
        row.Lyrics.Visibility = lyrics.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        void SetTime(Button button, double seconds, string key, bool enabled)
        {
            var stamp = TimingStamp(seconds);
            button.Content = stamp;
            button.IsEnabled = enabled;
            AutomationProperties.SetName(button, $"{T(key)} · {T("Scene")} {slot.Index} · {stamp}");
            if (marked) button.Foreground = dark ? Brushes.LightCoral : Brushes.Firebrick;
            else button.SetResourceReference(Button.ForegroundProperty, "TextPrimaryBrush");
        }
    }

    private void RefreshListen(Button button, int scene)
    {
        var playing = _scenePlayback.Range?.Index == scene && _scenePlayback.Playing;
        button.Content = playing ? "⏸" : "▶";
        var label = T(playing ? "TimingPauseAudio" : "TimingListen");
        button.ToolTip = label;
        AutomationProperties.SetName(button, $"{label} · {T("Scene")} {scene}");
    }

    private void Listen(SongClipScriptVersion version, int scene)
    {
        if (_script.State is not { } state || state.Selected != version) return;
        _scenePlayback.Toggle(_script.ResolveSong(), version.Slots(state.Analysis)[scene - 1]);
    }

    private bool CanEditTiming(SongClipScriptVersion version) =>
        !_busy && Operation is null && !HasUnsaved && version.Complete && _script.State?.Selected == version;

    private void ChangeTiming(SongClipScriptVersion version, int scene, SongClipTimingEdge edge)
    {
        if (!CanEditTiming(version) || Window.GetWindow(this) is not { } owner) return;
        var analysis = _script.State!.Analysis;
        var slots = version.Slots(analysis);
        var slot = slots[scene - 1];
        var current = Boundary(slot, edge);
        var label = T(edge == SongClipTimingEdge.Start ? "TimingStart" : "TimingEnd");
        var window = SongClipScreenwriterUi.Dialog(owner, $"{T("Scene")} {scene} · {label}", 570);
        AutomationProperties.SetAutomationId(window, "SongClip.Screenwriter.TimingDialog");
        var content = new StackPanel { Margin = new(16) };
        var input = new TextBox { Text = TimingStamp(current, milliseconds: true), MinWidth = 144, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(input, "SongClip.Screenwriter.TimingInput");
        AutomationProperties.SetName(input, label);
        var back = ButtonFor("TimingFrameBack", () => Step(-1), "−");
        var forward = ButtonFor("TimingFrameForward", () => Step(1), "+");
        content.Children.Add(Row(input, back, forward));
        var preview = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 9, 0, 10) };
        AutomationProperties.SetAutomationId(preview, "SongClip.Screenwriter.TimingPreview");
        content.Children.Add(new ScrollViewer { Content = preview, MaxHeight = 210, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var apply = PromptDialogUi.Button(T("TimingApply"), () => window.DialogResult = true, primary: true);
        apply.IsDefault = true;
        AutomationProperties.SetAutomationId(apply, "SongClip.Screenwriter.TimingApply");
        var cancel = PromptDialogUi.Button(T("Cancel"), () => window.DialogResult = false);
        cancel.IsCancel = true;
        content.Children.Add(Row(apply, cancel));
        window.Content = content;
        SongClipTimingChange? selected = null;
        input.TextChanged += (_, _) => Preview();
        window.ContentRendered += (_, _) => { input.Focus(); input.SelectAll(); };
        Preview();
        if (window.ShowDialog() != true || selected is not { Changed: true } change || !CanEditTiming(version)) return;
        _script.ApplyTiming(version, change);
        TimingSaved(version, "TimingSaved");

        void Step(int direction)
        {
            var start = TryTimingSeconds(input.Text, out var seconds) ? seconds : current;
            var lastFrame = Math.Ceiling(analysis.DurationSeconds * analysis.Fps);
            var frame = Math.Clamp(Math.Round(start * analysis.Fps) + direction, 0, lastFrame);
            input.Text = TimingStamp(Math.Min(analysis.DurationSeconds, frame / analysis.Fps), milliseconds: true);
        }

        void Preview()
        {
            selected = null;
            if (TryTimingSeconds(input.Text, out var seconds))
                try { selected = SongClipSceneTiming.Plan(analysis, slots, scene, edge, seconds); }
                catch (InvalidDataException) { }
            apply.IsEnabled = selected?.Changed == true;
            if (selected is not { } proposal)
            {
                preview.Text = T("TimingInvalid");
                return;
            }
            var changed = proposal.After.Zip(proposal.Before, (after, before) => (after, before))
                .Where(pair => pair.after != pair.before).ToArray();
            var reassigned = changed.Where(pair => !SongClipSceneTiming.Lines(_script.Lyrics, pair.after)
                    .SequenceEqual(SongClipSceneTiming.Lines(_script.Lyrics, pair.before)))
                .Select(pair => pair.after.Index).ToArray();
            var messages = new List<string>
            {
                string.Format(T("TimingEffective"), TimingStamp(Boundary(proposal.After[scene - 1], edge))),
                string.Format(T("TimingShifted"), proposal.ShiftedScenes.Length)
            };
            if (changed.Length > 0 && proposal.ShiftedScenes.Length == 0)
                messages.Add(string.Format(T("TimingLocalScenes"), string.Join(", ", changed.Select(pair => pair.after.Index))));
            messages.Add(reassigned.Length == 0 ? T("TimingSameLyrics")
                : string.Format(T("TimingChangedLyrics"), string.Join(", ", reassigned)));
            if (proposal.Limited) messages.Add(T("TimingLimited"));
            preview.Text = string.Join('\n', messages);
        }
    }

    private void UndoTiming()
    {
        if (_script.State?.Selected is not { } version || !CanEditTiming(version)) return;
        _script.UndoTiming(version);
        TimingSaved(version, "TimingUndone");
    }

    private void TimingSaved(SongClipScriptVersion version, string key)
    {
        if (_scenePlayback.Range is { } audible)
            _scenePlayback.UpdateRange(version.Slots(_script.State!.Analysis)[audible.Index - 1]);
        _status.Text = T(key);
        Append(_userLog, _status.Text);
        Refresh();
    }

    private static double Boundary(SongClipMontageSlot slot, SongClipTimingEdge edge) =>
        edge == SongClipTimingEdge.Start ? slot.StartSeconds : slot.EndSeconds;

    private static string TimingStamp(double seconds, bool milliseconds = false) =>
        TimeSpan.FromSeconds(seconds).ToString(milliseconds ? @"h\:mm\:ss\.fff" : @"h\:mm\:ss\.ff", CultureInfo.InvariantCulture);

    private static bool TryTimingSeconds(string input, out double seconds)
    {
        var parts = input.Trim().Replace(',', '.').Split(':');
        if (!double.TryParse(parts[^1], NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out seconds) || !double.IsFinite(seconds)) return false;
        if (parts.Length == 1) return true;
        if (parts.Length > 3 || seconds is < 0 or >= 60 || !int.TryParse(parts[^2], NumberStyles.None,
            CultureInfo.InvariantCulture, out var minutes)) return false;
        seconds += minutes * 60d;
        if (parts.Length == 2) return true;
        if (minutes >= 60 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var hours)) return false;
        seconds += hours * 3600d;
        return true;
    }
}
