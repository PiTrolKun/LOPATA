using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.SongClip;
using ComboBox = System.Windows.Controls.ComboBox;

namespace AIHub.Controls;

internal sealed partial class SongClipDirectionReferenceWindow
{
    private readonly Dictionary<string, (ComboBox Box, DockPanel Row)> _traits = new();
    private DockPanel _groupRow = null!;
    private ComboBox _groupPart = null!;

    private string? GroupPart => Code(_layout) == "group" && Code(_groupPart) != "all" ? Code(_groupPart) : null;

    private void AddGroupPart(StackPanel parent)
    {
        _groupPart = Choice("GroupPart", SongClipDirectionTraits.GroupParts, _initial.GroupPart ?? "all");
        _groupPart.SelectionChanged += (_, _) => Refresh();
        _groupRow = Row("GroupPart", _groupPart);
        parent.Children.Add(_groupRow);
    }

    private void AddTraits(StackPanel parent)
    {
        var list = new StackPanel();
        list.Children.Add(MusicWishUi.Text(L("TraitsHint")));
        var expander = new Expander { Header = L("Traits"), Content = list, Margin = new(0, 8, 0, 8) };
        expander.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(expander, Prefix + "Traits");
        foreach (var name in SongClipDirectionTraits.Names.Keys)
        {
            var key = "Trait." + name;
            var box = Choice(key, SongClipDirectionTraits.Levels, _initial.Traits?.Values.GetValueOrDefault(name) ?? "inherit");
            var row = Row(key, box);
            _traits.Add(name, (box, row));
            list.Children.Add(row);
        }
        parent.Children.Add(expander);
    }

    private void RefreshTraits(string category, string layout)
    {
        _groupRow.Visibility = layout == "group" ? Visibility.Visible : Visibility.Collapsed;
        var included = SongClipDirectionTraits.For(category);
        foreach (var (key, value) in _traits)
            value.Row.Visibility = included.Contains(key) ? Visibility.Visible : Visibility.Collapsed;
    }

    private SongClipDirectionTraits? SelectedTraits(string category)
        => SongClipDirectionTraits.From(SongClipDirectionTraits.For(category)
            .Where(name => Code(_traits[name].Box) != "inherit")
            .ToDictionary(name => name, name => Code(_traits[name].Box)));
}
