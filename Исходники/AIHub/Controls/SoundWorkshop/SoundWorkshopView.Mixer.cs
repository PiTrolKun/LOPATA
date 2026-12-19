using AIHub.Services;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Button = System.Windows.Controls.Button;
using Orientation = System.Windows.Controls.Orientation;

namespace AIHub.Controls;

public partial class SoundWorkshopView
{
    sealed record LevelControl(StackPanel Panel, Slider Slider, SoundValueBox Number, Button Reset, Button Draw);
    readonly Dictionary<SoundBus, LevelControl> _levels = [];
    static readonly SoundRange VolumeRange = new(0, 200, 0, 100);
    Button _clearFade = null!;
    TextBlock _mixScope = null!;
    SoundBus? _levelDrag;
    bool _followingMix;

    void CreateMixer()
    {
        _mixScope = Label("");
        _mixScope.FontWeight = FontWeights.SemiBold;
        Mixer.Children.Add(_mixScope);
        foreach (var bus in Enum.GetValues<SoundBus>())
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,0,9,0) };
            string caption = T(bus.ToString());
            panel.Children.Add(Label(caption));
            var slider = new Slider { Width = 134, VerticalAlignment = VerticalAlignment.Center,
                IsMoveToPointEnabled = true, IsSnapToTickEnabled = true };
            AutomationProperties.SetAutomationId(slider,"SoundWorkshop.Level."+bus);
            panel.Children.Add(slider);
            var box = new SoundValueBox { Width = 86 };
            panel.Children.Add(box);
            box.Attach(slider, () =>
            {
                var area = Scope;
                var take = _take;
                return value =>
                {
                    if (take != null && take == _take) Run(() => SetLevel(bus, value, area));
                };
            });
            box.Configure(VolumeRange, "%", T("Level")+" · "+caption, "Level."+bus, T);
            slider.Value = 100;
            box.Follow();
            var reset = Add(panel,"ResetLevel",() =>
            {
                if (Scope is { } area)
                    Commit(_plan with { Mix = _plan.Levels.ClearOverride(bus,area) });
            },"⟲");
            reset.Padding = new Thickness(5,1,5,1);
            AutomationProperties.SetAutomationId(reset,"SoundWorkshop.ResetLevel."+bus);
            AutomationProperties.SetName(reset,T("ResetLevel")+" · "+caption);
            var draw = Add(panel,"Fade",() => EditFade(Wave.FadeBus == bus ? null : bus));
            AutomationProperties.SetAutomationId(draw,"SoundWorkshop.Fade."+bus);
            draw.Padding = new Thickness(7,1,7,1);
            _levels.Add(bus, new(panel, slider, box, reset, draw));
            Mixer.Children.Add(panel);

            (int Start,int End)? areaAtPress = null;
            void Finish()
            {
                if (_levelDrag != bus) return;
                _levelDrag = null;
                Run(() => SetLevel(bus, slider.Value, areaAtPress));
                if (_player != null) _player.Levels = _plan.Levels;
                FollowMixer(Position);
            }
            slider.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler((_,e) =>
            {
                if (e.ChangedButton != MouseButton.Left) return;
                _levelDrag = bus;
                areaAtPress = Scope;
            }), true);
            slider.AddHandler(Mouse.PreviewMouseUpEvent,new MouseButtonEventHandler((_,_) => Finish()),true);
            slider.LostMouseCapture += (_,_) => Finish();
            slider.ValueChanged += (_,_) =>
            {
                if (_followingMix || _take == null) return;
                box.Follow();
                if (_levelDrag != bus) Run(() => SetLevel(bus, slider.Value, Scope));
                else if (_player != null)
                    _player.Levels = _plan.Levels.WithVolume(bus,SoundRange.Round(slider.Value),areaAtPress);
            };
        }
        _clearFade = Add(Mixer,"ClearFade",() =>
        {
            if (Wave.FadeBus is { } bus) SetCurve(bus, []);
        });
        Wave.FadeChanged = (bus,points) => Run(() => SetCurve(bus,points));
    }

    void SetLevel(SoundBus bus, double value, (int Start,int End)? range)
    {
        var levels = _plan.Levels.WithVolume(bus,SoundRange.Round(value),range);
        Commit(_plan with { Mix = levels });
    }

    void SetCurve(SoundBus bus, FadePoint[] points) =>
        Commit(_plan with { Mix = _plan.Levels.WithCurve(bus,points) });

    void EditFade(SoundBus? bus)
    {
        Wave.FadeBus = bus;
        RefreshMixer();
    }

    void RefreshMixer()
    {
        Mixer.Visibility = Show(_take != null);
        _mixScope.Text = T("gain")+" · "+T(Scope == null ? "Whole" : "Selection");
        _mixScope.ToolTip = T("LevelHelp");
        foreach (var (bus,control) in _levels)
        {
            control.Panel.Visibility = Show(bus != SoundBus.Music || _take?.Music.Length > 0);
            control.Reset.Visibility = Show(Scope is { } area && _plan.Levels.HasOverride(bus,area));
            bool editing = Wave.FadeBus == bus;
            string title = T(editing ? "EndFade" : "Fade");
            control.Draw.Content = (editing ? "✓ " : _plan.Levels.Curve(bus).Length > 0 ? "∿ " : "✎ ") + title;
            control.Draw.ToolTip = T(bus.ToString()) + " · " + T("FadeHelp");
            AutomationProperties.SetName(control.Draw,title+" · "+T(bus.ToString()));
            Highlight(control.Draw,editing);
        }
        FadeHint.Visibility = _clearFade.Visibility = Show(Wave.FadeBus != null);
        if (Wave.FadeBus is { } selected)
        {
            FadeHint.Text = T(selected.ToString())+" · "+T("FadeHelp");
            _clearFade.IsEnabled = _plan.Levels.Curve(selected).Length > 0;
        }
        FollowMixer(Position);
    }

    void FollowMixer(int frame)
    {
        if (_take == null) return;
        int? target = Scope is { } s
            ? frame >= s.Start && frame < s.End ? frame : s.Start+(s.End-s.Start)/2
            : null;
        _followingMix = true;
        try
        {
            foreach (var (bus,control) in _levels)
            {
                if (_levelDrag == bus) continue;
                control.Slider.Value = _plan.Levels.VolumeAt(bus,target);
                control.Number.Follow();
            }
        }
        finally { _followingMix = false; }
    }
}
