using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.VideoEditor;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls.VideoEditor;

internal sealed partial class VideoEditorWindow
{
    private Button? _glDraftButton;

    private FrameworkElement BuildGlDraft()
    {
        _glDraftButton = B("RenderGlDraft", () => Safe(ApplyGlDraftAsync));
        _glDraftButton.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        UpdateGlDraft();
        return _glDraftButton;
    }

    private void UpdateGlDraft()
    {
        if (_glDraftButton is not null)
            _glDraftButton.Visibility = Project.GlTransitionDraft is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task ApplyGlDraftAsync()
    {
        if (_busy) { _status.Text = T("Busy"); return; }
        if (Project.GlTransitionDraft is not { } draft) return;
        var cut = VideoGlTransitions.Resolve(Project, draft);
        await ApplyGlTransitionAsync(draft, cut);
    }

    private async Task ChooseGlTransitionAsync()
    {
        if (_busy) { _status.Text = T("Busy"); return; }
        var existing = Selected(Project)?.GlTransition;
        var cuts = VideoGlTransitions.Cuts(Project).Where(cut => !cut.Track.Locked).ToArray();
        var selected = _timeline.Selection.Roots.Where(item => !item.Subtitle).Select(item => item.Id).ToHashSet();
        var candidates = existing is not null
            ? cuts.Where(cut => cut.Left.Id == existing.LeftId && cut.Right.Id == existing.RightId).ToArray()
            : cuts.Where(cut => selected.Contains(cut.Left.Id) && selected.Contains(cut.Right.Id)).ToArray();
        if (existing is null && candidates.Length == 0)
            candidates = cuts.Where(cut => Math.Abs(cut.At - _position) <= Math.Max(1 / Project.Fps, .05)).ToArray();
        if (candidates.Length != 1) { _status.Text = T("GlSelectCut"); return; }
        var position = candidates[0].At;
        var current = Project.Tracks.SelectMany(track => track.Clips).FirstOrDefault(clip =>
            clip.GlTransition is { } effect && effect.LeftId == candidates[0].Left.Id && effect.RightId == candidates[0].Right.Id);

        var window = new Window { Owner = this, Title = T("GlTransition"), Width = 440, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize };
        window.Resources.MergedDictionaries.Add(Resources);
        window.SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        window.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var panel = new StackPanel { Margin = new(18) };
        window.Content = panel;
        panel.Children.Add(new TextBlock { Text = string.Format(T("GlAtCut"), VideoExport.N(position)), Margin = new(0, 0, 0, 8) });
        var presets = new ComboBox
        {
            ItemsSource = VideoGlTransitions.Presets.Select(value => new KeyValuePair<string, string>(value, T("GlPreset." + value))).ToArray(),
            DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = current?.GlTransition?.Preset ?? "Fade"
        };
        AutomationProperties.SetAutomationId(presets, "VideoEditor.GlPreset");
        panel.Children.Add(presets);
        var motionHint = new TextBlock { Text = T("MotionHint"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0) };
        panel.Children.Add(motionHint);
        panel.Children.Add(new TextBlock { Text = T("Duration"), Margin = new(0, 8, 0, 4) });
        var defaultDuration = VideoExport.N(current?.Duration ?? .6);
        var duration = new TextBox { Text = defaultDuration, MinHeight = 28, Margin = new(0, 0, 0, 8) };
        AutomationProperties.SetAutomationId(duration, "VideoEditor.GlDuration");
        panel.Children.Add(duration);
        void UpdatePreset()
        {
            var motion = Equals(presets.SelectedValue, VideoMotionSmoothing.Preset);
            motionHint.Visibility = motion ? Visibility.Visible : Visibility.Collapsed;
            if (current is not null || duration.Text != defaultDuration) return;
            defaultDuration = VideoExport.N(motion ? .24 : .6);
            duration.Text = defaultDuration;
        }
        presets.SelectionChanged += (_, _) => UpdatePreset();
        UpdatePreset();
        panel.Children.Add(B("Apply", () => window.DialogResult = true));
        if (window.ShowDialog() != true || presets.SelectedValue is not string preset) return;
        await ApplyGlTransitionAsync(new(preset, position, Number(duration.Text)), candidates[0]);
    }

    private async Task ApplyGlTransitionAsync(VideoGlTransitionDraft draft, VideoCut cut)
    {
        await RunWorkAsync("gl-transition", glTransition: new(draft, T("GlTrack"), cut.Left.Id, cut.Right.Id));
    }
}
