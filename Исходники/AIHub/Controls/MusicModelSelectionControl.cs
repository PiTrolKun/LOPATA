using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using Media = System.Windows.Media;
using AIHub.Models;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using UserControl = System.Windows.Controls.UserControl;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace AIHub.Controls;

public sealed class MusicModelSelectionControl : UserControl, IDisposable
{
    private readonly Dictionary<string, string> _choices = new(StringComparer.Ordinal);
    private Func<string, string> _l = key => key;
    private readonly List<MusicExamplePlayerControl> _players = [];
    public event Func<string, string, Task>? OpenRequested;
    public event Action? PoetryRequested;
    public event Func<MusicProjectSnapshot, Task>? ExampleRequested;
    public Func<bool> CanApplyExample { get; set; } = () => true;
    public Func<string, bool> CanRemoveModel { get; set; } = _ => false;
    public event Func<string, Task>? RemoveRequested;
    internal bool IsExperimental { get; set; }

    public MusicModelSelectionControl() => AutomationProperties.SetAutomationId(this, "Music.Models");

    public void Localize(Func<string, string> localize)
    {
        DisposePlayers();
        _l = localize;
        var root = new Grid { Margin = new(24), MaxWidth = 1560, HorizontalAlignment = HorizontalAlignment.Stretch };
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        var heading = new StackPanel();
        heading.Children.Add(Text(_l(IsExperimental ? "Music.Ftw.Title" : "Music.Models.Title"), true));
        if (!IsExperimental) heading.Children.Add(Text(_l("Music.Models.Hint")));
        root.Children.Add(heading);
        var actions = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var label = Text(_l("Music.Models.Subscenarios")); label.Margin = new(0, 8, 20, 8); actions.Children.Add(label);
        var poetry = new Button { Content = _l("Music.Models.Poetry"), ToolTip = _l("Music.Models.PoetryHint"),
            Padding = new(14, 8, 14, 8), Margin = new(0, 4, 8, 4) };
        poetry.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
        AutomationProperties.SetAutomationId(poetry, "Music.Models.Poetry");
        poetry.Click += (_, _) => { PauseExamples(); PoetryRequested?.Invoke(); }; actions.Children.Add(poetry);
        var ftw = new Button { Content = _l("Music.Ftw.Title"), Padding = new(14, 8, 14, 8), Margin = new(0, 4, 8, 4) };
        ftw.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
        AutomationProperties.SetAutomationId(ftw, "Music.Models.Ftw");
        ftw.Click += (_, _) => { IsExperimental = true; Localize(_l); }; actions.Children.Add(ftw);
        var subscenarios = new Border { Child = actions, Padding = new(14, 6, 14, 6), Margin = new(0, 8, 0, 10),
            CornerRadius = new(10), BorderThickness = new(1),
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(80, 133, 119)) };
        subscenarios.SetResourceReference(BackgroundProperty, "PanelBrush");
        AutomationProperties.SetAutomationId(subscenarios, "Music.Models.Subscenarios");
        Grid.SetRow(subscenarios, 1); root.Children.Add(subscenarios);
        subscenarios.Visibility = IsExperimental ? Visibility.Collapsed : Visibility.Visible;
        var panel = new StackPanel();
        if (IsExperimental)
        {
            var recommended = MusicFtwCatalog.Recommended(MusicFtwCatalog.DedicatedMemory());
            _choices.TryAdd(MusicFtwCatalog.SelectionId, recommended ?? MusicFtwCatalog.Q6);
            panel.Children.Add(Card(new(MusicFtwCatalog.SelectionId, MusicFtwCatalog.Family, "Music.Ftw.Description",
                MusicFtwCatalog.Variations.Select(id => new MusicModelVariant(id, MusicFtwCatalog.Format(id), true)).ToArray())));
        }
        else
        {
            foreach (var model in MusicModelSelectionCatalog.Cards)
            {
                panel.Children.Add(Card(model));
                if (MusicFlashCatalog.IsFlash(model.Id)) panel.Children.Add(HybridCard());
            }
        }
        var scroll = new ScrollViewer { Content = panel, Margin = new(0, 0, 0, 6), ClipToBounds = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        AutomationProperties.SetAutomationId(scroll, "Music.Models.List");
        Grid.SetRow(scroll, 2); root.Children.Add(scroll); Content = root;
    }

    private Grid Card(MusicModelCandidate model)
    {
        var ftw = model.Id == MusicFtwCatalog.SelectionId;
        var flash = MusicFlashCatalog.IsFlash(model.Id);
        var row = new Grid { Margin = new(0, 8, 0, 12) };
        row.ColumnDefinitions.Add(new() { Width = new(2, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        if (!ftw && model.Id is not ("diffrhythm" or "heartmula")) row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        var body = new StackPanel();
        var remove = MusicAudioUi.RemoveModelButton(() => { });
        remove.Width = remove.Height = 36;
        remove.Margin = new(0, 14, 0, 0); remove.HorizontalAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetAutomationId(remove, "Music.Models.Remove." + model.Id);
        var singleConnected = model.Variants.Count == 1 && model.Variants[0].Connected;
        var open = new Button { Padding = new(14, 8, 14, 8),
            HorizontalAlignment = singleConnected ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            FontSize = singleConnected ? 20 : 15,
            Margin = singleConnected ? new(0, 0, 0, 8) : new(0, 6, 0, 0) };
        AutomationProperties.SetAutomationId(open, "Music.Models.Open." + model.Id);
        ComboBox? selector = null;
        if (singleConnected) body.Children.Add(open);
        else {
            selector = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left, FontSize = 20, Margin = new(0, 0, 0, 8) };
            AutomationProperties.SetAutomationId(selector, "Music.Models.Variants." + model.Id);
            AutomationProperties.SetName(selector, string.Format(_l("Music.Models.Variations"), model.Name));
            selector.ToolTip = _l("Music.Models.VariationHint");
            foreach (var variant in model.Variants)
                selector.Items.Add(new ComboBoxItem { Tag = variant, Content = ftw
                    ? MusicAudioUi.FtwWeightLabel(variant.Id, _l)
                    : model.Name + " · " + _l("Music.Models.Variant." + variant.LabelKey) });
            var chosen = _choices.GetValueOrDefault(model.Id, model.Variants[0].Id);
            selector.SelectedIndex = Math.Max(0, model.Variants.ToList().FindIndex(v => v.Id == chosen));
            body.Children.Add(selector);
        }
        MusicModelVariant CurrentVariant() => selector?.SelectedItem is ComboBoxItem item
            ? (MusicModelVariant)item.Tag : model.Variants[0];
        var description = Text(_l(model.DescriptionKey));
        body.Children.Add(description);
        if (ftw)
        {
            var recommended = MusicFtwCatalog.Recommended(MusicFtwCatalog.DedicatedMemory());
            body.Children.Add(Text(recommended is null ? _l("Music.Ftw.NoRecommendation")
                : string.Format(_l("Music.Ftw.Recommended"), MusicFtwCatalog.Format(recommended))));
            body.Children.Add(Text(MusicFtwCatalog.Attribution));
        }
        if (model.Id == "diffrhythm") {
            body.Children.Add(Text(_l("Music.Diff.LicenseHint")));
            body.Children.Add(Text(_l("Music.Models.diffrhythm.Memory")));
        }
        if (model.Id == "heartmula") {
            body.Children.Add(Text(_l("Music.Models.heartmula.Experiments")));
            body.Children.Add(Text(_l("Music.Models.heartmula.Memory")));
        }
        var assessment = new StackPanel();
        if (flash)
        {
            foreach (var key in new[] { "Pros", "Cons", "Memory" })
                assessment.Children.Add(Text(_l("Music.Models.Flash." + key)));
            assessment.Children.Add(FlashMeasurements());
            assessment.Children.Add(Text(_l("Music.Models.Flash.Requirement")));
        }
        body.Children.Add(assessment);
        var status = Text(""); status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush"); body.Children.Add(status);
        if (!singleConnected) body.Children.Add(open);
        var examples = new List<Border>();
        var examplePlayers = new Dictionary<Border, List<MusicExamplePlayerControl>>();
        void Update()
        {
            var variant = CurrentVariant();
            _choices[model.Id] = variant.Id;
            remove.IsEnabled = variant.Connected && CanApplyExample() && CanRemoveModel(MusicModelVariants.Normalize(variant.Id));
            MusicAudioUi.Label(remove, _l(remove.IsEnabled ? "Music.Models.Remove.Tooltip" : "Music.Models.Remove.Unavailable"));
            assessment.Visibility = flash || (model.Id == "yue2" && variant.Id is "q8" or "bf16" or "studio-q8")
                ? Visibility.Visible : Visibility.Collapsed;
            if (model.Id == "yue2") {
                var prefix = "Music.Models.yue2." + variant.Id + ".";
                assessment.Children.Clear();
                foreach (var key in new[] { "Pros", "Cons", "Memory" }) assessment.Children.Add(Text(_l(prefix + key)));
                description.Text = _l(variant.Id is "bf16" or "studio-q8" ? prefix + "Description" : model.DescriptionKey);
            }
            status.Text = _l(variant.Connected ? "Music.Models.Connected" : "Music.Models.Planned");
            open.Content = singleConnected ? model.Name + " · " + _l("Music.Models.Variant." + variant.LabelKey)
                : _l(variant.Connected ? "Music.Models.Open" : "Music.Models.NotConnected");
            open.IsEnabled = variant.Connected && CanApplyExample();
            AutomationProperties.SetName(open, singleConnected ? open.Content.ToString() : model.Name + " · " + open.Content);
            if (singleConnected) open.ToolTip = _l("Music.Models.Open");
            if (examples.Count > 0) UpdateExamples(variant);
        }
        if (selector is not null) selector.SelectionChanged += (_, _) => Update();
        Update();
        open.Click += async (_, _) =>
        {
            var variant = CurrentVariant();
            if (MusicModelSelectionCatalog.CanOpen(model.Id, variant.Id) && OpenRequested is { } action)
                await action(model.Id, variant.Id);
        };
        remove.Click += async (_, _) => {
            var variant = CurrentVariant();
            if (variant.Connected && CanApplyExample() && CanRemoveModel(MusicModelVariants.Normalize(variant.Id)) && RemoveRequested is { } action)
                await action(MusicModelVariants.Normalize(variant.Id));
        };
        var bodyFrame = new Grid();
        bodyFrame.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        bodyFrame.RowDefinitions.Add(new() { Height = GridLength.Auto });
        body.VerticalAlignment = VerticalAlignment.Top; bodyFrame.Children.Add(body);
        Grid.SetRow(remove, 1); bodyFrame.Children.Add(remove);
        row.Children.Add(Frame(bodyFrame, new(0, 0, 12, 0)));
        if (model.Id == "diffrhythm") AddExample("LocalExample", 0);
        AddExample("LocalExample", 1);
        if (!ftw && model.Id is not ("diffrhythm" or "heartmula")) AddExample("CloudExample", 2);
        UpdateExamples(CurrentVariant());
        return row;

        void AddExample(string key, int column)
        {
            var example = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            example.Children.Add(Text(_l("Music.Models." + key), true));
            example.Children.Add(Text("♫"));
            example.Children.Add(Text(_l("Music.Models.ExamplePending")));
            var border = column == 0 ? new Border { Child = example, Margin = new(0, 12, 0, 0) }
                : Frame(example, new(column == 1 ? 0 : 6, 0, 0, 0));
            examples.Add(border);
            AutomationProperties.SetAutomationId(border, "Music.Models." + key + "." + model.Id + (column == 0 ? ".ru" : ""));
            Grid.SetColumn(border, column);
            if (column == 0) body.Children.Add(border); else row.Children.Add(border);
        }
        void UpdateExamples(MusicModelVariant variant)
        {
            foreach (var border in examples) {
                if (examplePlayers.Remove(border, out var previous))
                    foreach (var old in previous) { old.Dispose(); _players.Remove(old); }
                var entries = ftw ? MusicFtwCatalog.Variations.SelectMany(id => MusicExamples.ForVariation(id, false)).ToArray()
                    : MusicExamples.ForVariation(MusicModelVariants.Normalize(variant.Id), Grid.GetColumn(border) == 2);
                if (model.Id == "diffrhythm") entries = entries.Where(e =>
                    (e.Id == "diffrhythm2-ru") == (Grid.GetColumn(border) == 0)).ToArray();
                if (entries.Count > 0) {
                    var group = new StackPanel();
                    var owned = new List<MusicExamplePlayerControl>();
                    foreach (var entry in entries) {
                        var player = ExamplePlayer(entry);
                        player.Margin = new(0, 0, 0, 12);
                        owned.Add(player); group.Children.Add(player);
                    }
                    examplePlayers.Add(border, owned); border.Child = group;
                }
                else {
                    var pending = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    pending.Children.Add(Text(_l(Grid.GetColumn(border) == 1 ? "Music.Models.LocalExample" : "Music.Models.CloudExample"), true));
                    pending.Children.Add(Text("♫")); pending.Children.Add(Text(_l("Music.Models.ExamplePending"))); border.Child = pending;
                }
            }
        }
    }

    private MusicExamplePlayerControl ExamplePlayer(MusicExample entry)
    {
        var player = new MusicExamplePlayerControl(entry, _l, () => CanApplyExample());
        player.Playing += () => { foreach (var other in _players.Where(p => p != player)) other.Pause(); };
        player.ApplyRequested += snapshot => ExampleRequested?.Invoke(snapshot) ?? Task.CompletedTask;
        _players.Add(player);
        return player;
    }

    private Border HybridCard()
    {
        var green = new Media.SolidColorBrush(Media.Color.FromRgb(35, 166, 100));
        var row = new Grid();
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = new(2, GridUnitType.Star), MinWidth = 380 });
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        void Place(FrameworkElement element, int column, string id)
        {
            AutomationProperties.SetAutomationId(element, "Music.Models.Hybrid." + id);
            Grid.SetColumn(element, column);
            row.Children.Add(element);
        }

        System.Windows.Shapes.Path Arrow(bool down) => new()
        {
            Data = Media.Geometry.Parse("M12,23 V3 M3,12 L12,3 L21,12"),
            Stroke = green, StrokeThickness = 2.8, StrokeLineJoin = Media.PenLineJoin.Round,
            StrokeStartLineCap = Media.PenLineCap.Round, StrokeEndLineCap = Media.PenLineCap.Round,
            Width = 24, Height = 26, Margin = new(16, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new(.5, .5), RenderTransform = new Media.RotateTransform(down ? 180 : 0)
        };

        Place(Arrow(false), 0, "Up");
        var title = Text(_l("Music.Models.Hybrid.Title"));
        title.FontWeight = FontWeights.SemiBold;
        title.FontSize = 18;
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Margin = new(0);
        AutomationProperties.SetAutomationId(title, "Music.Models.Hybrid.Title");
        var open = new Button
        {
            Content = title, Margin = new(0, 0, 10, 0), Padding = new(8, 4, 8, 4),
            IsEnabled = CanApplyExample(), ToolTip = _l("Music.Models.Hybrid.Requirement"),
            HorizontalContentAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(open, title.Text);
        open.Click += async (_, _) =>
        {
            if (!CanApplyExample() || OpenRequested is not { } action) return;
            PauseExamples();
            await action(MusicHybridCatalog.Variation, MusicHybridCatalog.Variation);
        };
        Place(open, 1, "Open");
        var examples = MusicExamples.ForVariation(MusicHybridCatalog.Variation, false);
        for (var i = 0; i < examples.Count; i++)
        {
            Place(new Border {
                BorderThickness = new(1, 0, 0, 0), BorderBrush = green,
                Child = ExamplePlayer(examples[i])
            }, i + 2, "Example" + (i + 1));
        }
        Place(Arrow(true), 4, "Down");
        var card = new Border {
            Child = row, CornerRadius = new(10), Margin = new(0, 2, 0, 6), Padding = new(0, 6, 0, 6),
            BorderThickness = new(1), BorderBrush = green,
            Background = new Media.SolidColorBrush(Media.Color.FromArgb(65, 24, 178, 94))
        };
        AutomationProperties.SetAutomationId(card, "Music.Models.Hybrid");
        AutomationProperties.SetName(card, title.Text);
        return card;
    }

    private Grid FlashMeasurements()
    {
        var table = new Grid { Margin = new(0, 0, 0, 6) };
        AutomationProperties.SetAutomationId(table, "Music.Models.Flash.Measurements");
        foreach (var width in new[] { 1.65, 1.2, 1.0, 0.8 })
            table.ColumnDefinitions.Add(new() { Width = new(width, GridUnitType.Star) });
        string Label(string key) => _l("Music.Models.Flash." + key);
        string Memory(double gib) => string.Format(Label("GiB"), gib);
        string Time(int seconds) => string.Format(Label("Seconds"), seconds);
        AddRow(Label("Mode"), Label("VRAM"), Label("RAM"), Label("Time"));
        AddRow(Label("Resident"), Memory(11.7), Memory(8.6), Time(44));
        AddRow(Label("Sequential"), Memory(5.1), Memory(5.3), Time(46));
        return table;

        void AddRow(params string[] cells)
        {
            var row = table.RowDefinitions.Count;
            table.RowDefinitions.Add(new() { Height = GridLength.Auto });
            for (var column = 0; column < cells.Length; column++)
            {
                var cell = Text(cells[column]);
                cell.Margin = new(0, 2, 6, 2);
                if (row == 0) cell.FontWeight = FontWeights.SemiBold;
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, column);
                table.Children.Add(cell);
            }
        }
    }

    private static TextBlock Text(string value, bool title = false)
    {
        var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, FontSize = title ? 21 : 15,
            FontWeight = title ? FontWeights.SemiBold : FontWeights.Normal, Margin = new(0, 4, 0, 8) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush"); return text;
    }
    private static Border Frame(UIElement content, Thickness margin)
    {
        var border = new Border { Child = content, Padding = new(18), Margin = margin,
            CornerRadius = new(10), BorderThickness = new(1) };
        border.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush"); return border;
    }
    public void PauseExamples() { foreach (var player in _players) player.Pause(); }
    private void DisposePlayers() { foreach (var player in _players) player.Dispose(); _players.Clear(); }
    public void Dispose() => DisposePlayers();
}
