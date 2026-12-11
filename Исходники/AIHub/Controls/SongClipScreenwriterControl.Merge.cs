using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using AIHub.Services.SongClip;

namespace AIHub.Controls;

internal sealed partial class SongClipScreenwriterControl
{
    private void MergeScenes(SongClipScriptVersion version, int scene)
    {
        if (!CanEditTiming(version) || Window.GetWindow(this) is not { } owner) return;
        var choice = PickMergeDescription(owner);
        if (choice is not { } description || !CanEditTiming(version)) return;

        var merged = _script.MergePrevious(version, scene, description);
        if (_scenePlayback.Range is { } audible)
        {
            var joined = merged.Scenes.Count < version.Scenes.Count;
            var index = joined && audible.Index >= scene ? audible.Index - 1 : audible.Index;
            _scenePlayback.UpdateRange(merged.Slots(_script.State!.Analysis)[index - 1]);
        }
        _status.Text = T("MergeSaved");
        Append(_userLog, _status.Text);
        Refresh(preserveScenePlayback: true);
        _rows[scene - 1].Panel.BringIntoView();
    }

    private SongClipMergeDescription? PickMergeDescription(Window owner)
    {
        var window = SongClipScreenwriterUi.Dialog(owner, T("MergeTitle"), 420);
        AutomationProperties.SetAutomationId(window, "SongClip.Screenwriter.MergeDialog");
        var panel = new StackPanel { Margin = new(18) };
        var question = new TextBlock { Text = T("MergeQuestion"), Margin = new(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(question, "SongClip.Screenwriter.MergeQuestion");
        panel.Children.Add(question);
        SongClipMergeDescription? selected = null;
        panel.Children.Add(Row(Answer("MergeFirst", SongClipMergeDescription.First),
            Answer("MergeSecond", SongClipMergeDescription.Second), Answer("MergeBoth", SongClipMergeDescription.Both)));
        window.Content = panel;
        window.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            window.DialogResult = false;
        };
        return window.ShowDialog() == true ? selected : null;

        System.Windows.Controls.Button Answer(string key, SongClipMergeDescription choice)
        {
            var button = PromptDialogUi.Button(T(key), () => { selected = choice; window.DialogResult = true; });
            AutomationProperties.SetAutomationId(button, "SongClip.Screenwriter." + key);
            return button;
        }
    }
}
