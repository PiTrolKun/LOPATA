using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using Cursors = System.Windows.Input.Cursors;
using MenuItem = System.Windows.Controls.MenuItem;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private enum TextMode { Plain, Description, Contour }
    private TextMode? _placingText;
    private ProfessionalImageTextAttempt? _failedText;
    private bool _textPoints, _textDrawing;
    private readonly List<Point> _textPath = [];
    private readonly WrapPanel _textPathTools = new() { Visibility = Visibility.Collapsed };
    private readonly System.Windows.Shapes.Path _textGuide = new() { IsHitTestVisible = false, StrokeThickness = 2 };
    private Rect _textGuideBounds = Rect.Empty;
    private Button _textTool = null!, _textFreeButton = null!, _textPointsButton = null!, _textPathDone = null!;
    private readonly Button _textRetry;

    private bool CanStartText => _project is not null && _candidate is null && _viewVersion is null &&
        _attempt is null && Pending is null && !ObjectPlacementIsDraft;

    private void AddTextControls(WrapPanel tools)
    {
        _textTool = Compact("TextTool", () =>
        {
            var menu = _textTool.ContextMenu;
            menu.IsOpen = true;
        });
        var menu = new ContextMenu { PlacementTarget = _textTool,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, Template = FlatListTemplates.Menu };
        menu.SetResourceReference(ContextMenu.BackgroundProperty, "PanelBrush");
        menu.SetResourceReference(ContextMenu.ForegroundProperty, "TextPrimaryBrush");
        AddMenu("TextPlain", TextMode.Plain);
        AddMenu("TextDescribe", TextMode.Description);
        AddMenu("TextContour", TextMode.Contour);
        _textTool.ContextMenu = menu;
        tools.Children.Add(_textTool);
        _textFreeButton = Compact("TextPathPencil", () => SetTextPathTool(false));
        _textPointsButton = Compact("TextPathPoints", () => SetTextPathTool(true));
        _textPathDone = Compact("TextPathContinue", OpenTextPathDialog);
        _textPathTools.Children.Add(_textFreeButton);
        _textPathTools.Children.Add(_textPointsButton);
        _textPathTools.Children.Add(_textPathDone);
        _textPathTools.Children.Add(Compact("Cancel", () => { CancelTextPlacement(); UpdateCommands(); }));
        tools.Children.Add(_textPathTools);
        _textGuide.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentBrush");
        _workSurface.Children.Add(_textGuide);
        _workSurface.LayoutUpdated += (_, _) => DrawTextPath();
        _actual.ScrollChanged += (_, _) => DrawTextPath();

        void AddMenu(string key, TextMode mode)
        {
            var item = new MenuItem { Header = T(key), Template = FlatListTemplates.Item };
            AutomationProperties.SetAutomationId(item, "ProfessionalImage." + key);
            item.Click += (_, _) => Safe(() => SelectTextMode(mode));
            menu.Items.Add(item);
        }

        Button Compact(string key, Action action)
        {
            var button = ButtonFor(key, action);
            button.Padding = new Thickness(key == "TextTool" ? 20 : 11, 3, key == "TextTool" ? 20 : 11, 3);
            button.MinWidth = 0;
            button.Height = 29;
            button.Margin = new Thickness(0, 0, 5, 0);
            return button;
        }
    }

    private void SelectTextMode(TextMode mode)
    {
        if (!CanStartText || _project is not { } project) return;
        CancelMouseToolGesture();
        if (mode == TextMode.Description)
        {
            OpenTextDialog(mode);
            return;
        }
        EnsureTextCanvas(project);
        _selectTool.IsChecked = true;
        _placingText = mode;
        _textPoints = false;
        UpdateCommands();
        _workSurface.Focus();
    }

    private ProfessionalImageVersion EnsureTextCanvas(ProfessionalImageProject project)
    {
        if (project.CurrentVersion is { } current) return current;
        if (!TryParseSize(_width.Text, 4096, out var width) || !TryParseSize(_height.Text, 4096, out var height))
            throw new InvalidDataException(string.Format(T("SizeError"), 4096));
        var canvas = _store.EnsureTextCanvas(project, width, height, T("TextCanvas"));
        Refresh();
        return canvas;
    }

    private void SetTextPathTool(bool points)
    {
        if (_placingText != TextMode.Contour || _textPoints == points) return;
        _textPoints = points;
        _textPath.Clear();
        DrawTextPath(force: true);
        UpdateCommands();
        _workSurface.Focus();
    }

    private void UpdateTextControls()
    {
        _textTool.IsEnabled = CanStartText;
        _textRetry.Visibility = CanStartText && _failedText is not null
            ? Visibility.Visible : Visibility.Collapsed;
        if (_placingText is not null && !CanStartText) CancelTextPlacement();
        _textPathTools.Visibility = _placingText == TextMode.Contour ? Visibility.Visible : Visibility.Collapsed;
        _textPathDone.IsEnabled = _textPath.Count >= 2 && !_textDrawing;
        _textFreeButton.IsEnabled = _textPoints;
        _textPointsButton.IsEnabled = !_textPoints;
    }

    private string? TextMouseHint() => _placingText switch
    {
        TextMode.Plain => T("TextPlaceHint"),
        TextMode.Contour => T(_textPoints ? "TextPointsHint" : "TextPencilHint"),
        _ => null
    };

    private bool BeginTextCanvasGesture(Point screen, int clickCount)
    {
        if (!CanStartText || _placingText is null) return false;
        var image = ImageScreenBounds();
        if (!image.Contains(screen) || !SelectionViewport().Contains(screen)) return false;
        var point = ToImagePixels(screen, image);
        if (_placingText == TextMode.Plain)
        {
            OpenTextDialog(TextMode.Plain, point);
            return true;
        }
        _workSurface.Focus();
        if (_textPoints)
        {
            AddTextPoint(point);
            if (clickCount > 1 && _textPath.Count >= 2) OpenTextPathDialog();
            return true;
        }
        if (!_workSurface.CaptureMouse()) return false;
        _textDrawing = true;
        _textPath.Clear();
        AddTextPoint(point);
        return true;
    }

    private void MoveTextCanvasGesture(Point screen)
    {
        var image = ImageScreenBounds();
        _workSurface.Cursor = image.Contains(screen) && SelectionViewport().Contains(screen) ? Cursors.Cross : null;
        if (_textDrawing && !image.IsEmpty)
            AddTextPoint(ToImagePixels(new(Math.Clamp(screen.X, image.Left, image.Right),
                Math.Clamp(screen.Y, image.Top, image.Bottom)), image));
    }

    private void AddTextPoint(Point point)
    {
        if (_textPath.Count >= 4096 || _textPath.Count > 0 && (_textPath[^1] - point).Length < 2) return;
        _textPath.Add(point);
        _textPathDone.IsEnabled = _textPath.Count >= 2 && !_textDrawing;
        DrawTextPath(force: true);
    }

    private void DrawTextPath(bool force = false)
    {
        if (_textPath.Count == 0) { _textGuide.Data = null; return; }
        var image = ImageScreenBounds();
        if (image.IsEmpty || !force && image == _textGuideBounds) return;
        _textGuideBounds = image;
        var viewport = SelectionViewport();
        var geometry = new GeometryGroup();
        Point Display(Point point) => new(image.X + point.X * image.Width / _imageFrame.Width,
            image.Y + point.Y * image.Height / _imageFrame.Height);
        for (var i = 1; i < _textPath.Count; i++)
            geometry.Children.Add(new LineGeometry(Display(_textPath[i - 1]), Display(_textPath[i])));
        if (_textPoints || _textPath.Count == 1)
            foreach (var point in _textPath) geometry.Children.Add(new EllipseGeometry(Display(point), 2.5, 2.5));
        _textGuide.Clip = new RectangleGeometry(viewport);
        _textGuide.Data = geometry;
    }

    private void EndTextPath(Point screen)
    {
        MoveTextCanvasGesture(screen);
        _textDrawing = false;
        if (_workSurface.IsMouseCaptured) _workSurface.ReleaseMouseCapture();
        OpenTextPathDialog();
    }

    private void OpenTextPathDialog()
    {
        if (_placingText != TextMode.Contour) return;
        if (_textPath.Zip(_textPath.Skip(1), (a, b) => (a - b).Length).Sum() < 12)
        {
            _status.Text = T("TextPathShort");
            return;
        }
        OpenTextDialog(TextMode.Contour, path: _textPath.ToArray(), smooth: !_textPoints);
    }

    private void CancelTextPlacement()
    {
        if (_placingText is null) return;
        _placingText = null;
        _textPath.Clear();
        _textGuide.Data = null;
        _textPathTools.Visibility = Visibility.Collapsed;
        _workSurface.Cursor = null;
        if (!_textDrawing) return;
        _textDrawing = false;
        if (_workSurface.IsMouseCaptured) _workSurface.ReleaseMouseCapture();
    }

    private void ReopenTextDraft()
    {
        if (!CanStartText || _project is null || _failedText is not { } failed) return;
        var mode = failed.Path is null ? TextMode.Description : TextMode.Contour;
        if (failed.BasisId == _project.CurrentVersionId)
            OpenTextDialog(mode, path: failed.Path, smooth: failed.Smooth, originalPlacement: failed.Placement);
        else
            SelectTextMode(mode);
    }

    private void OpenTextDialog(TextMode mode, Point? anchor = null, Point[]? path = null, bool smooth = false, Rect? originalPlacement = null)
    {
        if (!CanStartText || _project is not { } project) return;
        var ai = mode != TextMode.Plain;
        var selection = CanMarkPixels ? _region : null;
        var suggested = mode == TextMode.Plain ? 48 : (selection?.Height ?? project.CurrentVersion?.Height ?? 1024) / 9d;
        var draft = ai && _failedText is { } failed && (failed.Path is not null) == (mode == TextMode.Contour)
            ? failed.Settings : null;
        var dialog = new ProfessionalImageTextDialog(Window.GetWindow(this), T, ai, path is not null, suggested, draft);
        if (dialog.ShowDialog() != true || dialog.Value is not { } spec || dialog.Draft is not { } settings)
        {
            if (mode != TextMode.Contour) CancelTextPlacement();
            UpdateCommands();
            return;
        }
        var basis = EnsureTextCanvas(project);
        var placement = originalPlacement ?? (selection is { } area ? new Rect(area.X, area.Y, area.Width, area.Height)
            : new Rect(0, 0, basis.Width, basis.Height));
        CancelTextPlacement();
        if (ai)
        {
            var request = new ProfessionalImageTextAttempt(Guid.NewGuid().ToString("N"), basis.Id, settings, placement, path, smooth);
            RunUiAsync(() => GenerateTextAsync(project, basis, request, spec, dialog.ModelStyle!));
            return;
        }
        var pixels = ProfessionalImageTextRaster.Render(spec, placement, new Size(basis.Width, basis.Height),
            _ink, anchor, path, smooth);
        _store.AddTextLayer(project, basis, pixels, new ProfessionalImageProvenance("insert-text", "windows-typography", "local", spec.Text)
        {
            Parameters = new Dictionary<string, string> { ["font"] = spec.Font }
        });
        ShowAccepted();
        _status.Text = T("TextAdded");
    }

    private async Task GenerateTextAsync(ProfessionalImageProject project, ProfessionalImageVersion basis,
        ProfessionalImageTextAttempt request, ProfessionalImageTextSpec spec, string modelStyle)
    {
        _failedText = request;
        _store.SaveTextDraft(project, request);
        if (!ProfessionalImageJoyType.IsPrepared)
        {
            _status.Text = T("TextComponents");
            return;
        }
        if (ApplicationBackgroundOperations.Current?.BlocksNewWork == true)
        {
            _status.Text = T("JobBusy");
            return;
        }
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _attempt = attempt;
        _preparingLaunchButton = _textTool;
        _status.Text = T("TextRunning");
        UpdateCommands();
        try
        {
            var pixels = ProfessionalImageTextRaster.Render(spec, request.Placement, new Size(basis.Width, basis.Height),
                Colors.White, path: request.Path, smooth: request.Smooth);
            var work = new ProfessionalImageTextWork(_store);
            var operation = work.Capture(project, basis, pixels, spec, modelStyle, spec.Text, request.Path is not null,
                T("TextTool") + " · JoyType", request.Id);
            _preparingLaunchButton = null;
            await work.RunAsync(operation, attempt.Token);
            if (ShowCompletedEdit(_store.Open(project.RootFolder, makeCurrent: false), operation.Id))
            {
                if (IsVisible) _background?.Acknowledge(operation.Id);
            }
        }
        catch (BackgroundOperationFailedException error)
        {
            _observedOperation = null;
            _status.Text = _localize(error.Message);
        }
        finally
        {
            _attempt = null;
            _preparingLaunchButton = null;
            UpdateCommands();
        }
    }
}
