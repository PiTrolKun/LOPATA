using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Path = System.Windows.Shapes.Path;

namespace AIHub.Controls;

internal sealed partial class MusicHybridPanel
{
    private const string Mint = "HybridFlashBrush", Blue = "HybridFtwBrush";
    private const string FlashName = "ACE Music Flash", FtwName = "YuE2 FTW";

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ForegroundProperty && Content is not null) UpdatePalette();
    }

    private void UpdatePalette()
    {
        // Use the theme's text luminance to maintain radio contrast in both palettes.
        var dark = Foreground is SolidColorBrush { Color.G: > 140 };
        Resources[Mint] = new SolidColorBrush(dark ? Color.FromRgb(88, 232, 191) : Color.FromRgb(0, 122, 91));
        Resources[Blue] = new SolidColorBrush(dark ? Color.FromRgb(86, 169, 255) : Color.FromRgb(22, 94, 195));
        Resources["HybridRunningBrush"] = new SolidColorBrush(dark ? Color.FromRgb(55, 231, 130) : Color.FromRgb(0, 136, 65));
        Resources["HybridErrorBrush"] = new SolidColorBrush(dark ? Color.FromRgb(255, 88, 98) : Color.FromRgb(200, 21, 41));
    }

    private static UIElement Header(bool ftw)
    {
        var row = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var icon = new Path
        {
            Data = Geometry.Parse(ftw
                ? "M2,9 V15 M7,6 V18 M12,1 V23 M17,5 V19 M22,9 V15"
                : "M13,1 L3,14 H10 L8,23 L21,9 H14 Z"),
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            StrokeThickness = ftw ? 2 : 1, Margin = new(0, 0, 7, 0)
        };
        icon.SetResourceReference(ftw ? Shape.StrokeProperty : Shape.FillProperty, ftw ? Blue : Mint);
        row.Children.Add(icon);
        var title = MusicAudioUi.Text(16);
        title.Text = ftw ? FtwName : FlashName;
        title.FontWeight = FontWeights.SemiBold;
        row.Children.Add(title);
        // A common design width keeps the two model names at the same scale on narrow screens.
        return new Viewbox { Child = new Grid { Width = 146, Children = { row } }, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new(1, 4, 1, 2) };
    }

    private static UIElement Arrow()
    {
        var path = new Path
        {
            Data = Geometry.Parse("M5,0 V14 M1,8 L5,14 L9,8"), StrokeThickness = 1.3,
            StrokeLineJoin = PenLineJoin.Round, VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, -9, 0, 0)
        };
        path.SetResourceReference(Shape.StrokeProperty, "TextSecondaryBrush");
        return path;
    }

    private sealed class Badge
    {
        private readonly Ellipse _circle = new() { StrokeThickness = 1.5 };
        private readonly TextBlock _title = MusicAudioUi.Text(12), _number = MusicAudioUi.Text(18);
        internal StackPanel Root { get; } = new() { VerticalAlignment = VerticalAlignment.Center };
        internal bool Running => Root.Tag is "running";

        internal Badge(int number)
        {
            AutomationProperties.SetAutomationId(Root, "Music.Hybrid.Step." + number);
            AutomationProperties.SetLiveSetting(Root, AutomationLiveSetting.Polite);
            var row = new Grid { Height = 34 };
            var connector = new Border { Height = 1, Opacity = .65 };
            connector.SetResourceReference(Border.BackgroundProperty, "TextSecondaryBrush");
            row.Children.Add(connector);
            var disc = new Grid { Width = 34 };
            var mask = new Ellipse();
            mask.SetResourceReference(Shape.FillProperty, "PanelBrush");
            disc.Children.Add(mask);
            disc.Children.Add(_circle);
            _number.Text = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _number.TextAlignment = TextAlignment.Center;
            _number.FontWeight = FontWeights.SemiBold;
            disc.Children.Add(_number);
            row.Children.Add(disc);
            Root.Children.Add(row);
            var name = new Border
            {
                BorderThickness = new(1), CornerRadius = new(7), Padding = new(4, 1, 4, 2), Margin = new(3, 3, 3, 0),
                Child = new Viewbox { Child = _title, StretchDirection = StretchDirection.DownOnly }
            };
            name.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            Root.Children.Add(name);
        }

        internal void Localize(string title, Func<string, string> l)
        {
            _title.Text = title;
            AutomationProperties.SetName(Root, _number.Text + " · " + title);
            Set(Root.Tag as string ?? "idle", l);
        }

        internal void Set(string state, Func<string, string> l)
        {
            Root.Tag = state;
            var text = l("State." + state);
            AutomationProperties.SetItemStatus(Root, text);
            Root.ToolTip = _title.Text + " · " + text;
            _circle.BeginAnimation(OpacityProperty, null);
            _circle.Fill = Brushes.Transparent;
            _circle.StrokeThickness = state == "idle" ? 1.5 : 2.7;
            _number.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            if (state == "done")
            {
                _number.Foreground = Brushes.White;
                _circle.Fill = _circle.Stroke = new SolidColorBrush(Color.FromRgb(10, 134, 73));
            }
            else if (state is "running" or "error")
            {
                var error = state == "error";
                _circle.SetResourceReference(Shape.StrokeProperty, error ? "HybridErrorBrush" : "HybridRunningBrush");
                if (SystemParameters.ClientAreaAnimation)
                    _circle.BeginAnimation(OpacityProperty, new DoubleAnimation(1, .26,
                        TimeSpan.FromMilliseconds(error ? 240 : 720))
                    {
                        AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    });
            }
            else _circle.SetResourceReference(Shape.StrokeProperty, "TextPrimaryBrush");
        }
    }
}
