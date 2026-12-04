using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;

namespace AIHub.Controls;

public sealed class MusicPerformerEditorWindow : Window
{
    public MusicPerformer? Result { get; private set; }
    public MusicPerformerEditorWindow(Func<string, string> l, IReadOnlyList<MusicPerformer> others, MusicPerformer? current = null)
    {
        string L(string key) => l("Music.Wishes." + key);
        MusicWishUi.PrepareWindow(this, L(current is null ? "NewPerformer" : "Edit"), "Music.Performer.Editor");
        var name = new TextBox { Text = current?.Name ?? "" };
        var fields = new MusicPerformerFields(l, current);
        var dock = new DockPanel { Margin = new(18) }; var form = new StackPanel(); var error = MusicWishUi.Text("");
        error.Foreground = System.Windows.Media.Brushes.Red;
        var bottom = new StackPanel(); bottom.Children.Add(error);
        bottom.Children.Add(MusicWishUi.Footer(l, () =>
        {
            if (!MusicPreferences.ValidPerformerName(name.Text, others, current?.Id)) { error.Text = L("NameError"); name.Focus(); return; }
            Result = fields.Read(current?.Id ?? Guid.NewGuid().ToString("N"), name.Text); DialogResult = true;
        }, () => DialogResult = false));
        DockPanel.SetDock(bottom, Dock.Bottom); dock.Children.Add(bottom);
        form.Children.Add(MusicWishUi.Text(L("Name")));
        AutomationProperties.SetAutomationId(name, "Music.Performer.Name"); form.Children.Add(name);
        form.Children.Add(fields);
        dock.Children.Add(new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }); Content = dock;
    }
}

internal sealed class MusicPerformerFields : StackPanel
{
    private readonly TextBox _notes = new();
    private readonly ComboBox _voice, _range, _language;
    private readonly HashSet<string> _timbres, _delivery;
    internal event Action? Changed;

    internal MusicPerformerFields(Func<string, string> l, MusicPerformer? current)
    {
        string L(string key) => l("Music.Wishes." + key);
        _timbres = new(current?.Timbres ?? [], StringComparer.Ordinal);
        _delivery = new(current?.Delivery ?? [], StringComparer.Ordinal);
        var choices = new WrapPanel();
        _voice = Choice("voice", "Voice", current?.Voice ?? "");
        _range = Choice("range", "Range", current?.Range ?? "");
        _language = Choice("language", "Language", current?.Language ?? ""); Children.Add(choices);
        var properties = new Grid(); properties.ColumnDefinitions.Add(new()); properties.ColumnDefinitions.Add(new());
        AddChecks("timbre", "Timbre", _timbres, 0); AddChecks("delivery", "DeliveryHeading", _delivery, 1); Children.Add(properties);
        Children.Add(MusicWishUi.Text(L("Notes"))); _notes.Text = current?.Notes ?? "";
        _notes.AcceptsReturn = true; _notes.TextWrapping = TextWrapping.Wrap; _notes.MinHeight = 90;
        AutomationProperties.SetAutomationId(_notes, "Music.Performer.Notes"); Children.Add(_notes);
        _notes.TextChanged += (_, _) => Changed?.Invoke();
        ComboBox Choice(string category, string label, string selected)
        {
            var panel = new StackPanel { Width = 195, Margin = new(0, 0, 8, 8) }; panel.Children.Add(MusicWishUi.Text(L(label)));
            var items = new[] { new Pick("", L("Auto")) }.Concat(MusicWishCatalog.Group(category).Select(x => new Pick(x.Id, MusicWishCatalog.Label(x, l)))).ToArray();
            var combo = new ComboBox { ItemsSource = items, DisplayMemberPath = nameof(Pick.Label), SelectedValuePath = nameof(Pick.Id), SelectedValue = selected };
            AutomationProperties.SetAutomationId(combo, "Music.Performer." + label);
            combo.SelectionChanged += (_, _) => Changed?.Invoke();
            panel.Children.Add(combo); choices.Children.Add(panel); return combo;
        }
        void AddChecks(string category, string label, HashSet<string> selected, int column)
        {
            var panel = new StackPanel { Margin = new(0, 5, 12, 5) }; panel.Children.Add(MusicWishUi.Text(L(label), true));
            foreach (var choice in MusicWishCatalog.Group(category))
                panel.Children.Add(MusicWishUi.Check(MusicWishCatalog.Label(choice, l), selected.Contains(choice.Id),
                    value => { if (value) selected.Add(choice.Id); else selected.Remove(choice.Id); Changed?.Invoke(); }));
            Grid.SetColumn(panel, column); properties.Children.Add(panel);
        }
    }

    internal MusicPerformer Read(string id, string name) =>
        new(id, name.Trim(), Value(_voice), Value(_range), Value(_language),
            _timbres.Order().ToArray(), _delivery.Order().ToArray(), _notes.Text.Trim());

    private static string Value(ComboBox box) => box.SelectedValue as string ?? "";
    private sealed record Pick(string Id, string Label);
}
