using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamePartEditor : UserControl
{
    internal const string Prefix = "ThrowingGames.Parts.";
    private static readonly ThrowingGamePartShape[] Shapes = Enum.GetValues<ThrowingGamePartShape>();
    private readonly ListBox _partList = new();
    private readonly ListBox _primitiveList = new();
    private readonly ComboBox _shape = new() { MinWidth = 100 };
    private readonly TextBox _name = new() { MaxLength = ThrowingGamePart.MaximumNameLength };
    private readonly NumericField _mass = new("Mass", ThrowingGamePart.MinimumMass, ThrowingGamePart.MaximumMass, 2, logarithmic: true);
    private readonly NumericField _partSoftness = new("PartSoftness", 0, 100, 1);
    private readonly NumericField _shapeSoftness = new("ShapeSoftness", 0, 100, 1);
    private readonly NumericField[] _size = VectorFields("Size", ThrowingGamePartPrimitive.MinimumSize, ThrowingGamePartPrimitive.MaximumSize, 3);
    private readonly NumericField[] _position = VectorFields("Position", -ThrowingGamePartPrimitive.MaximumOffset, ThrowingGamePartPrimitive.MaximumOffset, 3);
    private readonly NumericField[] _rotation = VectorFields("Rotation", -ThrowingGamePartPrimitive.MaximumAngle, ThrowingGamePartPrimitive.MaximumAngle, 1);
    private readonly CheckBox _customSoftness = new();
    private readonly List<(string Key, Action<string> SetText)> _translations = [];
    private readonly Dictionary<Guid, (ThrowingGamePartPrimitive[] Primitives, bool Fits)> _sizeChecks = [];
    private readonly ThrowingGamePartViewport _view;
    private readonly TextBlock _invalid;
    private readonly TextBlock _sizeLimit;
    private readonly TextBlock _sizeWarning;
    private readonly TextBlock _inherited;
    private readonly FrameworkElement _shapeSoftnessRow;
    private readonly FrameworkElement _empty;
    private readonly FrameworkElement _workspace;
    private readonly Button _addPart;
    private readonly Button _deletePart;
    private readonly Button _addShape;
    private readonly Button _duplicateShape;
    private readonly Button _deleteShape;
    private readonly Button _fitToLimit;
    private Func<string, string> _localize;
    private bool _refreshing;
    private int _partIndex = -1;
    private int _primitiveIndex = -1;
    private double _maximumPartSize = double.PositiveInfinity;
    private ThrowingGamePartPrimitive[]? _failedFit;

    internal ThrowingGamePartEditor(Func<string, string> localize, ThrowingGamePart[] parts,
        Func<string, string>? resolveTexture = null)
    {
        _localize = localize;
        _resolveTexture = resolveTexture;
        Parts = parts;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        Identify(this, "Workspace", "Title");
        Identify(_partList, "PartList", "PartList");
        Identify(_name, "PartName", "Name");
        Identify(_shape, "Shape", "Shape");
        Identify(_primitiveList, "PrimitiveList", "Primitives");
        Identify(_customSoftness, "CustomSoftness", "CustomSoftness");
        Translate("CustomSoftness", text => _customSoftness.Content = text);

        _view = new(index => _primitiveList.SelectedIndex = index, GetTextureImage);
        _invalid = Note("Invalid");
        AutomationProperties.SetAutomationId(_invalid, Prefix + "Validation");
        AutomationProperties.SetLiveSetting(_invalid, AutomationLiveSetting.Polite);
        _sizeLimit = Note("SizeLimit");
        AutomationProperties.SetAutomationId(_sizeLimit, Prefix + "MaximumSize");
        _sizeWarning = Note("TooLarge");
        AutomationProperties.SetAutomationId(_sizeWarning, Prefix + "SizeWarning");
        AutomationProperties.SetLiveSetting(_sizeWarning, AutomationLiveSetting.Polite);
        _inherited = Note("InheritedSoftness");
        _shapeSoftnessRow = NumberRow(_shapeSoftness);
        _addPart = Command("AddPart", AddPart, primary: true);
        _deletePart = Command("DeletePart", RemovePart);
        _addShape = Command("AddShape", AddShape);
        _duplicateShape = Command("DuplicateShape", DuplicateShape);
        _deleteShape = Command("DeleteShape", RemoveShape);
        _fitToLimit = Command("FitToLimit", FitToLimit);
        _empty = MakeEmptyState();
        _workspace = MakeWorkspace();
        Content = MakeLayout();

        _partList.SelectionChanged += (_, _) =>
        {
            if (!_refreshing) LoadPart(_partList.SelectedIndex);
        };
        _primitiveList.SelectionChanged += (_, _) =>
        {
            if (!_refreshing && _primitiveList.SelectedIndex >= 0)
                LoadPrimitive(_primitiveList.SelectedIndex);
        };
        _name.TextChanged += (_, _) => EditName();
        _customSoftness.Checked += (_, _) => UseShapeSoftness(true);
        _customSoftness.Unchecked += (_, _) => UseShapeSoftness(false);
        _mass.Edited += value => EditPartValue(value, (part, number) => part with { MassKg = number });
        _partSoftness.Edited += value => EditPartValue(value, (part, number) => part with { Softness = number });
        _shapeSoftness.Edited += value =>
        {
            if (SelectedPrimitive?.Softness is not null)
                EditPrimitiveValue(value, (shape, number) => shape with { Softness = number });
        };
        _size[0].Edited += value => EditPrimitiveValue(value, (shape, number) => shape with { SizeX = number });
        _size[1].Edited += value => EditPrimitiveValue(value, (shape, number) => shape with { SizeY = number });
        _size[2].Edited += value => EditPrimitiveValue(value, (shape, number) => shape with { SizeZ = number });
        _position[0].Edited += value => EditPrimitiveValue(value, (shape, number) => shape with { X = number });
        _position[1].Edited += value => EditPrimitiveValue(value, (shape, number) => shape with { Y = number });
        _position[2].Edited += value => EditPrimitiveValue(value, (shape, number) => shape with { Z = number });
        _rotation[0].Edited += value => EditPrimitiveValue(value, (shape, number) => shape with { RotateX = number });
        _rotation[1].Edited += value => EditPrimitiveValue(value, (shape, number) => shape with { RotateY = number });
        _rotation[2].Edited += value => EditPrimitiveValue(value, (shape, number) => shape with { RotateZ = number });

        ReloadPartList(parts.Length == 0 ? -1 : 0);
        Configure(localize);
    }

    internal ThrowingGamePart[] Parts { get; private set; }
    internal bool IsInputValid { get; private set; } = true;
    internal event Action? Changed;
    internal event Action? InputValidityChanged;

    private ThrowingGamePart? SelectedPart => _partIndex >= 0 ? Parts[_partIndex] : null;
    private ThrowingGamePartPrimitive? SelectedPrimitive =>
        SelectedPart is { } part && _primitiveIndex >= 0 ? part.Primitives[_primitiveIndex] : null;

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        foreach (var (key, setText) in _translations) setText(T(key));
        var index = Math.Max(0, _shape.SelectedIndex);
        _shape.Items.Clear();
        foreach (var shape in Shapes) _shape.Items.Add(T(shape.ToString()));
        _shape.SelectedIndex = index;
        RefreshPrimitiveLabels();
        UpdateTexturePanel();
        RefreshValidity();
    }

    internal void SetMaximumPartSize(double maximum)
    {
        var limit = double.IsFinite(maximum) && maximum > 0 ? maximum : double.PositiveInfinity;
        if (_maximumPartSize == limit) return;
        _maximumPartSize = limit;
        _failedFit = null;
        _sizeChecks.Clear();
        foreach (var field in _size) field.SetSliderRange(ThrowingGamePartPrimitive.MinimumSize, limit);
        foreach (var field in _position) field.SetSliderRange(-limit, limit);
        RefreshValidity();
    }

    private void AddPart()
    {
        if (Parts.Length >= ThrowingGamePart.MaximumParts) return;
        var number = Parts.Length + 1;
        var suggested = Format("DefaultPartName", number);
        var name = suggested;
        while (Parts.Any(part => string.Equals(part.Name, name, StringComparison.CurrentCultureIgnoreCase)))
            name = $"{suggested} ({++number})";
        Parts = [.. Parts, new(Guid.NewGuid(), name, MassKg: 1, Softness: 50, [NewPrimitive(ThrowingGamePartShape.Box)])];
        ReloadPartList(Parts.Length - 1);
        Changed?.Invoke();
    }

    private void RemovePart()
    {
        if (_partIndex < 0) return;
        var index = _partIndex;
        _sizeChecks.Remove(Parts[index].Id);
        Parts = Parts.Where((_, current) => current != index).ToArray();
        ReloadPartList(Math.Min(index, Parts.Length - 1));
        Changed?.Invoke();
    }

    private void AddShape()
    {
        if (_shape.SelectedIndex >= 0) AddPrimitive(NewPrimitive(Shapes[_shape.SelectedIndex]));
    }

    private ThrowingGamePartPrimitive NewPrimitive(ThrowingGamePartShape shape)
    {
        var size = Math.Clamp(_maximumPartSize, ThrowingGamePartPrimitive.MinimumSize, .25);
        return new(shape, SizeX: size, SizeY: size, SizeZ: size);
    }

    private void DuplicateShape()
    {
        if (SelectedPrimitive is { } shape) AddPrimitive(shape);
    }

    private void AddPrimitive(ThrowingGamePartPrimitive shape)
    {
        if (SelectedPart is not { } part || part.Primitives.Length >= ThrowingGamePart.MaximumPrimitives) return;
        var next = OffsetBeside(part.Primitives, shape);
        ReplacePart(part with { Primitives = [.. part.Primitives, next] });
        ReloadPrimitiveList(part.Primitives.Length);
        Changed?.Invoke();
    }

    private void RemoveShape()
    {
        if (SelectedPart is not { Primitives.Length: > 1 } part || _primitiveIndex < 0) return;
        var index = _primitiveIndex;
        var remaining = part.Primitives.Where((_, current) => current != index).ToArray();
        ReplacePart(part with { Primitives = remaining });
        ReloadPrimitiveList(Math.Min(index, remaining.Length - 1));
        Changed?.Invoke();
    }

    private void ReloadPartList(int index)
    {
        _refreshing = true;
        _partList.Items.Clear();
        foreach (var part in Parts) _partList.Items.Add(ListRow(part.Name));
        _partList.SelectedIndex = index;
        _refreshing = false;
        LoadPart(index);
    }

    private void LoadPart(int index)
    {
        _partIndex = index;
        _refreshing = true;
        var part = SelectedPart;
        _name.Text = part?.Name ?? "";
        _mass.SetValue(part?.MassKg ?? 1);
        _partSoftness.SetValue(part?.Softness ?? 50);
        _refreshing = false;
        _workspace.Visibility = part is null ? Visibility.Collapsed : Visibility.Visible;
        _empty.Visibility = part is null ? Visibility.Visible : Visibility.Collapsed;
        _shapeLibraryRow.Height = part is null ? new(0) : new(3, GridUnitType.Star);
        _shapeLibrary.Visibility = part is null ? Visibility.Collapsed : Visibility.Visible;
        _addPart.IsEnabled = Parts.Length < ThrowingGamePart.MaximumParts;
        _deletePart.IsEnabled = part is not null;
        ReloadPrimitiveList(part is null ? -1 : 0);
        if (part is not null) _view.ResetView();
    }

    private void ReloadPrimitiveList(int index)
    {
        _refreshing = true;
        _primitiveList.Items.Clear();
        if (SelectedPart is { } part)
            for (var item = 0; item < part.Primitives.Length; item++)
                _primitiveList.Items.Add(ListRow(ShapeLabel(part.Primitives[item], item)));
        _primitiveList.SelectedIndex = index;
        _refreshing = false;
        LoadPrimitive(index);
    }

    private void LoadPrimitive(int index)
    {
        _primitiveIndex = index;
        _refreshing = true;
        if (SelectedPrimitive is { } shape)
        {
            SetVector(_size, shape.SizeX, shape.SizeY, shape.SizeZ);
            SetVector(_position, shape.X, shape.Y, shape.Z);
            SetVector(_rotation, shape.RotateX, shape.RotateY, shape.RotateZ);
            _customSoftness.IsChecked = shape.Softness.HasValue;
            _shapeSoftness.SetValue(shape.Softness ?? SelectedPart!.Softness);
        }
        _refreshing = false;
        UpdatePrimitiveEditor();
    }

    private void UpdatePrimitiveEditor()
    {
        var part = SelectedPart;
        var hasOverride = SelectedPrimitive?.Softness is not null;
        _shapeSoftnessRow.Visibility = hasOverride ? Visibility.Visible : Visibility.Collapsed;
        _inherited.Visibility = hasOverride ? Visibility.Collapsed : Visibility.Visible;
        _addShape.IsEnabled = part is not null && part.Primitives.Length < ThrowingGamePart.MaximumPrimitives;
        _duplicateShape.IsEnabled = _addShape.IsEnabled && SelectedPrimitive is not null;
        _deleteShape.IsEnabled = part is { Primitives.Length: > 1 } && SelectedPrimitive is not null;
        UpdateTexturePanel();
        RefreshValidity();
        UpdateView();
    }

    private void EditName()
    {
        if (_refreshing || SelectedPart is not { } part) return;
        var name = _name.Text.Trim();
        if (ValidName(name) && SetPart(part with { Name = name }))
            ((ListBoxItem)_partList.Items[_partIndex]).Content = name;
        RefreshValidity();
    }

    private void EditPartValue(double? value, Func<ThrowingGamePart, double, ThrowingGamePart> update)
    {
        if (_refreshing || SelectedPart is not { } part) return;
        if (value is { } number) SetPart(update(part, number));
        RefreshValidity();
    }

    private void EditPrimitiveValue(double? value, Func<ThrowingGamePartPrimitive, double, ThrowingGamePartPrimitive> update)
    {
        if (_refreshing || SelectedPrimitive is not { } shape) return;
        if (value is { } number && SetPrimitive(update(shape, number))) UpdateView();
        RefreshValidity();
    }

    private void UseShapeSoftness(bool enabled)
    {
        if (_refreshing || SelectedPart is not { } part || SelectedPrimitive is not { } shape) return;
        var softness = enabled ? shape.Softness ?? part.Softness : (double?)null;
        SetPrimitive(shape with { Softness = softness });
        _shapeSoftness.SetValue(softness ?? part.Softness);
        UpdatePrimitiveEditor();
    }

    private bool SetPart(ThrowingGamePart part)
    {
        if (part == SelectedPart) return false;
        ReplacePart(part);
        Changed?.Invoke();
        return true;
    }

    private void ReplacePart(ThrowingGamePart part)
    {
        var updated = Parts.ToArray();
        updated[_partIndex] = part;
        Parts = updated;
    }

    private bool SetPrimitive(ThrowingGamePartPrimitive shape)
    {
        if (SelectedPart is not { } part || shape == SelectedPrimitive) return false;
        var primitives = part.Primitives.ToArray();
        primitives[_primitiveIndex] = shape;
        return SetPart(part with { Primitives = primitives });
    }

    private void RefreshValidity()
    {
        var active = SelectedPart is not null;
        var fieldsValid = !active || ValidName(_name.Text.Trim());
        MarkInvalid(_name, !fieldsValid);
        fieldsValid &= _mass.Validate(active) & _partSoftness.Validate(active);
        var hasShape = SelectedPrimitive is not null;
        foreach (var fields in new[] { _size, _position, _rotation })
            foreach (var field in fields) fieldsValid &= field.Validate(hasShape);
        fieldsValid &= _shapeSoftness.Validate(SelectedPrimitive?.Softness is not null);
        _invalid.Visibility = fieldsValid ? Visibility.Collapsed : Visibility.Visible;
        var valid = UpdateSizeStatus(fieldsValid) && fieldsValid;
        if (IsInputValid == valid) return;
        IsInputValid = valid;
        InputValidityChanged?.Invoke();
    }

    private bool UpdateSizeStatus(bool fieldsValid)
    {
        var hasLimit = double.IsFinite(_maximumPartSize);
        _sizeLimit.Visibility = hasLimit ? Visibility.Visible : Visibility.Collapsed;
        if (hasLimit) _sizeLimit.Text = Format("SizeLimit", _maximumPartSize);
        var selected = SelectedPart;
        var selectedOversized = hasLimit && selected is not null && !FitsSizeLimit(selected);
        var offendingPart = selectedOversized ? selected : hasLimit ? Parts.FirstOrDefault(part => !FitsSizeLimit(part)) : null;
        _sizeWarning.Visibility = offendingPart is null ? Visibility.Collapsed : Visibility.Visible;
        _fitToLimit.Visibility = selectedOversized ? Visibility.Visible : Visibility.Collapsed;
        _fitToLimit.IsEnabled = fieldsValid;
        if (offendingPart is not null)
        {
            _sizeWarning.Text = Format(selectedOversized ? "SelectedTooLarge" : "TooLarge", offendingPart.Name);
            if (ReferenceEquals(_failedFit, offendingPart.Primitives))
                _sizeWarning.Text += " " + T("CannotFit");
        }
        return offendingPart is null;
    }

    private bool FitsSizeLimit(ThrowingGamePart part)
    {
        if (_sizeChecks.TryGetValue(part.Id, out var cached) && ReferenceEquals(cached.Primitives, part.Primitives))
            return cached.Fits;
        var fits = ThrowingGamePartSizing.Fits(part, _maximumPartSize);
        _sizeChecks[part.Id] = (part.Primitives, fits);
        return fits;
    }

    private void FitToLimit()
    {
        if (SelectedPart is not { } part || !double.IsFinite(_maximumPartSize) || FitsSizeLimit(part)) return;
        if (ThrowingGamePartSizing.Fit(part, _maximumPartSize) is { } fitted)
        {
            _failedFit = null;
            SetPart(fitted);
            LoadPrimitive(_primitiveIndex);
            _view.ResetView();
        }
        else
        {
            _failedFit = part.Primitives;
            RefreshValidity();
        }
    }

    private void UpdateView() => _view.Show(SelectedPart?.Primitives ?? [], _primitiveIndex);

    private void RefreshPrimitiveLabels()
    {
        if (SelectedPart is not { } part) return;
        for (var index = 0; index < _primitiveList.Items.Count; index++)
            ((ListBoxItem)_primitiveList.Items[index]).Content = ShapeLabel(part.Primitives[index], index);
    }

    private string ShapeLabel(ThrowingGamePartPrimitive shape, int index) => Format("PrimitiveLabel", index + 1, T(shape.Shape.ToString()));

    private static bool ValidName(string value) =>
        value.Length is > 0 and <= ThrowingGamePart.MaximumNameLength && !value.Any(char.IsControl);

    private static void SetVector(NumericField[] fields, double x, double y, double z)
    {
        fields[0].SetValue(x);
        fields[1].SetValue(y);
        fields[2].SetValue(z);
    }

    private static ThrowingGamePartPrimitive OffsetBeside(ThrowingGamePartPrimitive[] existing, ThrowingGamePartPrimitive shape)
    {
        const double gap = .015;
        var padding = Radius(shape) + gap;
        var maximum = ThrowingGamePartPrimitive.MaximumOffset;
        var right = existing.Max(item => item.X + Radius(item)) + padding;
        var left = existing.Min(item => item.X - Radius(item)) - padding;
        var x = right <= maximum ? right : left >= -maximum ? left : Math.Clamp(right, -maximum, maximum);
        return shape with { X = x };

        static double Radius(ThrowingGamePartPrimitive item) =>
            Math.Sqrt(item.SizeX * item.SizeX + item.SizeY * item.SizeY + item.SizeZ * item.SizeZ) / 2;
    }

    private string T(string key) => _localize(Prefix + key);
    private string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);
}
