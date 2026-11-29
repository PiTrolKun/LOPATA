using System.Windows.Input;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private ProfessionalImageRegion? _selectionWheelBase;
    private double _selectionWheelFactor = 1;

    private bool ScaleSelectedFrame(int delta)
    {
        if (_canvasImage.Source is not BitmapSource image || _region is not { MaskSha256: null } region ||
            _project is not { } project || _viewVersion is not null || _attempt is not null || Pending is not null ||
            _frameDrag is not null || ObjectPlacementIsDraft || delta == 0)
            return false;

        var initial = _selectionWheelBase ??= region;
        var modelLimit = ImageGenerationCatalog.Get(EffectiveModel(project, ProfessionalImageOperation.Edit)).MaximumSide;
        var maximumWidth = AllowsCanvasExpansion ? Math.Max(modelLimit, initial.Width) : image.PixelWidth;
        var maximumHeight = AllowsCanvasExpansion ? Math.Max(modelLimit, initial.Height) : image.PixelHeight;
        var maximum = Math.Min((double)maximumWidth / initial.Width, (double)maximumHeight / initial.Height);
        _selectionWheelFactor = Math.Clamp(_selectionWheelFactor * Math.Pow(1.15, delta / (double)Mouse.MouseWheelDeltaForOneLine),
            0.0625, maximum);
        ResizeSelectedFrame(initial, _selectionWheelFactor, image);
        return true;
    }

    private bool RestoreSelectedFrame()
    {
        if (_canvasImage.Source is not BitmapSource image || _region is not { MaskSha256: null } ||
            _selectionWheelBase is not { } initial || _attempt is not null || Pending is not null ||
            _frameDrag is not null || ObjectPlacementIsDraft)
            return false;
        ResetSelectionWheelState();
        ResizeSelectedFrame(initial, 1, image);
        return true;
    }

    private void ResizeSelectedFrame(ProfessionalImageRegion initial, double scale, BitmapSource image)
    {
        var width = Math.Max(1, (int)Math.Round(initial.Width * scale));
        var height = Math.Max(1, (int)Math.Round(initial.Height * scale));
        var x = initial.X + (int)Math.Round((initial.Width - width) / 2d);
        var y = initial.Y + (int)Math.Round((initial.Height - height) / 2d);
        if (!AllowsCanvasExpansion)
        {
            x = Math.Clamp(x, 0, image.PixelWidth - width);
            y = Math.Clamp(y, 0, image.PixelHeight - height);
        }
        _region = new(x, y, width, height);
        DrawRegions();
        UpdateCommands();
    }

    private void ResetSelectionWheelState()
    {
        _selectionWheelBase = null;
        _selectionWheelFactor = 1;
    }
}
