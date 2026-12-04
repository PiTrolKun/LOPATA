using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AIHub.Services.Characters;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;

namespace AIHub.Controls.Characters;

internal sealed class CharacterPickerWindow : Window
{
    private readonly CharacterLibrary _library;
    private readonly Func<string, string> _localize;
    private readonly Func<string, string?[]>? _existing;
    private readonly bool _mainOnly;
    private readonly ListBox _people = new() { DisplayMemberPath = "Performer.Name", Width = 200 };
    private readonly StackPanel _preview = new() { Margin = new(12, 0, 0, 0) };
    private readonly Button _apply;
    private readonly List<(CharacterImage Image, CheckBox? Choose)> _visible = [];
    internal CharacterSelection? Selection { get; private set; }

    internal static CharacterSelection? Pick(Window? owner, Func<string, string> l, Func<string, string?[]>? existing = null,
        bool mainOnly = false, CharacterLibrary? library = null)
    {
        var picker = new CharacterPickerWindow(l, library ?? CharacterLibrary.Default, existing, mainOnly);
        if (owner is not null) picker.Owner = owner;
        return picker.ShowDialog() == true ? picker.Selection : null;
    }

    internal CharacterPickerWindow(Func<string, string> l, CharacterLibrary library, Func<string, string?[]>? existing, bool mainOnly)
    {
        _library = library; _localize = l; _existing = existing; _mainOnly = mainOnly;
        MusicWishUi.PrepareWindow(this, T("Pick"), "Characters.Picker", 910);
        var root = new DockPanel { Margin = new(14) }; Content = root;
        var footer = new DockPanel();
        var manage = MusicWishUi.Button(T("Title"), "Characters.Manage",
            () => { new CharacterLibraryWindow(l, library) { Owner = this }.ShowDialog(); Load(); });
        DockPanel.SetDock(manage, Dock.Left); footer.Children.Add(manage);
        var buttons = MusicWishUi.Footer(l, Apply, () => DialogResult = false);
        _apply = (Button)buttons.Children[0];
        _apply.Content = T("Add");
        AutomationProperties.SetAutomationId(_apply, "Characters.Apply");
        footer.Children.Add(buttons); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        _people.SetResourceReference(StyleProperty, "SettingsListBoxStyle");
        DockPanel.SetDock(_people, Dock.Left); root.Children.Add(_people);
        AutomationProperties.SetAutomationId(_people, "Characters.PickList");
        root.Children.Add(new ScrollViewer { Content = _preview, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _people.SelectionChanged += (_, _) => ShowCard();
        Load();
    }

    private string T(string key) => _localize("Characters." + key);

    private void Load()
    {
        var id = (_people.SelectedItem as CharacterCard)?.Id;
        try
        {
            var cards = _library.List();
            _people.ItemsSource = cards;
            _people.SelectedItem = cards.FirstOrDefault(card => card.Id == id) ?? cards.FirstOrDefault();
            ShowCard();
        }
        catch (Exception error) when (CharacterLibraryWindow.Expected(error))
        {
            _preview.Children.Clear();
            _preview.Children.Add(MusicWishUi.Text(T("Error")));
            _apply.IsEnabled = false;
        }
    }

    private void ShowCard()
    {
        _visible.Clear();
        _preview.Children.Clear();
        _apply.IsEnabled = false;
        if (_people.SelectedItem is not CharacterCard card) { _preview.Children.Add(MusicWishUi.Text(T("Empty"))); return; }
        _preview.Children.Add(MusicWishUi.Text(card.Performer.Name, true));
        if (_existing is null)
        {
            _preview.Children.Add(CharacterLibraryWindow.Picture(_library.ImagePath(card.Main), 240));
            _apply.IsEnabled = true;
            return;
        }

        var existing = _existing(card.Id);
        var already = existing.Length > 0;
        if (already) _preview.Children.Add(MusicWishUi.Text(T(_mainOnly ? "AlreadySingle" : "Already"), true));
        var candidates = CharacterSelection.Available(card, existing, already).Where(image => !_mainOnly || image.Id == card.Main.Id);
        var extras = new UniformGrid { Columns = 3 };
        foreach (var image in candidates)
        {
            var tile = new StackPanel { Margin = new(4) };
            var main = image.Id == card.Main.Id && !already;
            var preview = CharacterLibraryWindow.Picture(_library.ImagePath(image), main ? 220 : 135);
            tile.Children.Add(preview);
            tile.Children.Add(MusicWishUi.Text(new CharacterSelection(card, []).Description(image, _localize)));
            if (main)
            {
                _visible.Add((image, null));
                _preview.Children.Add(tile);
            }
            else
            {
                var checkbox = MusicWishUi.Check(T("Include"), false, _ => RefreshApply());
                AutomationProperties.SetAutomationId(checkbox, "Characters.Include." + image.Id);
                _visible.Add((image, checkbox));
                tile.Children.Add(checkbox);
                extras.Children.Add(tile);
            }
        }
        if (extras.Children.Count > 0) _preview.Children.Add(extras);
        RefreshApply();
    }

    private void RefreshApply() => _apply.IsEnabled = _visible.Any(item => item.Choose is null || item.Choose.IsChecked == true);

    private void Apply()
    {
        if (_people.SelectedItem is not CharacterCard card) return;
        Selection = new(card, _visible.Where(item => item.Choose is null || item.Choose.IsChecked == true).Select(item => item.Image).ToArray());
        DialogResult = true;
    }
}
