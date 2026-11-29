using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Binding = System.Windows.Data.Binding;
using Button = System.Windows.Controls.Button;
using ShapePath = System.Windows.Shapes.Path;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private Button? _launchActivityButton;
    private TextBlock? _launchActivityCaption;

    private void SetLaunchActivity(Button? button)
    {
        if (ReferenceEquals(button, _launchActivityButton))
        {
            if (button is not null) UpdateLaunchActivityStatus(button);
            return;
        }

        if (_launchActivityButton is { } previous)
        {
            previous.Content = _launchActivityCaption;
            previous.ClearValue(AutomationProperties.ItemStatusProperty);
        }

        _launchActivityButton = null;
        _launchActivityCaption = null;
        if (button?.Content is not TextBlock caption) return;

        var content = new Grid();
        content.Children.Add(new TextBlock
        {
            Text = caption.Text,
            TextAlignment = caption.TextAlignment,
            TextWrapping = caption.TextWrapping,
            TextTrimming = caption.TextTrimming
        });
        content.Children.Add(CreateLaunchActivityIndicator(button));
        _launchActivityButton = button;
        _launchActivityCaption = caption;
        button.Content = content;
        UpdateLaunchActivityStatus(button);
    }

    private void UpdateLaunchActivityStatus(Button button) =>
        AutomationProperties.SetItemStatus(button, T(ReferenceEquals(button, _preparingLaunchButton)
            ? "Preparing" : ReferenceEquals(button, _applyObjectPlacement) ? "MoveObjectRestoring" : "Running"));

    private static Grid CreateLaunchActivityIndicator(Button button)
    {
        var rotation = new RotateTransform(0, 5, 5);
        var track = new Ellipse { StrokeThickness = 1.5, Opacity = .25 };
        var arc = new ShapePath
        {
            Data = Geometry.Parse("M5,0.75 A4.25,4.25 0 1 1 0.75,5"),
            StrokeThickness = 1.5,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            RenderTransform = rotation
        };
        track.SetBinding(Shape.StrokeProperty, new Binding(nameof(Button.Foreground)) { Source = button });
        arc.SetBinding(Shape.StrokeProperty, new Binding(nameof(Button.Foreground)) { Source = button });

        var indicator = new Grid
        {
            Width = 10,
            Height = 10,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            // Draw in the button's existing trailing padding without taking space from the caption.
            RenderTransform = new TranslateTransform(12, 0)
        };
        AutomationProperties.SetAutomationId(indicator, $"{AutomationProperties.GetAutomationId(button)}.BusyIndicator");
        indicator.Children.Add(track);
        indicator.Children.Add(arc);
        indicator.Loaded += (_, _) => UpdateAnimation();
        indicator.IsVisibleChanged += (_, _) => UpdateAnimation();
        indicator.Unloaded += (_, _) => rotation.BeginAnimation(RotateTransform.AngleProperty, null);
        return indicator;

        void UpdateAnimation()
        {
            var rotate = indicator.IsLoaded && indicator.IsVisible && SystemParameters.ClientAreaAnimation;
            if (rotation.HasAnimatedProperties == rotate) return;
            rotation.BeginAnimation(RotateTransform.AngleProperty, rotate
                ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.05)) { RepeatBehavior = RepeatBehavior.Forever }
                : null);
        }
    }
}
