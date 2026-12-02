using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ShapePath = System.Windows.Shapes.Path;
using Size = System.Windows.Size;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameExportProgress : Adorner, IDisposable
{
    private readonly AdornerLayer _layer;
    private readonly Grid _overlay;
    private readonly RotateTransform _rotation = new(0, 72, 72);

    private ThrowingGameExportProgress(UIElement owner, AdornerLayer layer, string caption)
        : base(owner)
    {
        _layer = layer;
        IsHitTestVisible = false;
        var track = new Ellipse { Margin = new Thickness(10), StrokeThickness = 10 };
        track.SetResourceReference(Shape.StrokeProperty, "LineBrush");
        var arc = new ShapePath
        {
            Data = Geometry.Parse("M72,10 A62,62 0 1 1 10,72"),
            StrokeThickness = 10,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            RenderTransform = _rotation
        };
        arc.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
        var circle = new Grid { Width = 144, Height = 144, HorizontalAlignment = HorizontalAlignment.Center };
        circle.Children.Add(track);
        circle.Children.Add(arc);
        var label = new TextBlock
        {
            Text = caption, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 16, 0, 0)
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        label.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        AutomationProperties.SetAutomationId(label, "ThrowingGames.Export.BuildProgress");
        AutomationProperties.SetLiveSetting(label, AutomationLiveSetting.Polite);
        var content = new StackPanel();
        content.Children.Add(circle);
        content.Children.Add(label);
        var card = new Border
        {
            Child = content, MinWidth = 250, Padding = new Thickness(24), CornerRadius = new CornerRadius(12),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        _overlay = new Grid { Background = new SolidColorBrush(Color.FromArgb(86, 0, 0, 0)) };
        _overlay.Children.Add(card);
        AddVisualChild(_overlay);
    }

    internal static ThrowingGameExportProgress? Show(FrameworkElement workspace, string caption)
    {
        var owner = Window.GetWindow(workspace)?.Content as UIElement ?? workspace;
        if (AdornerLayer.GetAdornerLayer(owner) is not { } layer) return null;
        var progress = new ThrowingGameExportProgress(owner, layer, caption);
        layer.Add(progress);
        progress._rotation.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.4)) { RepeatBehavior = RepeatBehavior.Forever });
        return progress;
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _overlay;

    protected override Size MeasureOverride(Size constraint)
    {
        var size = AdornedElement.RenderSize;
        _overlay.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _overlay.Arrange(new Rect(finalSize));
        return finalSize;
    }

    public void Dispose()
    {
        _rotation.BeginAnimation(RotateTransform.AngleProperty, null);
        _layer.Remove(this);
    }
}
