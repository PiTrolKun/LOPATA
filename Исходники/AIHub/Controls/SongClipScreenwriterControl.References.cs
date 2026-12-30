using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Models;
using System.Text.Json;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Image = System.Windows.Controls.Image;

namespace AIHub.Controls;

internal sealed partial class SongClipScreenwriterControl
{
    private const string ReferencePrefix = "SongClip.Screenwriter.References.";
    private sealed record SceneReferenceRow(DockPanel Panel, Button Manage, TextBlock Summary, Button Repair);

    private SceneReferenceRow BuildReferenceRow(SongClipScriptVersion version, int scene)
    {
        var panel = new DockPanel { Margin = new(0, 0, 0, 4) };
        var button = ButtonFor("ManageReferences", () => ManageReferences(version, scene));
        AutomationProperties.SetAutomationId(button, $"SongClip.Screenwriter.ManageReferences.{scene}");
        AutomationProperties.SetName(button, $"{T("ManageReferences")} · {T("Scene")} {scene}");
        var summary = MusicWishUi.Text("");
        summary.VerticalAlignment = VerticalAlignment.Center;
        summary.ToolTip = T("ReferenceHelp");
        AutomationProperties.SetAutomationId(summary, ReferencePrefix + scene);
        DockPanel.SetDock(button, Dock.Right);
        panel.Children.Add(button);
        var repair = ButtonFor("RepairLabels", () => PreviewLabelRepair(version, scene));
        AutomationProperties.SetAutomationId(repair, $"SongClip.Screenwriter.RepairLabels.{scene}");
        DockPanel.SetDock(repair, Dock.Right);
        panel.Children.Add(repair);
        panel.Children.Add(summary);
        return new(panel, button, summary, repair);
    }

    private void PreviewLabelRepair(SongClipScriptVersion version, int scene)
    {
        if (!ReferencesReady(version) || _drafts.ContainsKey((version.Id, scene))) return;
        try
        {
            var before = version.Scenes[scene - 1].Current;
            if (SongClipSubjectSyntax.Suggest(version, scene) is not { } after)
            {
                SongClipSubjectSyntax.Check(before.Text, scene);
                return;
            }
            if (System.Windows.MessageBox.Show(Window.GetWindow(this),
                    string.Format(T("RepairPreview"), scene, before.Text, after.Text), T("RepairLabels"),
                    MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
                return;
            _script.SaveRevisions(version, [(scene, after)]);
            _status.Text = string.Format(T("LabelsRepaired"), scene);
            Append(_userLog, _status.Text);
            Refresh();
        }
        catch (Exception error) { ShowError(error); }
    }

    private string PictureName(int number)
    {
        if (_script.Attempt.References?.ElementAtOrDefault(number - 1) is not { } picture)
            return string.Format(T("PictureMissing"), number);
        var role = _l("SongClip.DirRef.Category." + (picture.Direction?.Category ?? picture.Kind));
        var name = picture.Direction?.Name.Trim();
        return string.Format(T("PictureName"), number, string.IsNullOrEmpty(name) ? role : $"{name} ({role})");
    }

    private void RefreshReferenceRow(SceneReferenceRow row, SongClipMontageShot shot, bool ready)
    {
        var photos = shot.ReferenceIndices.Length == 0 ? T("ReferencesEmpty") :
            string.Format(T("ReferencesForH3"), string.Join("   ·   ", shot.ReferenceIndices.Select(PictureName)));
        row.Summary.Text = photos + "   ·   " + T(shot.PerformerVisible ? "PerformerVisible" : "PerformerOffscreen");
        row.Manage.IsEnabled = ready;
    }

    private bool ReferencesReady(SongClipScriptVersion version)
    {
        if (_busy || !_script.CanManageReferences(version)) return false;
        if (Operation is not { } job) return true;
        return !version.Complete && CanLeaveJob(job) && job is { Input.ValueKind: JsonValueKind.Object }
            && job.Input.TryGetProperty(nameof(SongClipScriptJob.Version), out var id)
            && id.ValueKind == JsonValueKind.String && id.GetString() == version.Id;
    }

    private void ManageReferences(SongClipScriptVersion version, int scene)
    {
        if (!ReferencesReady(version)) return;
        var dialog = ReferenceDialog(version, scene);
        if (Window.GetWindow(this) is { } owner) dialog.Owner = owner;
        if (dialog.ShowDialog() == true)
        {
            _status.Text = string.Format(T("ReferencesSaved"), scene) + ChangedLinks(version, scene);
            Append(_userLog, _status.Text);
            Refresh();
        }
    }

    internal Window ReferenceDialog(SongClipScriptVersion version, int scene)
    {
        var shot = version.CurrentShot(scene);
        var pictures = _script.Attempt.References ?? [];
        var dialog = new Window();
        MusicWishUi.PrepareWindow(dialog, $"{T("ManageReferences")} · {T("Scene")} {scene}", ReferencePrefix + "Window",
            Math.Min(710, SystemParameters.WorkArea.Width * .92));
        dialog.Height = Math.Min(420 + 100 * pictures.Length, SystemParameters.WorkArea.Height * .92);
        var panel = new DockPanel { Margin = new(16) };
        var footer = new StackPanel();
        var error = MusicWishUi.Text("");
        error.Visibility = Visibility.Collapsed;
        error.FontWeight = FontWeights.SemiBold;
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        AutomationProperties.SetAutomationId(error, ReferencePrefix + "Error");
        footer.Children.Add(error);
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(footer);

        var body = new StackPanel { Margin = new(0, 0, 8, 0) };
        body.Children.Add(MusicWishUi.Text(T("ReferenceHelp")));
        body.Children.Add(MusicWishUi.Text(T("ReferenceCutHelp")));
        var visible = Choice("Visible", T("PerformerVisible"), shot.PerformerVisible);
        body.Children.Add(visible);
        body.Children.Add(MusicWishUi.Text(T(pictures.Length > 0 ? "ReferenceChoices" : "NoProjectReferences"), true));
        var choices = new List<CheckBox>();
        for (var i = 0; i < pictures.Length; i++)
        {
            var number = i + 1;
            var photo = pictures[i];
            var item = new DockPanel { Margin = new(0, 5, 0, 5) };
            var preview = new Image { Width = 96, Height = 80, Margin = new(0, 0, 12, 0) };
            SongClipDirectionReferenceWindow.TryPreview(preview, _script.ResolveReference(photo));
            item.Children.Add(preview);
            var fields = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var check = Choice($"Picture.{number}", PictureName(number), shot.ReferenceIndices.Contains(number));
            choices.Add(check);
            fields.Children.Add(check);
            if (!string.IsNullOrWhiteSpace(photo.Description)) fields.Children.Add(MusicWishUi.Text(photo.Description));
            item.Children.Add(fields);
            body.Children.Add(item);
        }

        var apply = MusicWishUi.Button(T("ApplyReferences"), ReferencePrefix + "Apply", () =>
        {
            try
            {
                if (!ReferencesReady(version)) throw new InvalidOperationException("SongClip.PlanNotReady");
                var selected = choices.Select((choice, i) => choice.IsChecked == true ? i + 1 : 0).Where(i => i > 0).ToArray();
                var draft = _drafts.GetValueOrDefault((version.Id, scene))?.Text;
                var changed = _script.SaveSceneReferences(version, scene, selected, visible.IsChecked == true, draft);
                dialog.DialogResult = changed;
            }
            catch (Exception ex)
            {
                _script.History(version)?.Record(SongClipWriterJournal.Action.SaveFailed, scene,
                    issue: ex.Data[nameof(SongClipReferenceIssue)] as SongClipReferenceIssue);
                error.Text = DescribeError(ex);
                error.Visibility = Visibility.Visible;
            }
        });
        var cancel = MusicWishUi.Button(T("Cancel"), ReferencePrefix + "Cancel", () =>
        {
            _script.History(version)?.Record(SongClipWriterJournal.Action.CancelEdit, scene);
            dialog.DialogResult = false;
        });
        cancel.IsCancel = true;
        var buttons = new WrapPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        buttons.Children.Add(apply);
        buttons.Children.Add(cancel);
        footer.Children.Add(buttons);
        panel.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Content = panel;
        return dialog;

        CheckBox Choice(string id, string label, bool value)
        {
            var box = MusicWishUi.Check(label, value, _ => error.Visibility = Visibility.Collapsed);
            AutomationProperties.SetName(box, label);
            AutomationProperties.SetAutomationId(box, ReferencePrefix + id);
            return box;
        }
    }
}
