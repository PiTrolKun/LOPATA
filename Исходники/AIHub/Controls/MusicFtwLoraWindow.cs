using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.MusicLora;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace AIHub.Controls;

internal sealed class MusicFtwLoraWindow : Window
{
    private readonly string _root, _variation;
    private readonly MusicLoraSelection _original;
    private readonly Func<string, string> _localize;
    private readonly StackPanel _cards = new();
    private readonly TextBlock _status = MusicWishUi.Text("");
    private readonly Dictionary<string, MusicLoraChoice> _choices;
    private readonly List<string> _styleToAppend = [];
    private readonly CancellationTokenSource _cancel = new();
    private readonly CheckBox _master;
    private readonly Button _import, _apply;
    private MusicLocalLoraEntry[] _entries = [];
    private bool _importing, _closing;

    internal MusicFtwLoraWindow(Window? owner, string root, string variation, MusicLoraSelection selection,
        Func<string, string> localize)
    {
        _root = root;
        _variation = variation;
        _original = selection.Snapshot();
        _localize = localize;
        _choices = (selection.ByModel.GetValueOrDefault(variation) ?? []).ToDictionary(choice => choice.Id);
        MusicWishUi.PrepareWindow(this, T("Title"), "Music.Lora.Window", 840);
        if (owner is not null) Owner = owner;
        var dock = new DockPanel { Margin = new(20) };
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        header.Children.Add(MusicWishUi.Text(MusicModelVariants.Name(variation), true));
        _master = MusicWishUi.Check(T("Master"), selection.Enabled, _ => { });
        AutomationProperties.SetAutomationId(_master, "Music.Lora.Master");
        header.Children.Add(_master);
        _import = MusicWishUi.Button(T("Local.Import"), "Music.Lora.Local.Import", () => _ = ImportAsync());
        header.Children.Add(_import);

        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        dock.Children.Add(footer);
        footer.Children.Add(_status);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        _apply = MusicWishUi.Button(T("Apply"), "Music.Lora.Apply", Apply);
        actions.Children.Add(_apply);
        actions.Children.Add(MusicWishUi.Button(T("Cancel"), "Music.Lora.Cancel", Close));
        footer.Children.Add(actions);
        dock.Children.Add(new ScrollViewer { Content = _cards, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = dock;
        Reload();
        if (_choices.Keys.Any(id => !_entries.Any(entry => entry.Id == id)))
            _status.Text = T("UnavailableSelections");
        Closing += (_, args) =>
        {
            if (!_importing) return;
            args.Cancel = true;
            _closing = true;
            _cancel.Cancel();
        };
        Closed += (_, _) => _cancel.Dispose();
    }

    internal MusicLoraSelection Selection { get; private set; } = new();
    internal IReadOnlyList<string> StyleToAppend => _styleToAppend;

    private string T(string key) => _localize("Music.Lora." + key);

    private void Apply()
    {
        if (_importing) return;
        var selection = _original.Snapshot() with { Enabled = _master.IsChecked == true };
        selection.ByModel[_variation] = _entries.Where(entry => _choices.ContainsKey(entry.Id))
            .Select(entry => _choices[entry.Id]).ToArray();
        try { selection.Validate(); }
        catch (System.IO.InvalidDataException ex) { _status.Text = _localize(ex.Message); return; }
        Selection = selection;
        DialogResult = true;
    }

    private void Reload()
    {
        _entries = MusicLocalLoraCatalog.List(_root);
        _cards.Children.Clear();
        if (_entries.Length == 0) _cards.Children.Add(MusicWishUi.Text(T("Local.Empty")));
        AddGroup(T("Local.Created"), true);
        AddGroup(T("Local.Imported"), false);
    }

    private void AddGroup(string heading, bool generated)
    {
        var items = _entries.Where(entry => entry.Info.Generated == generated).ToArray();
        if (items.Length == 0) return;
        _cards.Children.Add(MusicWishUi.Text(heading, true));
        foreach (var entry in items)
        {
            var choice = _choices.GetValueOrDefault(entry.Id) ?? new(entry.Id, 1) { Enabled = false };
            var card = new StackPanel { Margin = new(0, 3, 0, 12) };
            var selected = MusicWishUi.Check(entry.Info.Name, choice.Enabled, value =>
                _choices[entry.Id] = Pick(entry, choice) with { Enabled = value });
            AutomationProperties.SetAutomationId(selected, "Music.Lora.Select." + entry.Id);
            card.Children.Add(selected);
            if (entry.Info.Style.Length > 0)
            {
                var style = MusicWishUi.Text(entry.Info.Style);
                card.Children.Add(style);
                var useStyle = MusicWishUi.Button(T("Local.UseStyle"), "Music.Lora.Local.UseStyle." + entry.Id, () =>
                {
                    if (!_styleToAppend.Contains(entry.Info.Style, StringComparer.OrdinalIgnoreCase))
                        _styleToAppend.Add(entry.Info.Style);
                    style.FontWeight = FontWeights.SemiBold;
                });
                card.Children.Add(useStyle);
            }
            var strength = MusicWishUi.Text(StrengthText(choice.Strength));
            card.Children.Add(strength);
            var slider = new Slider { Minimum = 0, Maximum = 1, TickFrequency = .05, SmallChange = .05,
                IsSnapToTickEnabled = true, Value = choice.Strength };
            AutomationProperties.SetAutomationId(slider, "Music.Lora.Strength." + entry.Id);
            AutomationProperties.SetName(slider, T("Strength"));
            slider.ValueChanged += (_, args) =>
            {
                _choices[entry.Id] = Pick(entry, choice) with { Strength = args.NewValue };
                strength.Text = StrengthText(args.NewValue);
            };
            card.Children.Add(slider);
            _cards.Children.Add(card);
        }
    }

    private MusicLoraChoice Pick(MusicLocalLoraEntry entry, MusicLoraChoice fallback) =>
        _choices.GetValueOrDefault(entry.Id) ?? fallback;

    private string StrengthText(double value) => $"{T("Strength")} · {value:0.00}";

    private async Task ImportAsync()
    {
        if (_importing) return;
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = T("Local.SourceFile"), CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        _importing = true;
        _apply.IsEnabled = _import.IsEnabled = false;
        try
        {
            await MusicLocalLoraCatalog.ImportAsync(_root, dialog.FileName, _cancel.Token);
            if (!_closing)
            {
                Reload();
                _status.Text = T("Local.ImportedReady");
            }
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception ex) { _status.Text = T("Failed") + " " + _localize(ex.Message); }
        finally
        {
            _importing = false;
            _apply.IsEnabled = _import.IsEnabled = true;
            if (_closing) Close();
        }
    }
}
