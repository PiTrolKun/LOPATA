using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.Characters;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Image = System.Windows.Controls.Image;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls.Characters;

internal sealed class CharacterLibraryWindow : Window
{
    private readonly CharacterLibrary _library;
    private readonly Func<string, string> _localize;
    private readonly ListBox _people = new() { DisplayMemberPath = "Performer.Name", MinWidth = 160 };
    private readonly TextBox _name = new() { MaxLength = 120, FontSize = 21, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, MinWidth = 290 };
    private readonly Grid _editor = new();
    private readonly DockPanel _root = new() { Margin = new(14) };
    private readonly TextBlock _status = MusicWishUi.Text("");
    private readonly Button _save, _remove;
    private MusicPerformerFields _music = null!;
    private CharacterImage? _main;
    private readonly List<CharacterImage> _additional = [];
    private string? _id;
    private bool _saved, _dirty, _binding, _busy;

    internal CharacterLibraryWindow(Func<string, string> localize, CharacterLibrary? library = null)
    {
        _library = library ?? CharacterLibrary.Default;
        _localize = localize;
        MusicWishUi.PrepareWindow(this, T("Title"), "Characters.Library", 1420);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(820, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(900, Width);
        var navigation = new DockPanel { Width = 195, Margin = new(0, 0, 12, 0) };
        var actions = new DockPanel();
        _remove = Command("Remove", Remove, "Characters.Remove", "−");
        DockPanel.SetDock(_remove, Dock.Right); actions.Children.Add(_remove);
        var add = Command("New", New, "Characters.New", "+");
        DockPanel.SetDock(add, Dock.Right); actions.Children.Add(add);
        actions.Children.Add(MusicWishUi.Text(T("List"), true));
        DockPanel.SetDock(actions, Dock.Top); navigation.Children.Add(actions);
        _people.SetResourceReference(StyleProperty, "SettingsListBoxStyle");
        navigation.Children.Add(_people);
        AutomationProperties.SetAutomationId(_people, "Characters.List");
        DockPanel.SetDock(navigation, Dock.Left); _root.Children.Add(navigation);

        var body = new DockPanel();
        var footer = new DockPanel();
        _save = Command("Save", Save, "Characters.Save");
        _save.SetResourceReference(StyleProperty, "SettingsPrimaryActionStyle");
        DockPanel.SetDock(_save, Dock.Right); footer.Children.Add(_save);
        footer.Children.Add(_status);
        DockPanel.SetDock(footer, Dock.Bottom); body.Children.Add(footer);
        DockPanel.SetDock(_name, Dock.Top); body.Children.Add(_name);
        AutomationProperties.SetAutomationId(_name, "Characters.Name");
        AutomationProperties.SetName(_name, T("Name"));
        var viewport = new ScrollViewer { Content = _editor, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        viewport.SizeChanged += (_, _) => _editor.Width = Math.Max(815, viewport.ViewportWidth);
        body.Children.Add(viewport);
        _root.Children.Add(body); Content = _root;
        _people.SelectionChanged += (_, _) => Select();
        _name.TextChanged += (_, _) => Edited();
        Closing += (_, args) => args.Cancel = _busy || !CanLeave();
        Reload(null);
    }

    private string T(string key) => _localize("Characters." + key);
    private Button Command(string key, Action action, string id, string? content = null)
    {
        var button = MusicWishUi.Button(content ?? T(key), id, action);
        button.ToolTip = T(key);
        AutomationProperties.SetName(button, T(key));
        return button;
    }

    private void Reload(string? select)
    {
        try
        {
            var cards = _library.List();
            var next = cards.FirstOrDefault(card => card.Id == select) ?? cards.FirstOrDefault();
            _binding = true;
            _people.ItemsSource = cards;
            _people.SelectedItem = next;
            _binding = false;
            Load(next);
        }
        catch (Exception error) when (Expected(error)) { Fail(error); UpdateCommands(); }
    }

    private void Select()
    {
        if (_binding || _people.SelectedItem is not CharacterCard card) return;
        if (CanLeave()) { Load(card); return; }
        _binding = true;
        _people.SelectedItem = (_people.ItemsSource as CharacterCard[])?.FirstOrDefault(item => item.Id == _id);
        _binding = false;
    }

    private void New()
    {
        if (!CanLeave()) return;
        _people.SelectedItem = null;
        Load(null, create: true);
        _name.Focus();
    }

    private void Load(CharacterCard? card, bool create = false)
    {
        _binding = true;
        _id = card?.Id ?? (create ? Guid.NewGuid().ToString("N") : null);
        _name.Text = card?.Performer.Name ?? "";
        _main = card?.Main;
        _additional.Clear();
        _additional.AddRange(card?.Additional ?? []);
        _music = new(_localize, card?.Performer);
        _music.Changed += Edited;
        _saved = card is not null;
        _dirty = false;
        _status.Text = "";
        RenderEditor();
        _binding = false;
        UpdateCommands();
    }

    private void RenderEditor()
    {
        if (_music.Parent is ScrollViewer previous) previous.Content = null;
        _editor.Children.Clear();
        _editor.ColumnDefinitions.Clear();
        _name.Visibility = _id is null ? Visibility.Collapsed : Visibility.Visible;
        if (_id is null) { _editor.Children.Add(MusicWishUi.Text(T("Empty"))); return; }
        AddColumn("Music", _music, 300, 1.1);
        var main = new StackPanel();
        main.Children.Add(Command("ChooseMain", () => _ = ImportAsync(main: true), "Characters.ChooseMain"));
        if (_main is { } primary)
        {
            main.Children.Add(Picture(_library.ImagePath(primary), 310));
            main.Children.Add(MusicWishUi.Text(T("Description")));
            var description = Description(primary.Description, value => _main = primary with { Description = value }, "Characters.MainDescription");
            main.Children.Add(description);
            var auto = MusicWishUi.Check(T("Auto"), false, enabled =>
            {
                if (!enabled) return;
                try { description.Text = _library.ReadTemplate(T("DefaultTemplate")).Replace(CharacterLibrary.NameToken, _name.Text.Trim(), StringComparison.Ordinal); }
                catch (Exception error) when (Expected(error)) { Fail(error); }
            });
            AutomationProperties.SetAutomationId(auto, "Characters.Autofill");
            var menu = new System.Windows.Controls.ContextMenu();
            var edit = new System.Windows.Controls.MenuItem { Header = T("EditTemplate") };
            edit.Click += (_, _) => EditTemplate(auto.IsChecked == true ? description : null);
            menu.Items.Add(edit);
            auto.ContextMenu = menu;
            main.Children.Add(auto);
        }
        else main.Children.Add(MusicWishUi.Text(T("MainRequired")));
        AddColumn("Main", main, 215, .8);
        var extras = new StackPanel();
        extras.Children.Add(Command("AddImages", () => _ = ImportAsync(main: false), "Characters.AddImages"));
        var grid = new UniformGrid { Columns = 3 };
        foreach (var image in _additional)
        {
            var tile = new StackPanel { Margin = new(4) };
            tile.Children.Add(Picture(_library.ImagePath(image), 125));
            tile.Children.Add(Description(image.Description, value =>
            {
                var index = _additional.FindIndex(item => item.Id == image.Id);
                if (index >= 0) _additional[index] = image with { Description = value };
            }, "Characters.ReferenceDescription." + image.Id));
            tile.Children.Add(Command("RemoveImage", () =>
            {
                _additional.RemoveAll(item => item.Id == image.Id);
                RenderEditor();
                Edited();
            }, "Characters.RemoveImage." + image.Id, "−"));
            grid.Children.Add(tile);
        }
        extras.Children.Add(grid);
        AddColumn("Additional", extras, 300, 1.3);
    }

    private void AddColumn(string key, UIElement content, int minWidth, double weight)
    {
        var column = _editor.ColumnDefinitions.Count;
        _editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new(weight, GridUnitType.Star), MinWidth = minWidth });
        var panel = new DockPanel { Margin = new(5) };
        var title = MusicWishUi.Text(T(key), true);
        DockPanel.SetDock(title, Dock.Top); panel.Children.Add(title);
        panel.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Grid.SetColumn(panel, column); _editor.Children.Add(panel);
    }

    private TextBox Description(string text, Action<string> set, string id)
    {
        var input = new TextBox { Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 75,
            MaxLength = 4000, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetAutomationId(input, id);
        AutomationProperties.SetName(input, T("Description"));
        input.TextChanged += (_, _) => { set(input.Text); Edited(); };
        return input;
    }

    internal static Image Picture(string path, double height)
    {
        var image = new Image { Height = height, Stretch = Stretch.Uniform };
        try
        {
            using var input = File.OpenRead(path);
            var preview = new BitmapImage();
            preview.BeginInit();
            preview.CacheOption = BitmapCacheOption.OnLoad;
            preview.DecodePixelWidth = 540;
            preview.StreamSource = input;
            preview.EndInit();
            preview.Freeze();
            image.Source = preview;
        }
        catch (Exception error) when (Expected(error) || error is NotSupportedException)
        { OwnedProcessRegistry.Log("character_preview_failed", "Characters", detail: error.GetType().Name); }
        return image;
    }

    private async Task ImportAsync(bool main)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = T("Files") + "|*.*", Multiselect = !main, CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        _busy = true;
        _root.IsEnabled = false;
        _status.Text = T("Importing");
        try
        {
            foreach (var path in dialog.FileNames)
            {
                var image = await Task.Run(() => _library.ImportAsync(path, ApplicationBackgroundOperations.ExitToken));
                if (main)
                {
                    var existing = _additional.FirstOrDefault(item => item.Hash == image.Hash);
                    _main = (existing ?? image) with { Description = existing?.Description ?? _main?.Description ?? "" };
                    _additional.RemoveAll(item => item.Hash == image.Hash);
                }
                else if (_main?.Hash != image.Hash && !_additional.Any(item => item.Hash == image.Hash)) _additional.Add(image);
                _dirty = true;
            }
            _status.Text = "";
        }
        catch (OperationCanceledException) { _status.Text = ""; }
        catch (Exception error) when (Expected(error) || error is ImageUtilityException) { Fail(error); }
        finally
        {
            _busy = false;
            _root.IsEnabled = true;
            RenderEditor();
            UpdateCommands();
        }
    }

    private void EditTemplate(TextBox? description)
    {
        try
        {
            var input = new TextBox { Text = _library.ReadTemplate(T("DefaultTemplate")), AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap, MinHeight = 130, MaxLength = 4000 };
            var dialog = new Window { Owner = this, SizeToContent = SizeToContent.Height, Content = new StackPanel { Margin = new(14) } };
            MusicWishUi.PrepareWindow(dialog, T("EditTemplate"), "Characters.Template", 520);
            dialog.MinHeight = 0;
            var content = (StackPanel)dialog.Content;
            content.Children.Add(input);
            content.Children.Add(MusicWishUi.Text(T("TemplateHint")));
            var restore = false;
            content.Children.Add(Command("ResetTemplate", () => { input.Text = T("DefaultTemplate"); restore = true; }, "Characters.ResetTemplate"));
            input.TextChanged += (_, _) => restore = false;
            content.Children.Add(MusicWishUi.Footer(_localize, () =>
            {
                if (!string.IsNullOrWhiteSpace(input.Text)) dialog.DialogResult = true;
            }, () => dialog.DialogResult = false));
            if (dialog.ShowDialog() != true) return;
            _library.SaveTemplate(restore ? null : input.Text);
            if (description is not null)
                description.Text = _library.ReadTemplate(T("DefaultTemplate")).Replace(CharacterLibrary.NameToken, _name.Text.Trim(), StringComparison.Ordinal);
        }
        catch (Exception error) when (Expected(error)) { Fail(error); }
    }

    private void Save()
    {
        if (_id is null || _main is null || string.IsNullOrWhiteSpace(_name.Text)) return;
        try
        {
            _library.Save(new(_id, _music.Read(_id, _name.Text), _main, _additional.ToArray()));
            Reload(_id);
            _status.Text = T("Saved");
        }
        catch (Exception error) when (Expected(error)) { Fail(error); }
    }

    private void Remove()
    {
        if (!_saved || _id is null || System.Windows.MessageBox.Show(this, T("ConfirmRemove"), T("Title"),
            MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { _library.Remove(_id); Reload(null); }
        catch (Exception error) when (Expected(error)) { Fail(error); }
    }

    private bool CanLeave() => !_dirty || System.Windows.MessageBox.Show(this, T("Discard"), T("Title"),
        MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private void Edited()
    {
        if (_binding) return;
        _dirty = true;
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        _save.IsEnabled = _id is not null && _main is not null && !string.IsNullOrWhiteSpace(_name.Text);
        _remove.IsEnabled = _saved;
    }

    private void Fail(Exception error) => _status.Text = _localize(error.Message) is { } message && message != error.Message ? message : T("Error");
    internal static bool Expected(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException;
}
