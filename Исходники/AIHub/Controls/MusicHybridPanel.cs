using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Services;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls;

/// <summary>One model per stage. Changing a model never changes the other two roles.</summary>
internal sealed partial class MusicHybridPanel : UserControl
{
    private static readonly int[] Steps = [-1, 8, 16, 32];
    private static readonly string[] Stages = ["Plan", "Performance", "Sound"];
    private readonly Role[] _flash = new Role[3], _ftw = new Role[3];
    private readonly Badge[] _badges = new Badge[3];
    private readonly ColumnDefinition _center = new() { Width = new(100) };
    private Func<string, string> _localize;
    private MusicHybridSettings? _value;
    private bool _refreshing, _studioAvailable;
    internal event Action<MusicHybridSettings>? Changed;

    internal MusicHybridPanel(Func<string, string> localize)
    {
        _localize = localize;
        AutomationProperties.SetAutomationId(this, "Music.Hybrid");
        var grid = new Grid { Margin = new(6, 2, 6, 4) };
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(_center);
        grid.ColumnDefinitions.Add(new());
        grid.RowDefinitions.Add(new() { Height = new(36) });
        var flashHeader = Header(false);
        var ftwHeader = Header(true);
        Add(grid, flashHeader, 0, 0);
        Add(grid, ftwHeader, 2, 0);
        var templates = CreateTemplates();
        var group = Guid.NewGuid().ToString("N");
        for (var i = 0; i < Stages.Length; i++)
        {
            var row = i;
            grid.RowDefinitions.Add(new() { MinHeight = 78 });
            var id = "Music.Hybrid." + Stages[i];
            _flash[i] = new Role(id + ".Flash", group + i, false, i == 1, templates, () => Select(row, false));
            _ftw[i] = new Role(id + ".Ftw", group + i, true, false, templates, () => Select(row, true));
            _badges[i] = new Badge(i + 1);
            Add(grid, _flash[i].Root, 0, i + 1);
            Add(grid, _badges[i].Root, 1, i + 1);
            Add(grid, _ftw[i].Root, 2, i + 1);
            if (i > 0) Add(grid, Arrow(), 1, i + 1);
        }

        grid.SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 441;
            _center.Width = new(compact ? 84 : 100);
            foreach (var role in _flash.Concat(_ftw)) role.SizeFor(compact);
        };
        var border = new Border
        {
            BorderThickness = new(1), CornerRadius = new(12), Margin = new(0, 4, 0, 0),
            Child = new ScrollViewer
            {
                Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            }
        };
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        Content = border;
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        UpdatePalette();
        Localize(localize);
    }

    private static void Add(Grid grid, UIElement child, int column, int row)
    {
        Grid.SetColumn(child, column);
        Grid.SetRow(child, row);
        grid.Children.Add(child);
    }

    internal void Localize(Func<string, string> localize)
    {
        _localize = localize;
        _refreshing = true;
        try
        {
            for (var i = 0; i < Stages.Length; i++)
            {
                var stage = L(Stages[i]);
                _badges[i].Localize(stage, L);
                var intro = new[] { L("Auto"), L("Short") };
                _flash[i].Localize(stage, L(i == 0 ? "Intro" : i == 1 ? "Style" : "Steps"),
                    i == 0 ? intro : i == 1 ? [L("Wishes")] : [L("Auto"), "8", "16", "32"]);
                _ftw[i].Localize(stage, L(i == 0 ? "Intro" : i == 1 ? "Style" : "Decoder"),
                    i == 0 ? intro : i == 1 ? [L("Wishes"), L("Expanded")] : ["FTW x3", "Studio"]);
            }
            SetStudioAvailable(_studioAvailable);
        }
        finally { _refreshing = false; }
    }

    private string L(string key) => _localize("Music.Hybrid.Panel." + key);

    internal void SetStudioAvailable(bool available)
    {
        _studioAvailable = available;
        _ftw[2].SetAvailable(1, available, L("StudioMissing"));
    }

    internal void Refresh(MusicHybridSettings value)
    {
        if (_value == value) return;
        _value = value;
        _refreshing = true;
        try
        {
            // Keep each side's own reversible choices. A restored project supplies the active ones.
            _flash[0].Index = !value.PlanFtw && value.ShortIntro ? 1 : 0;
            _ftw[0].Index = value.PlanFtw && value.ShortIntro ? 1 : 0;
            _ftw[1].Index = value.FlashStyle ? 1 : 0;
            _flash[2].Index = Array.IndexOf(Steps, value.FlashSteps);
            _ftw[2].Index = value.StudioDecoder ? 1 : 0;
            for (var i = 0; i < Stages.Length; i++)
            {
                var ftw = i == 0 ? value.PlanFtw : i == 1 ? value.PerformanceFtw : value.SoundFtw;
                (ftw ? _ftw : _flash)[i].Select();
            }
            SetStep(0, "reset");
        }
        finally { _refreshing = false; }
    }

    private void Select(int index, bool ftw)
    {
        if (_refreshing || _value is null || !IsEnabled) return;
        var role = (ftw ? _ftw : _flash)[index];
        if (!role.Selected) { role.Select(); return; }
        var next = index switch
        {
            0 => _value with { PlanFtw = ftw, ShortIntro = role.Index == 1 },
            1 => _value with { PerformanceFtw = ftw, FlashStyle = ftw && role.Index == 1 },
            _ => _value with
            {
                SoundFtw = ftw, StudioDecoder = ftw && role.Index == 1,
                FlashSteps = ftw ? -1 : Steps[role.Index]
            }
        };
        if (next == _value) return;
        _value = next;
        SetStep(0, "reset");
        Changed?.Invoke(next);
    }

    internal void SetStep(int step, string state)
    {
        if (step is >= 1 and <= 3 && state is "running" or "done" or "error")
            _badges[step - 1].Set(state, L);
        else if (step == 0 && state is "reset" or "pause")
            foreach (var badge in _badges)
                if (state == "reset" || badge.Running) badge.Set("idle", L);
    }
}
