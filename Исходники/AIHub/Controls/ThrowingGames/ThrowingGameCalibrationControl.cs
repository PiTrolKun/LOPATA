using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameCalibrationControl : UserControl
{
    private const string Prefix = "ThrowingGames.Calibration.";

    private readonly ThrowingGameCalibrationViewport _viewport;
    private readonly bool _isTop;
    private readonly Action<ThrowingGameCalibrationPose> _changed;
    private readonly AxisControl _x;
    private readonly AxisControl _y;
    private readonly AxisControl _z;
    private readonly Button _reset;
    private readonly TextBlock _title = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _help = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 12) };
    private bool _updatingSliders;

    internal ThrowingGameCalibrationControl(Func<string, string> localize, BitmapSource scene,
        ThrowingGameTerrainCamera camera, ThrowingGameCalibrationPose initial, Action<ThrowingGameCalibrationPose> changed)
    {
        _changed = changed;
        _isTop = camera.View == ThrowingGamePerspective.Top;
        Pose = initial;
        SetId(this, "Workspace");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _help.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var styles = new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        };
        var sliderStyle = (Style)styles[typeof(Slider)];
        _x = new("RotationX", sliderStyle);
        _y = new("RotationY", sliderStyle);
        _z = new("RotationZ", sliderStyle);
        _reset = new Button
        {
            Style = (Style)styles["SettingsActionButtonStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8)
        };
        SetId(_reset, "ResetRotation");

        var adjustments = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        adjustments.Children.Add(_x.Panel);
        adjustments.Children.Add(_y.Panel);
        adjustments.Children.Add(_z.Panel);
        adjustments.Children.Add(_reset);
        var header = new StackPanel();
        header.Children.Add(_title);
        if (!_isTop)
        {
            header.Children.Add(_help);
            header.Children.Add(adjustments);
        }

        _viewport = new ThrowingGameCalibrationViewport(scene, camera);
        SetId(_viewport, "Viewport");
        _viewport.PlacementRequested += PlaceOnFrame;
        var shots = _isTop ? new StackPanel() : header;
        InitializeTrial(localize, shots);
        var frame = new Border
        {
            Child = _viewport,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            MinHeight = 235
        };
        frame.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");

        Content = WithHeader(header, _isTop ? BuildTopTabs(styles, adjustments, WithHeader(shots, frame)) : frame);

        _x.Slider.ValueChanged += RotationChanged;
        _y.Slider.ValueChanged += RotationChanged;
        _z.Slider.ValueChanged += RotationChanged;
        _reset.Click += (_, _) => ApplyPose(UsesUprightPreview
            ? Pose with { RotationY = 0 }
            : Pose with { RotationX = 0, RotationY = 0, RotationZ = 0 }, updateSliders: true);
        Configure(localize);
        UpdateSliders();
        RefreshPreview();
    }

    internal ThrowingGameCalibrationPose Pose { get; private set; }
    private bool UsesUprightPreview => !_isTop && _directed.TargetModeEnabled;
    internal ThrowingGameCalibrationPose PreviewPose => UsesUprightPreview
        ? Pose with { RotationX = 0, RotationZ = 0 }
        : Pose;

    internal void Configure(Func<string, string> localize)
    {
        _title.Text = localize(Prefix + "Title");
        _help.Text = localize(Prefix + "Help");
        AutomationProperties.SetName(this, _title.Text);
        AutomationProperties.SetName(_viewport, localize(Prefix + "Viewport"));
        AutomationProperties.SetHelpText(_viewport, _isTop ? string.Empty : _help.Text);
        _x.Configure(localize);
        _y.Configure(localize);
        _z.Configure(localize);
        _reset.Content = localize(Prefix + "ResetRotation");
        _shot.Configure(localize);
        _directed.Configure(localize);
        _viewport.SetGravityLabels(localize(Prefix + "Gravity"), localize(Prefix + "GravityIntoFrame"),
            localize(Prefix + "GravityTowardViewer"), localize(Prefix + "GravityFreeFall"));
        ConfigureTopTabs(localize);
    }

    internal void PlaceFeet(double u, double v)
    {
        if (u is not (>= 0 and <= 1) || v is not (>= 0 and <= 1)) return;
        ApplyPose(Pose with { FootU = u, FootV = v });
    }

    private void RotationChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingSliders) return;
        ApplyPose(Pose with
        {
            RotationX = UsesUprightPreview ? Pose.RotationX : _x.Slider.Value,
            RotationY = _y.Slider.Value,
            RotationZ = UsesUprightPreview ? Pose.RotationZ : _z.Slider.Value
        });
    }

    private void ApplyPose(ThrowingGameCalibrationPose pose, bool updateSliders = false)
    {
        if (Pose == pose) return;
        if (_isTop && Pose.Gravity != pose.Gravity) ChangeTrialMode();
        Pose = pose;
        if (updateSliders) UpdateSliders();
        RefreshPreview();
        _changed(pose);
    }

    private void UpdateSliders()
    {
        var preview = PreviewPose;
        _updatingSliders = true;
        _x.Slider.Value = preview.RotationX;
        _y.Slider.Value = preview.RotationY;
        _z.Slider.Value = preview.RotationZ;
        _updatingSliders = false;
    }

    private void RefreshPreview()
    {
        var preview = PreviewPose;
        _x.Slider.IsEnabled = !UsesUprightPreview;
        _z.Slider.IsEnabled = !UsesUprightPreview;
        _x.ShowAngle(preview.RotationX);
        _y.ShowAngle(preview.RotationY);
        _z.ShowAngle(preview.RotationZ);
        _reset.IsEnabled = preview.RotationX != 0 || preview.RotationY != 0 || preview.RotationZ != 0;
        _viewport.SetPose(preview);
        RefreshTopViews();
        UpdateTrialCalibration();
    }

    private static void SetId(DependencyObject control, string name) => AutomationProperties.SetAutomationId(control, Prefix + name);

    private sealed class AxisControl
    {
        private readonly string _name;
        private readonly TextBlock _label = new() { TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _angle = new() { MinWidth = 42, TextAlignment = TextAlignment.Right, FontWeight = FontWeights.SemiBold };

        internal AxisControl(string name, Style style, double minimum = ThrowingGameCalibrationPose.MinimumRotation,
            double maximum = ThrowingGameCalibrationPose.MaximumRotation)
        {
            _name = name;
            _label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            _angle.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            var caption = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_angle, Dock.Right);
            caption.Children.Add(_angle);
            caption.Children.Add(_label);

            Slider = new Slider
            {
                Style = style,
                Minimum = minimum,
                Maximum = maximum,
                TickFrequency = 1,
                IsSnapToTickEnabled = true,
                IsMoveToPointEnabled = true,
                SmallChange = 1,
                LargeChange = 15,
                Margin = new Thickness(0, 3, 0, 0)
            };
            SetId(Slider, name);
            AutomationProperties.SetLabeledBy(Slider, _label);
            Panel = new StackPanel { Width = 200, Margin = new Thickness(0, 0, 16, 8) };
            Panel.Children.Add(caption);
            Panel.Children.Add(Slider);
        }

        internal StackPanel Panel { get; }
        internal Slider Slider { get; }

        internal void Configure(Func<string, string> localize)
        {
            _label.Text = localize(Prefix + _name);
            AutomationProperties.SetName(Slider, _label.Text);
        }

        internal void ShowAngle(double degrees) => _angle.Text = degrees.ToString("+0;-0;0", CultureInfo.CurrentCulture) + "°";
    }
}
