using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

internal sealed partial class SongClipScreenwriterControl
{
    private TextBox? _storyEditor;
    private Button? _confirmStory;
    private Button? _saveStory;

    private string DirectionText(string key) => _l("SongClip.Direction." + key);
    private bool StoryChanged => _storyEditor is { } editor && _script.PendingStory is { } story
        && NormalizeDraft(editor.Text) != NormalizeDraft(story.Text);
    private static string NormalizeDraft(string text) => text.ReplaceLineEndings("\n");

    private void RefreshStoryReview(bool idle)
    {
        if (_script.PendingStory is not { } pending)
        {
            if (_storyEditor is not null)
            {
                _storyEditor = null;
                _confirmStory = _saveStory = null;
                _scenes.Children.Clear();
            }
            return;
        }
        _regenerate.IsEnabled = false;
        if (_storyEditor is null)
        {
            _scenes.Children.Clear();
            _scenes.Children.Add(new TextBlock
            {
                Text = DirectionText("Review"), FontWeight = FontWeights.SemiBold, FontSize = 22,
                Margin = new(8, 8, 8, 4)
            });
            _scenes.Children.Add(new TextBlock
            {
                Text = DirectionText("ReviewHint"), TextWrapping = TextWrapping.Wrap, Margin = new(8, 2, 8, 8)
            });
            var editor = _storyEditor = new TextBox
            {
                Text = pending.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                MinHeight = 210, MaxHeight = 540, FontSize = 16, Padding = new(10), Margin = new(8),
                MaxLength = SongClipDirectionStory.Limit, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            AutomationProperties.SetAutomationId(editor, "SongClip.Direction.Story");
            AutomationProperties.SetName(editor, DirectionText("Review"));
            _scenes.Children.Add(editor);
            var save = _saveStory = new Button { Content = DirectionText("Later"), Margin = new(8), Padding = new(12, 6, 12, 6) };
            var confirm = _confirmStory = new Button { Content = DirectionText("Confirm"), Margin = new(8), Padding = new(12, 6, 12, 6) };
            AutomationProperties.SetAutomationId(save, "SongClip.Direction.Save");
            AutomationProperties.SetAutomationId(confirm, "SongClip.Direction.Confirm");
            editor.TextChanged += (_, _) =>
            {
                confirm.IsEnabled = !_busy && !string.IsNullOrWhiteSpace(editor.Text);
                save.IsEnabled = !_busy && StoryChanged;
            };
            save.Click += (_, _) =>
            {
                try { _script.SaveStory(editor.Text, false); save.IsEnabled = false; _status.Text = DirectionText("Pending"); }
                catch (Exception ex) { ShowError(ex); }
            };
            confirm.Click += async (_, _) =>
            {
                if (_busy || Operation is not null || string.IsNullOrWhiteSpace(editor.Text)) return;
                try
                {
                    _script.SaveStory(editor.Text, true);
                    Refresh();
                    await ExecuteAsync(FullJob());
                }
                catch (Exception ex) { ShowError(ex); }
            };
            var buttons = new WrapPanel();
            buttons.Children.Add(confirm);
            buttons.Children.Add(save);
            _scenes.Children.Add(buttons);
        }
        _storyEditor.IsReadOnly = !idle;
        _confirmStory!.IsEnabled = idle && !string.IsNullOrWhiteSpace(_storyEditor.Text);
        _saveStory!.IsEnabled = idle && StoryChanged;
    }
}
