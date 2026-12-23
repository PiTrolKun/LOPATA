using System.IO;
using System.Windows;
using System.Windows.Controls;
using AIHub.Services.SongClip;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

internal sealed partial class SongClipDirectionReferenceWindow
{
    private void Refresh()
    {
        var type = Code(_kind);
        var layout = Code(_layout);
        var role = Code(_role);
        var actor = SongClipDirectionReference.Participant(type);
        var one = SongClipDirectionReference.One(layout);
        _participants.Visibility = actor ? Visibility.Visible : Visibility.Collapsed;
        _lead.IsEnabled = type != "lead";
        RefreshTraits(type, layout);
        _gender.IsEnabled = _age.IsEnabled = layout is not ("group" or "kit" or "options") || GroupPart is not null;
        _sing.IsEnabled = !SongClipDirectionReference.Vocal(role);
        _play.IsEnabled = role != "instrument";
        _dance.IsEnabled = role != "dance";
        _views.IsEnabled = layout != "single";
        _subjects.IsEnabled = !one;
        if (!_views.IsEnabled && _views.Text != "1") _views.Text = "1";
        if (one && _subjects.Text != "1") _subjects.Text = "1";
        var parts = new List<string> { type.Length == 0 ? _l("SongClip.ReferenceUnspecified") : L("Category." + type), L("Layout." + layout) };
        if (_views.IsEnabled && !string.IsNullOrWhiteSpace(_views.Text)) parts.Add(string.Format(L("ViewsSummary"), _views.Text.Trim()));
        if (!one && !string.IsNullOrWhiteSpace(_subjects.Text)) parts.Add(string.Format(L("SubjectsSummary"), _subjects.Text.Trim()));
        if (GroupPart is not null) parts.Add(L("GroupPart." + GroupPart));
        if (actor) parts.Add(L(_sing.IsChecked == true ? "Sing" : "NoSing"));
        parts.Add(L("Fidelity." + Code(_strict)));
        _summary.Text = string.Join(" · ", parts);
        ClearIssue();
        _save.IsEnabled = type.Length > 0 && !string.IsNullOrWhiteSpace(_description.Text);
    }

    private static int? Number(TextBox field) =>
        string.IsNullOrWhiteSpace(field.Text) ? null : int.TryParse(field.Text, out var n) ? n : 0;

    private void ClearIssue()
    {
        _problem.Text = "";
        if (_invalidField is not { } field) return;
        field.ClearValue(BorderBrushProperty);
        field.ClearValue(BorderThicknessProperty);
        field.ClearValue(System.Windows.Automation.AutomationProperties.HelpTextProperty);
        _invalidField = null;
    }

    private void ShowIssue(TextBox field, string key)
    {
        ClearIssue();
        _invalidField = field;
        _problem.Text = L(key);
        System.Windows.Automation.AutomationProperties.SetHelpText(field, _problem.Text);
        field.BorderBrush = System.Windows.Media.Brushes.IndianRed;
        field.BorderThickness = new Thickness(2);
        _advanced.IsExpanded = true;
        UpdateLayout();
        field.Focus();
        field.SelectAll();
        field.BringIntoView();
    }

    private void Save()
    {
        var layout = Code(_layout);
        var views = Number(_views);
        var subjects = Number(_subjects);
        if (views < SongClipDirectionReference.MinViews(layout))
        {
            ShowIssue(_views, SongClipDirectionReference.MinViews(layout) == 2 ? "CheckViewsMany" : "CheckViews");
            return;
        }
        if (subjects < SongClipDirectionReference.MinSubjects(layout))
        {
            ShowIssue(_subjects, SongClipDirectionReference.MinSubjects(layout) == 2 ? "CheckSubjectsMany" : "CheckSubjects");
            return;
        }
        var category = Code(_kind);
        var actor = SongClipDirectionReference.Participant(category);
        var linked = Code(_identity);
        var id = linked.Length > 0 ? linked
            : _identity.Items.Cast<ComboBoxItem>().Skip(1).Any(item => (string)item.Tag == _initial.EntityId) ? "" : _initial.EntityId;
        var card = _initial with
        {
            EntityId = id, Category = category, Layout = layout, Fidelity = Code(_strict),
            GroupPart = GroupPart, Traits = SelectedTraits(category),
            Role = actor ? Code(_role) : "none", Name = _name.Text.Trim(),
            Gender = actor && _gender.IsEnabled ? Code(_gender) : "unspecified",
            Age = actor && _age.IsEnabled ? _age.Text.Trim() : "",
            Lead = actor && _lead.IsChecked == true, CanSing = actor && _sing.IsChecked == true,
            CanSpeak = actor && _speak.IsChecked == true, CanPlay = actor && _play.IsChecked == true,
            CanDance = actor && _dance.IsChecked == true, CanDuplicate = actor && _copies.IsChecked == true,
            Views = views, Subjects = subjects, CountInFrame = _count.Text.Trim(),
            Appearances = _appear.Text.Trim(), Rules = _rules.Text.Trim(), Notes = _notes.Text.Trim()
        };
        SongClipReference entry;
        try
        {
            entry = SongClipDirectionReference.Create(_source.File, _description.Text, card) with
                { CharacterId = _source.CharacterId, CharacterImageId = _source.CharacterImageId };
        }
        catch (InvalidDataException) { _problem.Text = L("Check"); return; }
        Analyze = false;
        if (SongClipDirectionReference.Active(entry) is null)
        {
            entry = entry with { Direction = entry.Direction! with { Reading = null } };
            var correctionOnly = entry.Description == _source.Description && _source.Direction is { } previous &&
                previous.Notes != card.Notes && previous with { Notes = card.Notes } == card;
            if (!correctionOnly)
            {
                var decision = AskAnalysis(_initial.Reading is not null);
                if (decision is null) return;
                Analyze = decision.Value;
            }
        }
        Saved = entry;
        DialogResult = true;
    }

    private bool? AskAnalysis(bool changed)
    {
        var question = new Window { Owner = this, ResizeMode = ResizeMode.CanResize };
        MusicWishUi.PrepareWindow(question, L("Question"), Prefix + "Ask", 590);
        question.MinHeight = 220;
        question.Height = Math.Min(345, SystemParameters.WorkArea.Height * .85);
        var panel = new StackPanel { Margin = new(18) };
        panel.Children.Add(MusicWishUi.Text(L("Question"), true));
        if (changed) panel.Children.Add(MusicWishUi.Text(L("Changed")));
        panel.Children.Add(MusicWishUi.Text(L("Explanation")));
        bool? result = null;
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new(0, 10, 0, 0) };
        foreach (var (name, value) in new (string, bool?)[] { ("Yes", true), ("No", false), ("Cancel", null) })
        {
            var button = MusicWishUi.Button(L(name), Prefix + name, () => { result = value; question.Close(); });
            button.Padding = new Thickness(12, 8, 12, 8);
            button.IsCancel = value is null;
            buttons.Children.Add(button);
        }
        panel.Children.Add(buttons);
        question.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        question.ShowDialog();
        return result;
    }
}
