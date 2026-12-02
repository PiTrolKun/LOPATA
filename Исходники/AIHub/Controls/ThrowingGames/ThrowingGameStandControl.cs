using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using Panel = System.Windows.Controls.Panel;
using Slider = System.Windows.Controls.Slider;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameStandControl : UserControl
{
    internal const string Prefix = "ThrowingGames.IntegratedStand.";
    private enum PlacementTool { None, Add, Move }

    private readonly ThrowingGameLauncherScene? _scene;
    private readonly ThrowingGameProjectileSettings _shovel;
    private readonly ThrowingGameLauncherSettings _launcher;
    private readonly ThrowingGameRoundTargetSettings _target;
    private readonly ThrowingGameLauncherViewport? _view;
    private readonly Func<ThrowingGameLauncherViewport>? _createCameraView;
    private readonly ThrowingGameSideStandView? _sideView;
    private readonly Func<ThrowingGameStandInstance[], int?, CancellationToken, ThrowingGameStandTrial> _run;
    private readonly Func<string, BitmapSource?> _resolveTexture;
    private readonly IReadOnlyDictionary<Guid, ThrowingGamePart> _definitions;
    private readonly ComboBox _catalog = new() { DisplayMemberPath = nameof(ThrowingGamePart.Name) };
    private readonly ListBox _placed = new() { MinHeight = 75, MaxHeight = 210, Margin = new(0, 0, 0, 3) };
    private readonly CheckBox _fixed = new() { Margin = new(0, 8, 0, 3) };
    private readonly Slider _yaw = new() { Minimum = -180, Maximum = 180, SmallChange = 1, LargeChange = 15, MinWidth = 65 };
    private readonly TextBox _angle = new() { Width = 62, Margin = new(5, 0, 0, 0), MaxLength = 16 };
    private readonly StackPanel _inspector = new();
    private readonly TextBlock _summary = Note("Setup");
    private readonly TextBlock _status = Note("Status");
    private readonly TextBlock _details = Note("Details");
    private readonly Dictionary<Button, string> _commands = [];
    private readonly Dictionary<FrameworkElement, string> _labels = [];
    private readonly Button _add;
    private readonly Button _move;
    private readonly Button _remove;
    private readonly Button _trialButton;
    private readonly Button _partTrial;
    private readonly Button _replay;
    private readonly Button _stop;
    private Func<string, string> _localize;
    private ThrowingGameStandInstance[] _instances = [];
    private int[] _instanceIndices = [];
    private PlacementTool _tool;
    private bool _refreshing;
    private string _statusKey = "Ready";
    private object[] _statusArgs = [];

    internal ThrowingGameStandControl(Func<string, string> localize, ThrowingGameLauncherScene? scene, MeshGeometry3D? mesh,
        BitmapSource? terrain, Model3D shovelModel, ThrowingGameProjectileSettings shovel, ThrowingGameLauncherSettings? launcher,
        ThrowingGameRoundTargetSettings targetSettings, BitmapSource? targetImage, ThrowingGamePart[] parts,
        ThrowingGameStandPart[] placements, Func<string, BitmapSource?> resolveTexture,
        Func<ThrowingGameStandInstance[], int?, CancellationToken, ThrowingGameStandTrial> run, ThrowingGameSideStandView? sideView = null)
    {
        _localize = localize;
        _scene = scene;
        _shovel = shovel;
        _launcher = launcher ?? new();
        _sideView = sideView;
        _target = targetSettings;
        _run = run;
        _resolveTexture = resolveTexture;
        _definitions = parts.ToDictionary(part => part.Id);
        Placements = placements.ToArray();
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        AutomationProperties.SetAutomationId(this, Prefix + "Workspace");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        FrameworkElement viewport;
        if (sideView is not null)
        {
            sideView.Viewport.EnableStandPlacement(PickViewport);
            viewport = sideView.Viewport;
        }
        else
        {
            ArgumentNullException.ThrowIfNull(scene);
            ArgumentNullException.ThrowIfNull(mesh);
            _animation = new(scene.Run, scene.Forward, scene.FootAt, scene.PlaceFoot, scene.ModelScale);
            _view = new(shovelModel);
            _createCameraView = () =>
            {
                var cameraView = new ThrowingGameLauncherViewport(shovelModel);
                cameraView.ShowStand(scene, mesh, terrain);
                cameraView.SetStandTarget(scene, targetSettings, targetImage);
                cameraView.SetParts(_instances, _resolveTexture);
                return cameraView;
            };
            _view.ShowStand(scene, mesh, terrain);
            _view.SetStandTarget(scene, targetSettings, targetImage);
            _view.EnablePlacement(PickViewport);
            viewport = _view;
        }
        AutomationProperties.SetAutomationId(viewport, Prefix + "Viewport");

        var root = new DockPanel();
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var title = Label("Title");
        title.FontWeight = FontWeights.SemiBold;
        title.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        header.Children.Add(title);
        header.Children.Add(_summary);
        var runButtons = new WrapPanel { Margin = new(0, 3, 0, 6) };
        header.Children.Add(runButtons);
        _trialButton = Command(runButtons, IsSide ? "SideTrial" : "Trial", () => _ = RunAsync(aimAtPart: false), primary: true, id: "Trial");
        _partTrial = Command(runButtons, IsSide ? "SideThrowAtPart" : "ThrowAtPart", () => _ = RunAsync(aimAtPart: true), id: "ThrowAtPart");
        _replay = Command(runButtons, "Replay", Replay);
        _stop = Command(runButtons, "Stop", Stop);

        var scroll = new ScrollViewer
        {
            Width = 274, Margin = new(12, 0, 0, 0), Content = _inspector,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var inspectorFrame = Frame(scroll);
        DockPanel.SetDock(inspectorFrame, Dock.Right);
        root.Children.Add(inspectorFrame);
        _inspector.Margin = new(8);
        _inspector.Children.Add(Label("Catalog"));
        Identify(_catalog, "Catalog");
        _inspector.Children.Add(_catalog);
        var place = new WrapPanel { Margin = new(0, 4, 0, 6) };
        _inspector.Children.Add(place);
        _add = Command(place, "Add", () => SetTool(PlacementTool.Add));
        var empty = Label("Empty");
        empty.Visibility = parts.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _inspector.Children.Add(empty);
        _inspector.Children.Add(Label("PlacedParts"));
        Identify(_placed, "PlacedParts");
        _inspector.Children.Add(_placed);
        var edit = new WrapPanel { Margin = new(0, 3, 0, 3) };
        _inspector.Children.Add(edit);
        _move = Command(edit, "Move", () => SetTool(PlacementTool.Move));
        _remove = Command(edit, "Remove", RemoveSelected);
        Identify(_fixed, "Fixed");
        _inspector.Children.Add(_fixed);
        _inspector.Children.Add(Label("Yaw"));
        var rotation = new DockPanel();
        DockPanel.SetDock(_angle, Dock.Right);
        Identify(_angle, "Yaw", "YawValue");
        Identify(_yaw, "Yaw", "Yaw");
        rotation.Children.Add(_angle);
        rotation.Children.Add(_yaw);
        _inspector.Children.Add(rotation);

        var workspace = new DockPanel();
        var viewButtons = new WrapPanel { Margin = new(0, 0, 0, 3) };
        Command(viewButtons, "ResetView", sideView is null ? _view!.ResetStandView : sideView.Viewport.ResetView);
        Command(viewButtons, "TopView", sideView is null ? _view!.TopStandView : sideView.Viewport.TopStandView);
        DockPanel.SetDock(viewButtons, Dock.Top);
        workspace.Children.Add(viewButtons);
        var footer = new StackPanel { Margin = new(0, 3, 0, 0) };
        footer.Children.Add(_status);
        footer.Children.Add(_details);
        footer.Children.Add(Label("ViewHint"));
        DockPanel.SetDock(footer, Dock.Bottom);
        workspace.Children.Add(footer);
        workspace.Children.Add(Frame(viewport));
        root.Children.Add(workspace);
        Content = root;
        _catalog.ItemsSource = parts;
        _catalog.SelectedIndex = parts.Length == 0 ? -1 : 0;
        _catalog.SelectionChanged += (_, _) => RefreshActions();
        _placed.SelectionChanged += (_, _) => SelectionChanged();
        _fixed.Checked += (_, _) => EditSelected(item => item with { Fixed = true });
        _fixed.Unchecked += (_, _) => EditSelected(item => item with { Fixed = false });
        _yaw.ValueChanged += (_, args) =>
        {
            if (_refreshing) return;
            EditSelected(item => item with { Yaw = Math.Round(args.NewValue, 1) });
            RefreshInspector();
        };
        _angle.TextChanged += (_, _) =>
        {
            if (!_refreshing && (double.TryParse(_angle.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value)
                || double.TryParse(_angle.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                && value is >= -180 and <= 180)
            {
                EditSelected(item => item with { Yaw = value });
                _refreshing = true;
                _yaw.Value = value;
                _refreshing = false;
            }
        };
        _angle.LostKeyboardFocus += (_, _) => RefreshInspector();
        _timer.Tick += (_, _) => RenderTrial();
        Loaded += (_, _) => RefreshActions();
        Unloaded += (_, _) =>
        {
            if (Busy) Stop();
        };
        Configure(localize);
        RefreshPlacements();
        RenderIdle();
        SetReadyStatus();
    }

    internal ThrowingGameStandPart[] Placements { get; private set; }
    internal bool IsSide => _sideView is not null;
    internal bool IsInputValid => _instances.Length == Placements.Length;
    internal event Action? Changed;

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        AutomationProperties.SetName(this, T("Title"));
        foreach (var (button, key) in _commands)
        {
            button.Content = T(key);
            AutomationProperties.SetName(button, T(key));
        }
        foreach (var (element, key) in _labels)
        {
            if (element is TextBlock block) block.Text = T(key);
            else if (element is CheckBox check) check.Content = T(key);
            AutomationProperties.SetName(element, T(key));
        }
        RefreshPlacementList(_placed.SelectedIndex);
        if (_sideView is { } side)
        {
            var length = side.Scene.Surface.Metric ? side.Scene.ShovelLength : ThrowingGameLauncherAnimation.ShovelLength;
            _summary.Text = Format("SideSetup", _shovel.MassKg, side.Setup.Power, _target.DiameterInShovels * length);
        }
        else _summary.Text = Format("Setup", _shovel.MassKg, _launcher.ForceKgf, _launcher.RunBoostPercent,
            _target.DiameterInShovels * _scene!.ShovelLength);
        SetStatus(_statusKey, _statusArgs);
        RefreshDetails();
    }

    internal bool TryPickTerrain(double u, double v) => TryPick(new ThrowingGameZonePoint(u, v));

    private bool TryPick(ThrowingGameZonePoint point)
    {
        if (Busy || !IsEnabled || _tool == PlacementTool.None) return false;
        if (!point.IsValid)
        {
            SetStatus("NoSupport");
            return false;
        }
        var index = _tool == PlacementTool.Move ? _placed.SelectedIndex : -1;
        var proposed = index >= 0 ? Placements[index] with { U = point.X, V = point.Z }
            : _tool == PlacementTool.Add && _catalog.SelectedItem is ThrowingGamePart part
                && Placements.Length < ThrowingGameStandPart.MaximumPlacements
                ? new ThrowingGameStandPart(Guid.NewGuid(), part.Id, point.X, point.Z) : null;
        if (proposed is null) return false;
        if (!_definitions.TryGetValue(proposed.PartId, out var definition)
            || PlaceInstance(proposed, definition) is null)
        {
            SetStatus("NoSupport");
            return false;
        }
        _tool = PlacementTool.None;
        if (index >= 0) Placements = Placements.Select((item, i) => i == index ? proposed : item).ToArray();
        else
        {
            index = Placements.Length;
            Placements = [.. Placements, proposed];
        }
        PlacementChanged(index);
        return true;
    }

    private void PickViewport(ThrowingGameZonePoint? ground, int? part)
    {
        if (Busy || !IsEnabled) return;
        if (_tool != PlacementTool.None)
        {
            if (ground is { } point) TryPick(point);
            else SetStatus("NoSupport");
        }
        else if (part is { } index && index >= 0 && index < _instanceIndices.Length)
            _placed.SelectedIndex = _instanceIndices[index];
    }

    private void SetTool(PlacementTool tool)
    {
        if (Busy) return;
        _tool = _tool == tool ? PlacementTool.None : tool;
        if (_tool == PlacementTool.None) SetReadyStatus();
        else if (IsSide) SetStatus(_tool == PlacementTool.Add ? "SidePickAdd" : "SidePickMove");
        else SetStatus(_tool == PlacementTool.Add ? "PickAdd" : "PickMove");
    }

    private void RemoveSelected()
    {
        var selected = _placed.SelectedIndex;
        if (selected < 0 || Busy) return;
        _tool = PlacementTool.None;
        Placements = Placements.Where((_, index) => index != selected).ToArray();
        PlacementChanged(Math.Min(selected, Placements.Length - 1));
    }

    private void EditSelected(Func<ThrowingGameStandPart, ThrowingGameStandPart> edit)
    {
        var index = _placed.SelectedIndex;
        if (_refreshing || Busy || index < 0) return;
        var proposed = edit(Placements[index]);
        if (proposed == Placements[index]) return;
        Placements = Placements.Select((item, i) => i == index ? proposed : item).ToArray();
        _tool = PlacementTool.None;
        PlacementChanged(index, refreshList: false);
    }

    private void PlacementChanged(int selected, bool refreshList = true)
    {
        CancelPlayback();
        _lastTrial = null;
        if (refreshList) RefreshPlacementList(selected);
        RefreshPlacements();
        RenderIdle();
        _view?.ShowTrail(null, default);
        SetReadyStatus();
        RefreshDetails();
        Changed?.Invoke();
    }

    private void RefreshPlacements()
    {
        var previous = _instances;
        var existing = previous.ToDictionary(instance => instance.Placement.Id);
        var instances = new List<ThrowingGameStandInstance>();
        var indices = new List<int>();
        for (var index = 0; index < Placements.Length; index++)
        {
            var placement = Placements[index];
            if (!_definitions.TryGetValue(placement.PartId, out var definition)) continue;
            var instance = existing.TryGetValue(placement.Id, out var current) && current.Placement == placement
                ? current : PlaceInstance(placement, definition);
            if (instance is null) continue;
            indices.Add(index);
            instances.Add(instance);
        }
        _instances = instances.ToArray();
        _instanceIndices = indices.ToArray();
        var selected = Array.IndexOf(_instanceIndices, _placed.SelectedIndex);
        if (_sideView is { } side) side.SetParts(_instances, _resolveTexture, selected);
        else if (_instances.Length == previous.Length && _instances.Zip(previous).All(pair =>
            pair.First.Placement.Id == pair.Second.Placement.Id && pair.First.Pose == pair.Second.Pose))
        {
            _view!.UpdateParts(_instances.Select(instance => instance.Pose).ToArray());
            _view.SelectPart(selected);
        }
        else _view!.SetParts(_instances, _resolveTexture, selected);
        RefreshActions();
    }

    private ThrowingGameStandInstance? PlaceInstance(ThrowingGameStandPart placement, ThrowingGamePart part) =>
        _sideView is { } side ? ThrowingGameStandPhysics.TryPlaceSide(side.Scene, placement, part)
            : ThrowingGameStandPhysics.TryPlace(_scene!, placement, part);

    private void RefreshPlacementList(int selected)
    {
        _refreshing = true;
        _placed.Items.Clear();
        for (var index = 0; index < Placements.Length; index++)
            _placed.Items.Add(Format("PlacementLabel", index + 1, _definitions.TryGetValue(Placements[index].PartId, out var part)
                ? part.Name : T("UnknownPart")));
        _placed.SelectedIndex = selected >= 0 && selected < Placements.Length ? selected : -1;
        _refreshing = false;
        RefreshInspector();
    }

    private void SelectionChanged()
    {
        if (_refreshing) return;
        if (_tool == PlacementTool.Move)
        {
            _tool = PlacementTool.None;
            SetReadyStatus();
        }
        var index = Array.IndexOf(_instanceIndices, _placed.SelectedIndex);
        if (_sideView is { } side) side.Viewport.SelectStandPart(index);
        else _view!.SelectPart(index);
        RefreshInspector();
        RefreshActions();
    }

    private void RefreshInspector()
    {
        _refreshing = true;
        var selected = _placed.SelectedIndex;
        _fixed.IsChecked = selected >= 0 && Placements[selected].Fixed;
        _yaw.Value = selected >= 0 ? Placements[selected].Yaw : 0;
        _angle.Text = selected >= 0 ? Placements[selected].Yaw.ToString("0.#", CultureInfo.CurrentCulture) : "";
        _refreshing = false;
    }

    private void SetReadyStatus() => SetStatus(IsInputValid ? "Ready" : "InvalidPlacements");

    private void RefreshActions()
    {
        var selected = _placed.SelectedIndex >= 0;
        var supported = Array.IndexOf(_instanceIndices, _placed.SelectedIndex) >= 0;
        _inspector.IsEnabled = !Busy;
        _add.IsEnabled = _catalog.SelectedIndex >= 0 && Placements.Length < ThrowingGameStandPart.MaximumPlacements;
        _move.IsEnabled = selected && _definitions.ContainsKey(Placements[_placed.SelectedIndex].PartId);
        _remove.IsEnabled = selected;
        _fixed.IsEnabled = _yaw.IsEnabled = _angle.IsEnabled = selected;
        _trialButton.IsEnabled = !Busy && IsInputValid;
        _partTrial.IsEnabled = !Busy && IsInputValid && supported;
        _replay.IsEnabled = !Busy && _lastTrial is not null;
        _stop.IsEnabled = Busy;
    }

    private string T(string key) => _localize(Prefix + key);
    private string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);

    private void SetStatus(string key, params object[] args)
    {
        _statusKey = key;
        _statusArgs = args;
        _status.Text = Format(key, args);
    }

    private Button Command(Panel panel, string key, Action action, bool primary = false, string? id = null)
    {
        var button = new Button { Padding = new(9, 4, 9, 4), Margin = new(0, 2, 6, 2) };
        button.SetResourceReference(StyleProperty, primary ? "SettingsPrimaryActionStyle" : "SettingsActionButtonStyle");
        AutomationProperties.SetAutomationId(button, Prefix + (id ?? key));
        button.Click += (_, _) => action();
        panel.Children.Add(button);
        _commands.Add(button, key);
        return button;
    }

    private TextBlock Label(string key)
    {
        var label = Note(key + "Label");
        _labels.Add(label, key);
        return label;
    }

    private void Identify(FrameworkElement element, string key, string? id = null)
    {
        AutomationProperties.SetAutomationId(element, Prefix + (id ?? key));
        _labels.Add(element, key);
    }

    private static TextBlock Note(string key)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 3, 0, 3) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetAutomationId(text, Prefix + key);
        return text;
    }

    private static Border Frame(FrameworkElement child)
    {
        var frame = new Border { Child = child, BorderThickness = new(1), CornerRadius = new(7), ClipToBounds = true };
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        return frame;
    }
}
