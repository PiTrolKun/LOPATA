using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Control = System.Windows.Controls.Control;
using ListBox = System.Windows.Controls.ListBox;
using Orientation = System.Windows.Controls.Orientation;
using Slider = System.Windows.Controls.Slider;
using TextBox = System.Windows.Controls.TextBox;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamePartEditor
{
    private readonly RowDefinition _shapeLibraryRow = new();
    private Border _shapeLibrary = null!;

    private FrameworkElement MakeLayout()
    {
        var root = new DockPanel();
        var title = Note("Title", heading: true);
        title.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        title.Margin = new(0, 0, 0, 4);
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);
        _sizeLimit.Margin = new(0, 0, 0, 8);
        DockPanel.SetDock(_sizeLimit, Dock.Top);
        root.Children.Add(_sizeLimit);
        var sizing = new DockPanel();
        DockPanel.SetDock(_fitToLimit, Dock.Right);
        sizing.Children.Add(_fitToLimit);
        sizing.Children.Add(_sizeWarning);
        DockPanel.SetDock(sizing, Dock.Bottom);
        root.Children.Add(sizing);
        DockPanel.SetDock(_invalid, Dock.Bottom);
        root.Children.Add(_invalid);

        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new(184) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star) });
        columns.Children.Add(MakeLibrary());
        Grid.SetColumn(_workspace, 1);
        columns.Children.Add(_workspace);
        Grid.SetColumn(_empty, 1);
        columns.Children.Add(_empty);
        root.Children.Add(columns);
        return root;
    }

    private FrameworkElement MakeLibrary()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new(2, GridUnitType.Star) });
        grid.RowDefinitions.Add(_shapeLibraryRow);

        var parts = LibrarySection("PartList", _partList, Buttons(_addPart, _deletePart));
        grid.Children.Add(Frame(parts));

        _shape.Margin = new(0, 3, 0, 3);
        var shapes = LibrarySection("Primitives", _primitiveList, _shape, Buttons(_addShape), Buttons(_duplicateShape, _deleteShape));
        _shapeLibrary = Frame(shapes);
        _shapeLibrary.Margin = new(0, 8, 0, 0);
        Grid.SetRow(_shapeLibrary, 1);
        grid.Children.Add(_shapeLibrary);
        return grid;
    }

    private FrameworkElement MakeWorkspace()
    {
        var grid = new Grid { Margin = new(9, 0, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new(275) });
        var preview = new DockPanel();
        var tools = Buttons(Command("ResetView", _view.ResetView), Command("TopView", _view.TopView), Command("SideView", _view.SideView));
        DockPanel.SetDock(tools, Dock.Top);
        preview.Children.Add(tools);
        var hint = Note("ViewHint");
        DockPanel.SetDock(hint, Dock.Bottom);
        preview.Children.Add(hint);
        preview.Children.Add(_view);
        grid.Children.Add(preview);

        var inspector = new StackPanel();
        inspector.Children.Add(Note("Name", heading: true));
        inspector.Children.Add(_name);
        inspector.Children.Add(NumberRow(_mass));
        inspector.Children.Add(NumberRow(_partSoftness));
        inspector.Children.Add(new Separator { Margin = new(0, 11, 0, 5) });
        inspector.Children.Add(MakeTexturePanel());
        inspector.Children.Add(VectorRow("Size", _size));
        inspector.Children.Add(VectorRow("Position", _position));
        inspector.Children.Add(VectorRow("Rotation", _rotation));
        _customSoftness.Margin = new(0, 8, 0, 1);
        inspector.Children.Add(_customSoftness);
        inspector.Children.Add(_shapeSoftnessRow);
        inspector.Children.Add(_inherited);
        var scroll = new ScrollViewer
        {
            Content = inspector,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var frame = Frame(scroll);
        frame.Margin = new(9, 0, 0, 0);
        Grid.SetColumn(frame, 1);
        grid.Children.Add(frame);
        return grid;
    }

    private FrameworkElement MakeEmptyState()
    {
        var hint = Note("Empty");
        hint.HorizontalAlignment = WpfHorizontalAlignment.Center;
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.TextAlignment = TextAlignment.Center;
        var frame = Frame(hint);
        frame.Margin = new(9, 0, 0, 0);
        return frame;
    }

    private DockPanel LibrarySection(string key, ListBox list, params FrameworkElement[] controls)
    {
        var section = new DockPanel();
        var title = Note(key, heading: true);
        DockPanel.SetDock(title, Dock.Top);
        section.Children.Add(title);
        var actions = new StackPanel();
        foreach (var control in controls) actions.Children.Add(control);
        DockPanel.SetDock(actions, Dock.Bottom);
        section.Children.Add(actions);
        list.Margin = new(0, 2, 0, 4);
        list.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        list.SetResourceReference(Control.BackgroundProperty, "SecondaryButtonBackgroundBrush");
        list.SetResourceReference(Control.BorderBrushProperty, "LineBrush");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        section.Children.Add(list);
        return section;
    }

    private StackPanel NumberRow(NumericField field)
    {
        var label = Note(field.Key, heading: true);
        field.AttachNames(this, field.Key);
        var row = new StackPanel { Margin = new(0, 5, 0, 0) };
        row.Children.Add(label);
        row.Children.Add(WithSlider(field));
        return row;
    }

    private StackPanel VectorRow(string key, NumericField[] fields)
    {
        var row = new StackPanel { Margin = new(0, 4, 0, 0) };
        row.Children.Add(Note(key, heading: true));
        for (var index = 0; index < fields.Length; index++)
        {
            var axis = "XYZ"[index].ToString();
            var field = fields[index];
            field.AttachNames(this, key, axis);
            var input = WithSlider(field);
            input.Margin = new(0, 1, 0, 1);
            var axisLabel = new TextBlock { Text = axis, MinWidth = 19, VerticalAlignment = VerticalAlignment.Center };
            axisLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            DockPanel.SetDock(axisLabel, Dock.Left);
            input.Children.Insert(0, axisLabel);
            row.Children.Add(input);
        }
        return row;
    }

    private static DockPanel WithSlider(NumericField field)
    {
        var row = new DockPanel();
        field.Input.Width = 77;
        DockPanel.SetDock(field.Input, Dock.Right);
        row.Children.Add(field.Input);
        field.Slider.Margin = new(0, 0, 8, 0);
        field.Slider.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(field.Slider);
        return row;
    }

    private Button Command(string key, Action action, bool primary = false)
    {
        var button = new Button { Padding = new(8, 3, 8, 3), Margin = new(0, 2, 5, 2), MinHeight = 32, MinWidth = 0 };
        button.SetResourceReference(StyleProperty, primary ? "SettingsPrimaryActionStyle" : "SettingsActionButtonStyle");
        Identify(button, key, key);
        Translate(key, text => button.Content = text);
        button.Click += (_, _) => action();
        return button;
    }

    private TextBlock Note(string key, bool heading = false)
    {
        var note = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 3),
            FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, heading ? "TextPrimaryBrush" : "TextSecondaryBrush");
        Translate(key, text => note.Text = text);
        return note;
    }

    private static Border Frame(FrameworkElement child)
    {
        var frame = new Border
        {
            Child = child, BorderThickness = new(1), CornerRadius = new(8), Padding = new(9)
        };
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        frame.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        return frame;
    }

    private static ListBoxItem ListRow(string text) => new() { Content = text, Padding = new(7, 5, 7, 5) };

    private static WrapPanel Buttons(params Button[] items)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var item in items) row.Children.Add(item);
        return row;
    }

    private void Identify(DependencyObject control, string id, string name, string? suffix = null)
    {
        AutomationProperties.SetAutomationId(control, Prefix + id);
        Translate(name, text => AutomationProperties.SetName(control, suffix is null ? text : text + " " + suffix));
    }

    private void Translate(string key, Action<string> setText) => _translations.Add((key, setText));

    private static NumericField[] VectorFields(string prefix, double min, double max, int decimals) =>
        [new(prefix + "X", min, max, decimals), new(prefix + "Y", min, max, decimals), new(prefix + "Z", min, max, decimals)];

    private static void MarkInvalid(TextBox input, bool invalid)
    {
        if (invalid) input.BorderBrush = Brushes.IndianRed;
        else input.ClearValue(Control.BorderBrushProperty);
    }

    private sealed class NumericField
    {
        private readonly double _minimum;
        private readonly double _maximum;
        private readonly int _decimals;
        private readonly bool _logarithmic;
        private double _sliderMinimum;
        private double _sliderMaximum;
        private bool _sync;

        internal NumericField(string key, double minimum, double maximum, int decimals, bool logarithmic = false)
        {
            Key = key;
            _minimum = minimum;
            _maximum = maximum;
            _decimals = decimals;
            _logarithmic = logarithmic;
            _sliderMinimum = minimum;
            _sliderMaximum = maximum;
            Input = new() { Padding = new(6, 4, 6, 4), MaxLength = 32 };
            Slider = logarithmic ? new MassSlider(minimum, maximum) : new Slider();
            var step = logarithmic ? .02 : Math.Pow(10, -decimals);
            Slider.SmallChange = step;
            Slider.LargeChange = step * 10;
            Slider.MinWidth = 55;
            Slider.IsMoveToPointEnabled = true;
            Slider.Minimum = ToTrack(minimum);
            Slider.Maximum = ToTrack(maximum);
            Slider.ValueChanged += (_, _) =>
            {
                if (_sync) return;
                var number = Math.Clamp(Math.Round(FromTrack(Slider.Value), _decimals),
                    Math.Max(_minimum, FromTrack(Slider.Minimum)), Math.Min(_maximum, FromTrack(Slider.Maximum)));
                _sync = true;
                Slider.Value = ToTrack(number);
                Input.Text = Number(number);
                _sync = false;
                Edited?.Invoke(number);
            };
            Input.TextChanged += (_, _) =>
            {
                if (_sync) return;
                var value = Read();
                if (value is { } number)
                {
                    _sync = true;
                    SyncSlider(number);
                    _sync = false;
                }
                Edited?.Invoke(value);
            };
        }

        internal string Key { get; }
        internal TextBox Input { get; }
        internal Slider Slider { get; }
        internal event Action<double?>? Edited;

        internal void AttachNames(ThrowingGamePartEditor owner, string key, string? axis = null)
        {
            owner.Identify(Input, Key, key, axis);
            owner.Translate(key, _ => Input.ToolTip = $"{Number(_minimum)} – {Number(_maximum)}");
            owner.Identify(Slider, Key + ".Slider", key, axis);
        }

        internal void SetValue(double number)
        {
            _sync = true;
            Input.Text = Number(number);
            SyncSlider(number);
            _sync = false;
        }

        internal void SetSliderRange(double minimum, double maximum)
        {
            _sliderMinimum = Math.Clamp(minimum, _minimum, _maximum);
            _sliderMaximum = Math.Clamp(maximum, _minimum, _maximum);
            _sync = true;
            SyncSlider(Read() ?? FromTrack(Slider.Value));
            _sync = false;
        }

        private void SyncSlider(double number)
        {
            Slider.Minimum = ToTrack(Math.Min(_sliderMinimum, number));
            Slider.Maximum = ToTrack(Math.Max(_sliderMaximum, number));
            Slider.Value = ToTrack(number);
        }

        internal bool Validate(bool active)
        {
            var valid = !active || Read() is not null;
            MarkInvalid(Input, !valid);
            return valid;
        }

        private double? Read() =>
            (double.TryParse(Input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value)
                || double.TryParse(Input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            && value >= _minimum && value <= _maximum ? value : null;

        private double ToTrack(double value) => _logarithmic ? Math.Log10(value) : value;
        private double FromTrack(double value) => _logarithmic ? Math.Pow(10, value) : value;
        private static string Number(double value) => value.ToString("G", CultureInfo.CurrentCulture);
    }

    // The thumb uses a logarithmic scale so that a small mass can be set with the mouse.
    // Accessibility still exposes kilograms in the same range as the adjacent input.
    private sealed class MassSlider(double minimum, double maximum) : Slider
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new MassSliderPeer(this, minimum, maximum);

        protected override void OnValueChanged(double oldValue, double newValue)
        {
            base.OnValueChanged(oldValue, newValue);
            if (UIElementAutomationPeer.FromElement(this) is MassSliderPeer peer)
                peer.RaisePropertyChangedEvent(RangeValuePatternIdentifiers.ValueProperty, Math.Pow(10, oldValue), Math.Pow(10, newValue));
        }

        private sealed class MassSliderPeer(MassSlider slider, double minimum, double maximum) :
            FrameworkElementAutomationPeer(slider), IRangeValueProvider
        {
            protected override string GetClassNameCore() => nameof(Slider);
            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
            public override object? GetPattern(PatternInterface patternInterface) =>
                patternInterface == PatternInterface.RangeValue ? this : base.GetPattern(patternInterface);

            bool IRangeValueProvider.IsReadOnly => !slider.IsEnabled;
            double IRangeValueProvider.Minimum => minimum;
            double IRangeValueProvider.Maximum => maximum;
            double IRangeValueProvider.Value => Math.Pow(10, slider.Value);
            double IRangeValueProvider.SmallChange => Math.Pow(10, slider.Value + slider.SmallChange) - Math.Pow(10, slider.Value);
            double IRangeValueProvider.LargeChange => Math.Pow(10, slider.Value + slider.LargeChange) - Math.Pow(10, slider.Value);

            void IRangeValueProvider.SetValue(double value)
            {
                if (!slider.IsEnabled) throw new ElementNotEnabledException();
                if (!double.IsFinite(value) || value < minimum || value > maximum)
                    throw new ArgumentOutOfRangeException(nameof(value));
                slider.Value = Math.Log10(value);
            }
        }
    }
}
