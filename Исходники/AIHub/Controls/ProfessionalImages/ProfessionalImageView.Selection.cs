using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Controls.VideoEditor;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using Image = System.Windows.Controls.Image;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private readonly ComboBox _objectChoices = new() { Visibility = Visibility.Collapsed };
    private readonly Dictionary<(string, Color), BitmapSource> _maskPreviews = new();
    private ProfessionalObjectResult? _objectSelection;

    private void ConfigureSelection()
    {
        AutomationProperties.SetName(_objectChoices, T("ObjectChoices"));
        AutomationProperties.SetAutomationId(_objectChoices, "ProfessionalImage.ObjectChoices");
        _objectChoices.SelectionChanged += (_, _) =>
        {
            if (_objectSelection is not { } picking || _objectChoices.SelectedIndex < 0) return;
            _region = picking.Options[_objectChoices.SelectedIndex];
            DrawRegions();
            UpdateCommands();
        };
    }

    private void ClearSelection()
    {
        _permitPinnedEdit.IsChecked = false;
        CancelTransform();
        CancelWarp();
        ReleaseLayerDrag();
        CancelCanvasStroke();
        ReleaseFrameDrag();
        ClearObjectPlacement();
        ResetSelectionWheelState();
        _region = null;
        ClearObjectSelection();
    }

    private void ClearObjectSelection()
    {
        _objectSelection = null;
        _objectChoices.ItemsSource = null;
        _objectChoices.Visibility = Visibility.Collapsed;
    }

    private async Task SelectObjectAsync(int x, int y)
    {
        if (_project is not { } project || _canvasImage.Source is not BitmapSource frame) return;
        var controller = ApplicationBackgroundOperations.Current;
        if (controller?.BlocksNewWork == true)
        {
            _status.Text = T("JobBusy");
            return;
        }
        using var audit = ComponentAudit.CaptureOperation();
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _attempt = attempt;
        var selectedCandidate = _candidate?.Id;
        _status.Text = T("Preparing");
        UpdateCommands();
        try
        {
            if (!await LayerSamPoints.PrepareAsync(false, null, attempt.Token))
            {
                var setup = new VideoPreparationWindow(OwnerWindow, _localize, T("SamComponents"),
                    LayerSamPoints.PrepareAsync, attempt.Token);
                if (BackgroundUserDecision.ShowDialog(setup, OwnerWindow, attempt.Token) != true)
                {
                    _status.Text = T("Canceled");
                    return;
                }
            }
            var source = PreviewSource(project);
            if (source is null) return;
            if (SaveSceneSetupBeforeWork is { } saveScene) await saveScene();
            var work = new ProfessionalObjectWork(_store);
            var state = await Task.Run(() => work.Capture(project, source, selectedCandidate, x, y, T("ObjectSelectionTag")), attempt.Token);
            _status.Text = T("SelectingObject");
            var result = await work.RunAsync(state, attempt.Token);
            ShowObjectResult(result);
            _observedOperation = null;
            if (IsVisible && OwnerWindow.IsVisible) controller?.Acknowledge(state.Id);
        }
        catch (OperationCanceledException)
        {
            if (Pending is null) _status.Text = T("Canceled");
        }
        finally
        {
            _attempt = null;
            UpdateCommands();
        }
    }

    private BitmapSource? PreviewSource(ProfessionalImageProject project) => _candidate is { } candidate
        ? candidate.SourceVersionId is not null && CanCompose(project, candidate)
            ? _store.PreviewAcceptance(project, candidate).Bitmap : _store.GetBitmap(project, candidate)
        : (_viewVersion ?? project.CurrentVersion) is { } version ? _store.GetBitmap(project, version) : null;

    internal bool OpenBackgroundSelection(string folder, string id)
    {
        if (!CanLeave() || new ProfessionalObjectWork(_store).OpenResult(folder, id) is not { } result) return false;
        if (!OpenBackgroundResult(folder, result.Input.CandidateId)) return false;
        return ShowObjectResult(result);
    }

    private bool ShowObjectResult(ProfessionalObjectResult result)
    {
        if (_project is not { } project || _canvasImage.Source is not BitmapSource frame ||
            project.Id != result.Input.ProjectId || project.CurrentVersionId != result.Input.BaseVersionId ||
            _candidate?.Id != result.Input.CandidateId || frame.PixelWidth != result.Input.Width || frame.PixelHeight != result.Input.Height)
        {
            _status.Text = T("ObjectSelectionStale");
            return false;
        }
        ClearSelection();
        if (result.Options.Length == 0)
        {
            _status.Text = T("ObjectNotFound");
            return true;
        }
        foreach (var option in result.Options)
            _store.ReadMask(project, option, frame.PixelWidth, frame.PixelHeight);
        _objectSelection = result;
        _objectChoices.ItemsSource = result.Options.Select((_, index) => string.Format(T("ObjectChoice"), index + 1)).ToArray();
        _objectChoices.Visibility = result.Options.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        _objectChoices.SelectedIndex = 0;
        _status.Text = T("ObjectSelected");
        return true;
    }

    private bool DrawMask(Canvas canvas, ProfessionalImageRegion region, Brush brush, int width, int height)
    {
        if (region.MaskSha256 is not { } hash || _project is not { } project || brush is not SolidColorBrush solid ||
            !region.Fits(width, height)) return false;
        if (!_maskPreviews.TryGetValue((hash, solid.Color), out var preview))
        {
            var mask = _store.ReadMask(project, region, width, height);
            var scale = Math.Max(1d, Math.Max(region.Width, region.Height) / 1100d);
            var drawWidth = Math.Max(1, (int)Math.Ceiling(region.Width / scale));
            var drawHeight = Math.Max(1, (int)Math.Ceiling(region.Height / scale));
            var color = solid.Color;
            uint tint = (104u << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
            var pixels = new uint[drawWidth * drawHeight];
            for (var y = 0; y < drawHeight; y++)
            {
                var row = (region.Y + y * region.Height / drawHeight) * width + region.X;
                for (var x = 0; x < drawWidth; x++)
                    if (mask[row + x * region.Width / drawWidth]) pixels[y * drawWidth + x] = tint;
            }
            preview = BitmapSource.Create(drawWidth, drawHeight, 96, 96, PixelFormats.Bgra32, null, pixels, drawWidth * 4);
            preview.Freeze();
            if (_maskPreviews.Count >= 12) _maskPreviews.Clear();
            _maskPreviews[(hash, solid.Color)] = preview;
        }
        var visual = new Image { Source = preview, Stretch = Stretch.Fill, Width = region.Width, Height = region.Height,
            IsHitTestVisible = false };
        Canvas.SetLeft(visual, region.X);
        Canvas.SetTop(visual, region.Y);
        canvas.Children.Add(visual);
        return true;
    }
}
