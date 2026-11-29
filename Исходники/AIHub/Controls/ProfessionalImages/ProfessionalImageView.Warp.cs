using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIHub.Services;
using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;
using Point = System.Windows.Point;
using Slider = System.Windows.Controls.Slider;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private sealed class WarpStroke(ProfessionalImageProject project, ProfessionalImageLayerMovement movement,
        ProfessionalImageLayerPixels original, ProfessionalImageRegion? selection, BitmapSource basis, Point center,
        ProfessionalImageWarpMode mode, int radius, double pressure)
    {
        internal ProfessionalImageProject Project { get; } = project;
        internal ProfessionalImageLayerMovement Movement { get; } = movement;
        internal ProfessionalImageLayerPixels Original { get; } = original;
        internal ProfessionalImageRegion? Selection { get; } = selection;
        internal BitmapSource Basis { get; } = basis;
        internal Point Center { get; set; } = center;
        internal Point Sampled { get; set; } = center;
        internal ProfessionalImageWarpMode Mode { get; } = mode;
        internal int Radius { get; } = radius;
        internal double Pressure { get; } = pressure;
        internal bool FollowsPointer => ProfessionalImageTransform.MovesWithPointer(Mode);
        internal ProfessionalImageTransform.WarpBuffer? Buffer { get; set; }
        internal LayerMask? Allowed { get; set; }
        internal Task? Work { get; set; }
        internal WriteableBitmap? Preview { get; set; }
        internal Exception? Error { get; set; }
    }

    private ProfessionalImageWarpMode _warpMode = ProfessionalImageWarpMode.Shift;
    private WarpStroke? _warpStroke;
    private ProfessionalImageVersion? _warpLookupVersion;
    private readonly DispatcherTimer _warpTimer = new() { Interval = TimeSpan.FromMilliseconds(70) };
    private readonly Slider _warpRadius = new() { Minimum = 4, Maximum = 300, Value = 38, TickFrequency = 1 };
    private readonly Slider _warpPressure = new() { Minimum = 5, Maximum = 75, Value = 32, TickFrequency = 1 };
    private readonly WrapPanel _warpControls = new() { Visibility = Visibility.Collapsed };
    private readonly System.Windows.Shapes.Ellipse _warpRing = new() { StrokeThickness = 1, Visibility = Visibility.Collapsed };

    private void ConfigureWarpOverlay()
    {
        var overlay = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        _warpRing.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        overlay.Children.Add(_warpRing);
        _workSurface.Children.Add(overlay);
        _warpTimer.Tick += (_, _) => QueueWarpStamp();
        Unloaded += (_, _) => CancelWarp();
        _workSurface.MouseLeave += (_, _) => _warpRing.Visibility = Visibility.Collapsed;
    }

    private void AddWarpControls(WrapPanel tools)
    {
        AddControl(_warpRadius, "WarpRadius");
        AddControl(_warpPressure, "WarpPressure");
        tools.Children.Add(_warpControls);

        void AddControl(Slider slider, string key)
        {
            var label = new TextBlock { Text = T(key), VerticalAlignment = VerticalAlignment.Center, Margin = new(6, 0, 4, 0) };
            _warpControls.Children.Add(label);
            slider.Width = 88;
            slider.VerticalAlignment = VerticalAlignment.Center;
            slider.IsSnapToTickEnabled = true;
            slider.AutoToolTipPlacement = AutoToolTipPlacement.TopLeft;
            slider.ToolTip = label.Text;
            AutomationProperties.SetName(slider, label.Text);
            AutomationProperties.SetLabeledBy(slider, label);
            AutomationProperties.SetAutomationId(slider, "ProfessionalImage." + key);
            _warpControls.Children.Add(slider);
        }
    }

    private bool BeginWarp(Point pointer)
    {
        if (!CanEditGeometry || ObjectPlacementIsDraft || _project is not { } project || _canvasImage.Source is not BitmapSource basis)
            return false;
        if (_layerMovement is not { } movement)
        {
            if (_warpLookupVersion is not null) _status.Text = T("WarpPreparing");
            return false;
        }
        if ((LayerUnder(pointer) ?? LayerUnder(pointer, includeWhole: true)) is not { } layer) return false;
        if (layer.Layer.Vector is not null)
        {
            _status.Text = T("WarpUseTransformForSvg");
            return false;
        }
        if (!_workSurface.CaptureMouse()) return false;
        _warpStroke = new(project, movement, layer, CanMarkPixels ? _region : null, basis, ToImagePixels(pointer, ImageScreenBounds()),
            _warpMode, (int)_warpRadius.Value, _warpPressure.Value / 100);
        SelectCanvasLayer(layer.Layer.Id);
        _workSurface.Focus();
        ShowWarpPointer(pointer);
        QueueWarpStamp();
        _warpTimer.Start();
        return true;
    }

    private void ShowWarpPointer(Point pointer)
    {
        var image = ImageScreenBounds();
        if (!CanEditGeometry || !image.Contains(pointer) || !SelectionViewport().Contains(pointer))
        {
            _warpRing.Visibility = Visibility.Collapsed;
            return;
        }
        _warpRing.Width = _warpRadius.Value * 2 * image.Width / _imageFrame.Width;
        _warpRing.Height = _warpRadius.Value * 2 * image.Height / _imageFrame.Height;
        PlaceHandle(_warpRing, pointer);
        _warpRing.Visibility = Visibility.Visible;
        if (_warpStroke is { } stroke) stroke.Center = ToImagePixels(pointer, image);
    }

    private void QueueWarpStamp()
    {
        if (_warpStroke is not { } stroke || _warpRing.Visibility != Visibility.Visible ||
            stroke.Work is { IsCompleted: false }) return;
        var previous = stroke.Sampled;
        var center = stroke.Center;
        if (stroke.FollowsPointer && (center - previous).Length < .01) return;
        stroke.Sampled = center;
        stroke.Work = RenderWarpStampAsync(stroke, previous, center);
    }

    private ProfessionalImageRegion? ApplyWarpSample(WarpStroke stroke, Point previous, Point center)
    {
        var version = stroke.Movement.Version;
        if (stroke.Buffer is null)
        {
            var padded = ProfessionalImageTransform.PadForWarp(stroke.Original, version.Width, version.Height);
            var baseline = stroke.Mode == ProfessionalImageWarpMode.Restore
                ? _store.ReadWarpBaseline(stroke.Project, version, stroke.Original.Layer)
                    ?? throw new InvalidOperationException("ProfessionalImage.WarpNothingToRestore")
                : null;
            stroke.Buffer = new(padded, baseline);
            var allowed = stroke.Selection is { } selection
                ? _store.ReadMask(stroke.Project, selection, version.Width, version.Height) : null;
            if (_store.ObjectPlacementProtection(stroke.Project, version) is { } pins)
                allowed = allowed is null ? pins.Invert() : allowed.Difference(pins);
            stroke.Allowed = allowed;
        }
        return stroke.FollowsPointer
            ? stroke.Buffer.Drag(previous.X, previous.Y, center.X, center.Y, stroke.Radius, stroke.Pressure,
                stroke.Mode, version.Width, stroke.Allowed)
            : stroke.Buffer.Stamp(center.X, center.Y, stroke.Radius, stroke.Pressure, stroke.Mode, version.Width, stroke.Allowed);
    }

    private async Task RenderWarpStampAsync(WarpStroke stroke, Point previous, Point center)
    {
        try
        {
            var result = await Task.Run(() =>
            {
                var dirty = ApplyWarpSample(stroke, previous, center);
                return (Dirty: dirty, Pixels: dirty is null ? null : ProfessionalImageWarpPreview.RenderRegion(stroke.Movement, stroke.Buffer!, dirty));
            });
            if (!ReferenceEquals(_warpStroke, stroke) || result.Dirty is not { } area || result.Pixels is not { } pixels) return;
            if (stroke.Preview is null)
            {
                var basis = stroke.Basis.Format == PixelFormats.Bgra32 ? stroke.Basis
                    : new FormatConvertedBitmap(stroke.Basis, PixelFormats.Bgra32, null, 0);
                stroke.Preview = new(basis);
                _layerMovePreview.Source = stroke.Preview;
                _canvasImage.Visibility = Visibility.Hidden;
                _layerMovePreview.Visibility = Visibility.Visible;
            }
            stroke.Preview.WritePixels(new Int32Rect(area.X, area.Y, area.Width, area.Height), pixels, area.Width * 4, 0);
        }
        catch (Exception error)
        {
            stroke.Error = error;
            if (ReferenceEquals(_warpStroke, stroke))
            {
                CancelWarp();
                _status.Text = _localize(error.Message);
            }
        }
    }

    private async Task FinishWarpAsync(Point pointer)
    {
        if (_warpStroke is not { } stroke) return;
        ShowWarpPointer(pointer);
        var previous = stroke.Sampled;
        var center = stroke.Center;
        _warpStroke = null;
        _warpTimer.Stop();
        _warpRing.Visibility = Visibility.Collapsed;
        if (_workSurface.IsMouseCaptured) _workSurface.ReleaseMouseCapture();
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _attempt = attempt;
        UpdateCommands();
        var saved = false;
        try
        {
            if (stroke.Work is { } work) await work;
            if (stroke.Error is { } error) throw error;
            saved = await Task.Run(() =>
            {
                attempt.Token.ThrowIfCancellationRequested();
                if (stroke.FollowsPointer && (center - previous).Length >= .01)
                    ApplyWarpSample(stroke, previous, center);
                if (stroke.Buffer is not { HasChanges: true } buffer) return false;
                var below = buffer.HasFeatheredEdge ? ProfessionalImageWarpPreview.RenderBelow(stroke.Movement, buffer) : null;
                attempt.Token.ThrowIfCancellationRequested();
                var version = _store.CommitLayerTransform(stroke.Project, stroke.Movement.Version, stroke.Original,
                    buffer.ToLayer(below), localWarp: true);
                return version.Id != stroke.Movement.Version.Id;
            }, attempt.Token);
        }
        finally
        {
            ClearGeometryPreview();
            _attempt = null;
            if (saved)
            {
                ShowAccepted();
                _status.Text = T("WarpApplied");
            }
        }
    }

    private async void PrepareWarpLookup(ProfessionalImageProject project, ProfessionalImageVersion version)
    {
        if (ReferenceEquals(_warpLookupVersion, version)) return;
        _warpLookupVersion = version;
        try
        {
            var movement = await Task.Run(() => _store.ReadMoveLayers(project, version));
            if (ReferenceEquals(_project, project) && ReferenceEquals(project.CurrentVersion, version) && WarpActive && CanEditGeometry)
            {
                _layerMovement = movement;
                if (_status.Text == T("WarpPreparing")) _status.Text = "";
            }
        }
        catch (Exception error)
        {
            if (ReferenceEquals(_project, project) && ReferenceEquals(project.CurrentVersion, version) && WarpActive)
                _status.Text = _localize(error.Message);
        }
        finally
        {
            if (ReferenceEquals(_warpLookupVersion, version)) _warpLookupVersion = null;
        }
    }

    private void CancelWarp()
    {
        _warpTimer.Stop();
        _warpRing.Visibility = Visibility.Collapsed;
        if (_warpStroke is null) return;
        _warpStroke = null;
        ClearGeometryPreview();
        if (_workSurface.IsMouseCaptured) _workSurface.ReleaseMouseCapture();
    }
}
