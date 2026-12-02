using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ProfessionalImages;
using Binding = System.Windows.Data.Binding;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using ListBox = System.Windows.Controls.ListBox;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private const double DefaultRightPanelWidth = 190;
    private const double MaximumRightPanelWidth = 520;
    private readonly Image _canvasImage = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Canvas _overlay = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly Grid _imageFrame = new();
    private readonly Viewbox _fit = new() { Stretch = Stretch.Uniform };
    private readonly ScrollViewer _actual = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalContentAlignment = System.Windows.HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed
    };
    private readonly TextBlock _empty = new() { HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    internal FrameworkElement ModelControls { get; private set; } = null!;
    internal event Action? BackRequested;

    private Grid BuildLayout()
    {
        var root = new Grid { Margin = new(12, 8, 12, 6) };
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var leftColumn = new ColumnDefinition { Width = new(182) };
        var canvasColumn = new ColumnDefinition { Width = new(1, GridUnitType.Star), MinWidth = 220 };
        var separatorColumn = new ColumnDefinition { Width = new(8) };
        var rightColumn = new ColumnDefinition { Width = new(DefaultRightPanelWidth), MinWidth = 150, MaxWidth = MaximumRightPanelWidth };
        root.ColumnDefinitions.Add(leftColumn);
        root.ColumnDefinitions.Add(canvasColumn);
        root.ColumnDefinitions.Add(separatorColumn);
        root.ColumnDefinitions.Add(rightColumn);
        root.SizeChanged += (_, e) => rightColumn.MaxWidth = Math.Clamp(
            e.NewSize.Width - leftColumn.Width.Value - separatorColumn.Width.Value - canvasColumn.MinWidth,
            rightColumn.MinWidth, MaximumRightPanelWidth);
        Add(root, BuildToolbar(), 0, 0, 4);

        var left = new StackPanel();
        left.Children.Add(GroupLabel("MainModel"));
        left.Children.Add(_model);
        _promptPanel.Children.Add(GroupLabel("Prompt"));
        _prompt.MaxHeight = 126;
        _prompt.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _promptPanel.Children.Add(_prompt);
        left.Children.Add(_promptPanel);
        left.Children.Add(_withoutBackground);
        left.Children.Add(_permitPinnedEdit);
        left.Children.Add(_objectChoices);
        left.Children.Add(GroupLabel("Pins"));
        left.Children.Add(ListStyle(_pins, 102, "Pins"));
        left.Children.Add(Row(_pin, _unpin, _appearance, _clear));
        left.Children.Add(Row(_saveObject, _openLibrary));
        Add(root, Sidebar(left, "LeftIcons",
            (_pin, '\uE718'), (_unpin, '\uE77A'), (_appearance, '\uE77B'), (_clear, '\uE711'),
            (_saveObject, '\uE74E'), (_openLibrary, '\uE8B7')), 1, 0);

        var surface = BuildWorkSurface();
        var canvas = new DockPanel { Margin = new(8, 0, 0, 0) };
        var canvasHeader = BuildCanvasHeader();
        DockPanel.SetDock(canvasHeader, Dock.Top);
        canvas.Children.Add(canvasHeader);
        canvas.Children.Add(surface);
        Add(root, canvas, 1, 1);
        Add(root, BuildRightPanelSplitter(rightColumn), 1, 2);

        var right = new StackPanel();
        _history.Margin = new(0, 8, 0, 4);
        right.Children.Add(_history);
        right.Children.Add(Row(_preview));
        right.Children.Add(_changes);
        _showPins.Content = T("ShowPins");
        AutomationProperties.SetAutomationId(_showPins, "ProfessionalImage.ShowPins");
        _showPins.Checked += (_, _) => Safe(DrawRegions);
        _showPins.Unchecked += (_, _) => Safe(DrawRegions);
        right.Children.Add(_showPins);
        right.Children.Add(Row(_acceptPart));
        SetButtonMode(_acceptFull, '\uE73E', icons: false);
        _acceptFull.Margin = new(0, 4, 0, 0);
        right.Children.Add(_acceptFull);
        right.Children.Add(Row(_branch, _undo));
        AddLayerPanel(right);
        Add(root, Sidebar(right, "RightIcons",
            (_preview, '\uE7B3'), (_acceptPart, '\uE8FD'),
            (_branch, '\uE7AD'), (_undo, '\uE7A7'),
            (_layerImport, '\uE8B5'), (_layerUp, '\uE74A'), (_layerDown, '\uE74B'),
            (_layerVisibility, '\uE7B3'), (_layerGroup, '\uE8B7'), (_layerUngroup, '\uE838')), 1, 3);
        ConfigureCanvasContextMenus();

        ModelControls = BuildModelControls();
        Add(root, BuildNavigationFooter(), 2, 0, 4);
        return root;
    }

    private Border BuildWorkSurface()
    {
        _empty.Text = T("CanvasEmpty");
        _empty.Margin = new(20);
        _empty.TextAlignment = TextAlignment.Center;
        _imageFrame.Background = AlphaBackdrop();
        _imageFrame.Children.Add(_canvasImage);
        ConfigureObjectPlacementOverlay();
        AutomationProperties.SetAutomationId(_overlay, "ProfessionalImage.ProtectionOverlay");
        _imageFrame.Children.Add(_overlay);
        _workspace.Children.Add(_imageFrame);
        _workSurface.Children.Add(_empty);
        _fit.Child = _workspace;
        _workSurface.Children.Add(_fit);
        _workSurface.Children.Add(_actual);
        ConfigureFrame();
        ConfigureLayerMovement();
        ConfigureLayerFlash();
        ConfigureGeometryOverlays();
        var surface = new Border { Child = _workSurface, ClipToBounds = true, CornerRadius = new(8), BorderThickness = new(1),
            Padding = new(7) };
        AutomationProperties.SetAutomationId(surface, "ProfessionalImage.Canvas");
        surface.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        surface.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        return surface;
    }

    private GridSplitter BuildRightPanelSplitter(ColumnDefinition panel)
    {
        var splitter = new GridSplitter
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Cursor = System.Windows.Input.Cursors.SizeWE, KeyboardIncrement = 16,
            ToolTip = T("RightPanelResizeHint")
        };
        splitter.SetResourceReference(GridSplitter.BackgroundProperty, "LineBrush");
        AutomationProperties.SetAutomationId(splitter, "ProfessionalImage.RightPanelSplitter");
        AutomationProperties.SetName(splitter, T("RightPanelResize"));
        AutomationProperties.SetHelpText(splitter, T("RightPanelResizeHint"));
        splitter.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2) return;
            panel.Width = new(DefaultRightPanelWidth);
            e.Handled = true;
        };
        return splitter;
    }

    private DockPanel BuildNavigationFooter()
    {
        var footer = new DockPanel { Margin = new(0, 6, 0, 0) };
        var back = new Button { Content = _localize("Settings.Back"), MinHeight = 40, Margin = new(12, 0, 0, 0) };
        back.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
        AutomationProperties.SetAutomationId(back, "ProfessionalImage.Back");
        back.Click += (_, _) => BackRequested?.Invoke();
        DockPanel.SetDock(back, Dock.Right);
        footer.Children.Add(back);

        var messages = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        ConfigureMessage(_status);
        ConfigureMessage(_hint);
        _status.Margin = new(0, 0, 0, 3);
        var statusStyle = new Style(typeof(TextBlock));
        var emptyStatus = new Trigger { Property = TextBlock.TextProperty, Value = "" };
        emptyStatus.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
        statusStyle.Triggers.Add(emptyStatus);
        _status.Style = statusStyle;
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var statusRow = new DockPanel();
        _textRetry.Margin = new(8, 0, 0, 3);
        _textRetry.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_textRetry, Dock.Right);
        statusRow.Children.Add(_textRetry);
        statusRow.Children.Add(_status);
        messages.Children.Add(statusRow);
        messages.Children.Add(_hint);
        footer.Children.Add(messages);
        return footer;

        static void ConfigureMessage(TextBlock label)
        {
            label.TextWrapping = TextWrapping.NoWrap;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.SetBinding(ToolTipProperty, new Binding(nameof(TextBlock.Text)) { Source = label });
        }
    }

    private FrameworkElement BuildModelControls()
    {
        var controls = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        AddButton(_pause, '\uE769', Color.FromRgb(191, 119, 29));
        AddButton(_resume, '\uE768', Color.FromRgb(43, 145, 99));
        AddButton(_stop, '\uE71A', Color.FromRgb(202, 72, 69));
        return controls;

        void AddButton(Button button, char icon, Color color)
        {
            SetButtonMode(button, icon, icons: true);
            button.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
            button.Height = button.MinHeight = 24;
            button.MinWidth = 0;
            button.Width = 28;
            button.Margin = new(0, 0, 4, 0);
            ((TextBlock)button.Content).Foreground = new SolidColorBrush(color);
            controls.Children.Add(button);
        }
    }

    private FrameworkElement BuildToolActions()
    {
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });

        var presetLabel = new TextBlock { Text = T("TaskPreset"), VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 8, 0) };
        AutomationProperties.SetLabeledBy(_taskPreset, presetLabel);
        _taskPreset.MinWidth = 156;
        _taskPreset.MaxWidth = 250;
        _taskPreset.MinHeight = 34;
        _taskPreset.VerticalAlignment = VerticalAlignment.Center;
        var preset = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        preset.Children.Add(presetLabel);
        preset.Children.Add(_taskPreset);
        Add(layout, preset, 0, 0);

        _taskPresetHint.VerticalAlignment = VerticalAlignment.Center;
        _taskPresetHint.TextWrapping = TextWrapping.Wrap;
        _taskPresetHint.TextTrimming = TextTrimming.WordEllipsis;
        _taskPresetHint.MaxHeight = 44;
        _taskPresetHint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _taskPresetHint.Margin = new(10, 0, 6, 0);
        Add(layout, _taskPresetHint, 0, 1);
        _toolAction.SetResourceReference(StyleProperty, "SettingsPrimaryActionStyle");
        _toolAction.MaxWidth = 205;
        Add(layout, _toolAction, 0, 2);
        layout.Margin = new(0, 2, 0, 4);
        AutomationProperties.SetAutomationId(layout, "ProfessionalImage.ToolActions");
        return layout;
    }

    private void SetZoom(bool actualSize, bool withMargins)
    {
        CancelMouseToolGesture();
        ResetCanvasWheelZoom();
        _showCanvasMargins = withMargins;
        _actual.Content = null;
        _fit.Child = null;
        _workspace.LayoutTransform = Transform.Identity;
        if (actualSize)
        {
            ApplyActualCanvasScale();
            _actual.Content = _workspace;
        }
        else
            _fit.Child = _workspace;
        _actual.Visibility = actualSize ? Visibility.Visible : Visibility.Collapsed;
        _fit.Visibility = actualSize ? Visibility.Collapsed : Visibility.Visible;
        UpdateWorkspace();
    }

    private TextBlock GroupLabel(string key) => new() { Text = T(key), FontWeight = FontWeights.SemiBold, Margin = new(0, 8, 0, 3) };

    private static WrapPanel Row(params UIElement[] children)
    {
        var row = new WrapPanel { Margin = new(0, 4, 0, 0) };
        foreach (var child in children) row.Children.Add(child);
        return row;
    }

    private StackPanel LabeledDimension(string key, FrameworkElement input)
    {
        var field = new StackPanel { Margin = new(0, 0, 8, 0) };
        var label = GroupLabel(key);
        AutomationProperties.SetLabeledBy(input, label);
        field.Children.Add(label);
        field.Children.Add(input);
        return field;
    }

    private static ListBox ListStyle(ListBox list, double height, string key)
    {
        list.MaxHeight = height;
        list.MinHeight = 32;
        list.SetResourceReference(StyleProperty, "SettingsListBoxStyle");
        AutomationProperties.SetAutomationId(list, "ProfessionalImage." + key);
        return list;
    }

    private static ScrollViewer Scroll(UIElement content) => new()
    {
        Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new(0, 0, 2, 0)
    };

    private static void Add(Grid grid, UIElement child, int row, int column, int span = 1)
    {
        Grid.SetRow(child, row);
        Grid.SetColumn(child, column);
        Grid.SetColumnSpan(child, span);
        grid.Children.Add(child);
    }

    private void RefreshCanvas()
    {
        BitmapSource? bitmap = null;
        if (_project is { } project)
        {
            var accepted = project.CurrentVersion;
            if (_candidate is not null)
            {
                if ((_candidate.SourceVersionId is not null || _candidate.TransparentLayer && accepted is not null) &&
                    CanCompose(project, _candidate))
                    bitmap = _store.PreviewAcceptance(project, _candidate).Bitmap;
                else
                    bitmap = _store.GetBitmap(project, _candidate);
                if (_changes.IsChecked == true && accepted is not null && CanCompose(project, _candidate) &&
                    (_candidate.SourceVersionId is not null ||
                     bitmap.PixelWidth == accepted.Width && bitmap.PixelHeight == accepted.Height))
                    bitmap = _store.HighlightCandidateChanges(project, _candidate);
            }
            else if ((_viewVersion ?? accepted) is { } version)
                bitmap = _store.GetBitmap(project, version);
        }
        ClearLayerFlash();
        _canvasImage.Source = bitmap;
        _imageFrame.Width = bitmap?.PixelWidth ?? 0;
        _imageFrame.Height = bitmap?.PixelHeight ?? 0;
        _empty.Visibility = bitmap is null ? Visibility.Visible : Visibility.Collapsed;
        RefreshCanvasContext();
        DrawRegions();
    }

    private void DrawRegions()
    {
        UpdateWorkspace();
        DrawFrameSelection();
        _overlay.Children.Clear();
        _showPins.IsEnabled = false;
        if (_canvasImage.Source is null || _project is null) return;
        if ((_candidate is null || _candidate.SourceVersionId is not null && CanCompose(_project, _candidate)) &&
            (_viewVersion ?? _project.CurrentVersion) is { } version)
        {
            _showPins.IsEnabled = _project.Pins.Count > 0 || _project.Appearance is not null;
            if (_showPins.IsChecked == true && _showPins.IsEnabled)
            {
                var pins = _candidate is { } candidate
                    ? _store.CandidatePins(_project, candidate)
                    : _store.ActivePins(_project, version);
                foreach (var pin in pins)
                    DrawRegion(pin.Region, Brushes.Gold, 2, dash: true);
                if (ActiveAppearance(_project, version) is { } appearance &&
                    _store.AppearanceRegion(_project, appearance, version, _candidate) is { } appearanceRegion)
                    DrawRegion(appearanceRegion, Brushes.Plum, 2, dash: true);
            }
        }
        if (!ObjectPlacementIsDraft && _region is { MaskSha256: not null } region && _frameDrag?.DidDrag != true)
            DrawRegion(region, Brushes.DeepSkyBlue, 2, dash: false);
    }

    private void DrawRegion(ProfessionalImageRegion region, Brush brush, double thickness, bool dash)
    {
        if (DrawMask(_overlay, region, brush, (int)_imageFrame.Width, (int)_imageFrame.Height)) return;
        var outline = new Rectangle
        {
            Width = region.Width, Height = region.Height, Stroke = brush,
            StrokeThickness = Math.Max(thickness, Math.Max(_imageFrame.Width, _imageFrame.Height) / 420),
            IsHitTestVisible = false
        };
        if (dash) outline.StrokeDashArray = new DoubleCollection { 3, 2 };
        Canvas.SetLeft(outline, region.X);
        Canvas.SetTop(outline, region.Y);
        _overlay.Children.Add(outline);
    }

}
