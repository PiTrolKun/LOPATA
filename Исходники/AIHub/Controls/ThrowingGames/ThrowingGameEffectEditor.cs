using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.GameSounds;
using AIHub.Services.ThrowingGames;
using ComboBox = System.Windows.Controls.ComboBox;
using Button = System.Windows.Controls.Button;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameEffectEditor : Window
{
    private const string Prefix = "ThrowingGames.Effect.";
    private readonly ThrowingGameEffect _effect;
    private readonly Func<string, string> _localize;
    private readonly ThrowingGameEffectPreview _preview;
    private readonly ComboBox _waveform = new() { MinWidth = 160 };
    private readonly List<(GameSoundParameter Parameter, Slider Slider, TextBlock Value)> _numbers = [];
    private readonly TextBlock _status = MusicWishUi.Text("");
    private bool _refreshing;
    internal GameSoundParameters Sound { get; private set; }

    internal ThrowingGameEffectEditor(Window owner, ThrowingGameEffect effect, GameSoundParameters sound,
        Func<string, string> localize, ThrowingGameEffectPreview preview)
    {
        _effect = effect;
        _localize = localize;
        _preview = preview;
        Sound = sound;
        Owner = owner;
        MusicWishUi.PrepareWindow(this, localize("ThrowingGames.Audio." + effect), Prefix + "Editor", 590);
        Height = 535;
        MinHeight = 340;

        var root = new DockPanel { Margin = new(18) };
        var footer = new StackPanel();
        var actions = new WrapPanel
        {
            Children =
            {
                Command("Listen", () => _ = ListenAsync()),
                Command("Reset", () =>
                {
                    _preview.Stop();
                    Sound = ThrowingGameEffects.Preset(_effect);
                    Refresh();
                }),
                Command("Apply", () => DialogResult = true),
                Command("Cancel", () => DialogResult = false)
            }
        };
        footer.Children.Add(actions);
        footer.Children.Add(_status);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var controls = new StackPanel();
        foreach (var waveform in GameSoundRecipes.Waveforms) _waveform.Items.Add(localize("GameSounds." + waveform));
        AutomationProperties.SetAutomationId(_waveform, Prefix + "Editor.Waveform");
        AutomationProperties.SetName(_waveform, localize("GameSounds.Waveform"));
        _waveform.SelectionChanged += (_, _) =>
        {
            if (!_refreshing && _waveform.SelectedIndex >= 0)
                Sound = Sound with { Waveform = GameSoundRecipes.Waveforms[_waveform.SelectedIndex] };
        };
        controls.Children.Add(Row(localize("GameSounds.Waveform"), _waveform));
        foreach (var parameter in GameSoundRecipes.Parameters.Take(8)) controls.Children.Add(Number(parameter));
        root.Children.Add(new ScrollViewer { Content = controls, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
        Closed += (_, _) => _preview.Stop();
        Refresh();
    }

    private FrameworkElement Number(GameSoundParameter parameter)
    {
        var caption = _localize("GameSounds." + parameter.Key);
        var value = new TextBlock { MinWidth = 58, VerticalAlignment = VerticalAlignment.Center };
        var slider = new Slider
        {
            Minimum = parameter.Minimum, Maximum = parameter.Maximum, TickFrequency = 1, IsSnapToTickEnabled = true,
            SmallChange = 1, LargeChange = Math.Max(1, (parameter.Maximum - parameter.Minimum) / 20)
        };
        AutomationProperties.SetAutomationId(slider, Prefix + "Editor." + parameter.Key);
        AutomationProperties.SetName(slider, caption);
        _numbers.Add((parameter, slider, value));
        slider.ValueChanged += (_, e) =>
        {
            if (_refreshing) return;
            Sound = GameSoundRecipes.FitEnvelope(parameter.Write(Sound, (int)e.NewValue), parameter.Key);
            Refresh();
        };
        var adjustment = new DockPanel { ToolTip = _localize("GameSounds." + parameter.Key + "Hint") };
        DockPanel.SetDock(value, Dock.Right);
        adjustment.Children.Add(value);
        adjustment.Children.Add(slider);
        return Row(caption, adjustment);
    }

    private static FrameworkElement Row(string caption, FrameworkElement control)
    {
        var row = new DockPanel { Margin = new(0, 0, 0, 5) };
        var label = new TextBlock { Text = caption, MinWidth = 170, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        row.Children.Add(control);
        return row;
    }

    private void Refresh()
    {
        _refreshing = true;
        _waveform.SelectedIndex = Array.IndexOf(GameSoundRecipes.Waveforms, Sound.Waveform);
        foreach (var (parameter, slider, value) in _numbers)
        {
            var amount = parameter.Read(Sound);
            slider.Value = amount;
            value.Text = amount + " " + _localize("GameSounds." + parameter.Unit);
        }
        _status.Text = "";
        _refreshing = false;
    }

    private Button Command(string key, Action action)
    {
        var button = MusicWishUi.Button(_localize(Prefix + key), Prefix + "Editor." + key, action);
        button.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
        return button;
    }

    private async Task ListenAsync()
    {
        var draft = Sound;
        try
        {
            _status.Text = "";
            await _preview.PlayAsync(token => Task.Run(() => ThrowingGameEffects.Render(_effect, draft, token), token));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (ThrowingGameEffectRow.IsEffectError(error))
        {
            System.Diagnostics.Trace.TraceWarning("Throwing game sound editor preview: {0}", error);
            _status.Text = _localize(Prefix + "PlaybackFailed");
        }
    }
}
