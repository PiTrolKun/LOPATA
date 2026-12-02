using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.ThrowingGames;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameAudioControl : UserControl
{
    private const string Prefix = "ThrowingGames.Audio.";
    private readonly List<(TextBlock Text, string Key)> _labels = [];
    private readonly List<ThrowingGameEffectRow> _effectRows = [];
    private readonly ThrowingGameEffectPreview _preview = new();
    private readonly ThrowingGameMusicControl _music;
    internal bool MusicBusy => _music.Busy;

    internal ThrowingGameAudioControl(bool side, Func<string, string> localize, ThrowingGameMusicControl music,
        ThrowingGameProjects store, string projectId)
    {
        _music = music;
        AutomationProperties.SetAutomationId(this, "ThrowingGames.ProjectHub.AudioWorkspace");
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        ThrowingGameProject? project = null;
        try { project = store.Load(projectId); }
        catch (Exception error) when (ThrowingGameEffectRow.IsEffectError(error))
        {
            Trace.TraceWarning("Throwing game effects editor load: {0}", error);
        }

        var title = Label("ThrowingGames.ProjectHub.Audio", "UiSectionFontSize", prominent: true);
        AutomationProperties.SetLabeledBy(this, title);
        var view = Label(side ? "ThrowingGames.World.Side" : "ThrowingGames.World.Top", "UiSmallFontSize", prominent: false);
        view.Margin = new Thickness(0, 3, 0, 0);

        var groups = ArrangeGroups(
            Group("Effects", ThrowingGameEffects.Main(side).Select(CreateEffect)),
            Group("Optional", ThrowingGameEffects.Optional.Select(CreateEffect)),
            Group(null, [RowTitle("Music", prominent: true), _music]));
        var content = new StackPanel { Children = { title, view, groups } };
        var workspace = new Border
        {
            Padding = new Thickness(16),
            CornerRadius = new CornerRadius(8),
            Child = new ScrollViewer
            {
                Content = content,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            }
        };
        workspace.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        Content = workspace;
        Unloaded += (_, _) => _preview.Stop();
        IsVisibleChanged += (_, _) => { if (!IsVisible) _preview.Stop(); };
        Configure(localize);

        ThrowingGameEffectRow CreateEffect(ThrowingGameEffect effect)
        {
            var row = new ThrowingGameEffectRow(store, projectId, project, effect, RowTitle(effect.ToString()),
                localize, _preview, _music.StopPreview);
            _effectRows.Add(row);
            return row;
        }
    }

    internal void Configure(Func<string, string> localize)
    {
        foreach (var (text, key) in _labels) text.Text = localize(key);
        foreach (var row in _effectRows) row.Configure(localize);
        _music.Configure(localize);
    }

    internal void StopPreview()
    {
        _preview.Stop();
        _music.StopPreview();
    }

    private static Grid ArrangeGroups(Border effects, Border optional, Border music)
    {
        const double twoColumnWidth = 960;
        const double columnGap = 12;

        var secondary = new StackPanel { Children = { optional, music } };
        var gap = new ColumnDefinition { Width = new GridLength(0) };
        var right = new ColumnDefinition { Width = new GridLength(0) };
        var grid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(), gap, right },
            RowDefinitions =
            {
                new RowDefinition { Height = GridLength.Auto },
                new RowDefinition { Height = GridLength.Auto }
            },
            Children = { effects, secondary }
        };
        effects.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRow(secondary, 1);
        grid.SizeChanged += (_, e) =>
        {
            var useTwoColumns = e.NewSize.Width >= twoColumnWidth;
            if (useTwoColumns == (Grid.GetColumn(secondary) == 2)) return;

            gap.Width = new GridLength(useTwoColumns ? columnGap : 0);
            right.Width = useTwoColumns ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            Grid.SetColumn(secondary, useTwoColumns ? 2 : 0);
            Grid.SetRow(secondary, useTwoColumns ? 0 : 1);
        };
        return grid;
    }

    private Border Group(string? heading, IEnumerable<FrameworkElement> content)
    {
        var items = new StackPanel();
        if (heading is not null)
        {
            var title = Label(Prefix + heading, "UiBodyFontSize", prominent: true);
            title.Margin = new Thickness(12, 9, 12, 3);
            items.Children.Add(title);
        }
        var rows = content.ToArray();
        for (var index = 0; index < rows.Length; index++)
        {
            var row = new Border
            {
                Child = rows[index],
                Padding = new Thickness(12, 7, 12, 7),
                BorderThickness = new Thickness(0, 0, 0, index + 1 == rows.Length || heading is null ? 0 : 1)
            };
            row.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            items.Children.Add(row);
        }
        var card = new Border
        {
            Child = items,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 12, 0, 0),
            MinWidth = 270
        };
        card.SetResourceReference(Border.BackgroundProperty, "WindowBackgroundBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        return card;
    }

    private TextBlock RowTitle(string key, bool prominent = false)
    {
        var label = Label(Prefix + key, "UiBodyFontSize", prominent);
        AutomationProperties.SetAutomationId(label, Prefix + "Row." + key);
        return label;
    }

    private TextBlock Label(string key, string size, bool prominent)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = prominent ? FontWeights.SemiBold : FontWeights.Normal };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        text.SetResourceReference(TextBlock.FontSizeProperty, size);
        _labels.Add((text, key));
        return text;
    }
}
