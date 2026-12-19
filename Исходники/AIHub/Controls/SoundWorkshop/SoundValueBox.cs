using AIHub.Services;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Color = System.Windows.Media.Color;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using TextBox = System.Windows.Controls.TextBox;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace AIHub.Controls;

// The slider covers the full range. The adjacent number accepts exact values
// without writing intermediate keystrokes to the project or the undo stack.
internal sealed class SoundValueBox : TextBox
{
    private Slider _slider = null!;
    private SoundRange _range;
    private string _unit = "", _original = "";
    private Func<Action<double>> _begin = null!;
    private Action<double>? _commit;
    private double _excess = double.NaN;

    internal SoundValueBox()
    {
        Width = 96;
        Margin = new Thickness(5, 2, 5, 2);
        Padding = new Thickness(3);
        MinHeight = 30;
        VerticalAlignment = VerticalAlignment.Center;
        VerticalContentAlignment = VerticalAlignment.Center;
        TextAlignment = TextAlignment.Center;
        SetResourceReference(BackgroundProperty, "SecondaryButtonBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        SetResourceReference(BorderBrushProperty, "LineBrush");
    }

    internal void Attach(Slider slider, Func<Action<double>> begin)
    {
        _slider = slider;
        _begin = begin;
        slider.SmallChange = slider.TickFrequency = SoundRange.Step;
        slider.LargeChange = 1;
    }

    internal void Configure(SoundRange range, string unit, string caption, string key, Func<string,string> translate)
    {
        _range = range;
        _unit = unit;
        _slider.Minimum = range.Min;
        _slider.Maximum = range.Max;
        _excess = double.NaN;
        AutomationProperties.SetAutomationId(this, "SoundWorkshop." + key + ".Value");
        AutomationProperties.SetName(this, caption + " (" + unit + ")");
        AutomationProperties.SetName(_slider, caption);
        string hint = string.Format(translate("ValueHint"), range.Min, range.Max, unit, SoundRange.Step);
        if (range.Min != range.NormalMin || range.Max != range.NormalMax)
            hint += Environment.NewLine + string.Format(translate("RangeHint"), range.NormalMin, range.NormalMax, unit);
        ToolTip = _slider.ToolTip = hint;
        Follow();
    }

    internal void Follow()
    {
        if (_commit != null || _unit.Length == 0) return;
        var value = SoundRange.Round(_slider.Value);
        string formatted = $"{value:0.###} {_unit}";
        if (Text != formatted) Text = formatted;
        Shade(value);
    }

    private void Shade(double value)
    {
        var excess = _range.Excess(value);
        if (_excess == excess) return;
        _excess = excess;
        if (excess == 0)
        {
            _slider.ClearValue(ForegroundProperty);
            _slider.ClearValue(BackgroundProperty);
            return;
        }
        var accent = (_slider.TryFindResource("AccentBrush") as SolidColorBrush)?.Color ?? Color.FromRgb(37,99,235);
        _slider.Foreground = Blend(accent, Color.FromRgb(239,48,54), excess);
        _slider.Background = Blend(Color.FromRgb(246,250,255), Color.FromRgb(255,87,87), excess);
    }

    private static SolidColorBrush Blend(Color from, Color to, double weight)
    {
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * weight);
        var brush = new SolidColorBrush(Color.FromRgb(Mix(from.R,to.R), Mix(from.G,to.G), Mix(from.B,to.B)));
        brush.Freeze();
        return brush;
    }

    internal bool TryRead(out double value)
    {
        string input = Text.Trim().Replace('−', '-').Replace(',', '.');
        if (_unit.Length > 0 && input.EndsWith(_unit, StringComparison.OrdinalIgnoreCase))
            input = input[..^_unit.Length].TrimEnd();
        return double.TryParse(input, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out value) && _range.Accepts(value);
    }

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!IsKeyboardFocusWithin && Focus()) e.Handled = true;
        base.OnPreviewMouseLeftButtonDown(e);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        _commit = _begin();
        Text = _original = _slider.Value.ToString("0.###");
        SelectAll();
    }

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        base.OnTextChanged(e);
        if (_commit == null) return;
        if (TryRead(out double number))
        {
            SetResourceReference(BorderBrushProperty, "AccentBrush");
            Shade(number);
        }
        else BorderBrush = System.Windows.Media.Brushes.IndianRed;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape)
        {
            e.Handled = true;
            if (e.Key == Key.Enter && !TryRead(out _)) { SelectAll(); return; }
            EndEdit(e.Key == Key.Enter);
            _slider.Focus();
        }
        else if (e.Key is Key.Up or Key.Down && TryRead(out double number))
        {
            double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? .1 : SoundRange.Step;
            Text = Math.Clamp(number + (e.Key == Key.Up ? step : -step), _range.Min, _range.Max).ToString("0.###");
            SelectAll();
            e.Handled = true;
        }
        else base.OnPreviewKeyDown(e);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        EndEdit(true);
        base.OnLostKeyboardFocus(e);
    }

    private void EndEdit(bool apply)
    {
        if (_commit is not { } commit) return;
        _commit = null;
        SetResourceReference(BorderBrushProperty, "LineBrush");
        if (apply && Text != _original && TryRead(out double number)) commit(number);
        Follow();
    }
}
