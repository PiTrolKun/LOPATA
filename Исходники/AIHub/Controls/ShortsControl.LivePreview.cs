using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AIHub.Services.SongClip;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;

namespace AIHub.Controls;

internal sealed partial class ShortsControl
{
    private sealed class PreviewSlot
    {
        private SongClipPreviewFrame? _pending;

        internal void Publish(SongClipPreviewFrame frame) => Interlocked.Exchange(ref _pending, frame);
        internal SongClipPreviewFrame? Take() => Interlocked.Exchange(ref _pending, null);
    }

    private readonly Image _liveImage = new() { Stretch = Stretch.UniformToFill };
    private readonly StackPanel _emptyPreview = new()
    {
        VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
        MaxWidth = 250
    };
    private readonly TextBlock _liveCaption = new() { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
    private readonly Border _liveLabel = new()
    {
        Padding = new(10, 6, 10, 6), VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed,
        Background = new SolidColorBrush(Color.FromArgb(204, 0, 0, 0))
    };
    private readonly DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private PreviewSlot? _liveSlot;

    private Grid BuildWorkspace(FrameworkElement layout)
    {
        var workspace = new Grid();
        workspace.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star), MaxWidth = 380 });
        workspace.ColumnDefinitions.Add(new() { Width = new(3, GridUnitType.Star) });
        var surface = new Grid { Width = 342, Height = 608, ClipToBounds = true, Background = Brushes.Black };
        AutomationProperties.SetAutomationId(surface, "Shorts.LivePreview");
        AutomationProperties.SetAutomationId(_liveCaption, "Shorts.LivePreview.Caption");
        RenderOptions.SetBitmapScalingMode(_liveImage, BitmapScalingMode.Linear);
        _liveLabel.Child = _liveCaption;
        surface.Background = new LinearGradientBrush(Color.FromRgb(25, 38, 63), Color.FromRgb(11, 16, 28), 85);
        var idle = Label("Shorts.WaitingPreview");
        idle.TextWrapping = TextWrapping.Wrap;
        idle.TextAlignment = TextAlignment.Center;
        idle.FontSize = 19;
        idle.Foreground = Brushes.White;
        idle.Opacity = .85;
        _emptyPreview.Children.Add(new TextBlock
        {
            Text = "\uE714", FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"),
            FontSize = 42, Foreground = Brushes.LightSteelBlue, TextAlignment = TextAlignment.Center,
            Margin = new(0, 0, 0, 10)
        });
        _emptyPreview.Children.Add(idle);
        _open.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        _open.VerticalAlignment = VerticalAlignment.Center;
        surface.Children.Add(_emptyPreview);
        surface.Children.Add(_open);
        surface.Children.Add(_liveImage);
        surface.Children.Add(_liveLabel);
        var player = new StackPanel();
        player.Children.Add(BuildRoll());
        player.Children.Add(surface);
        workspace.Children.Add(new Viewbox
        {
            Child = player, Margin = new(24, 16, 0, 16), VerticalAlignment = VerticalAlignment.Center,
            Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly
        });
        var editor = new ScrollViewer { Content = layout, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(editor, 1);
        workspace.Children.Add(editor);
        _liveTimer.Tick += (_, _) => FlushLivePreview();
        return workspace;
    }

    private Action<SongClipPreviewFrame> BeginLivePreview()
    {
        var slot = _liveSlot = new();
        _liveTimer.Start();
        return slot.Publish;
    }

    private void FlushLivePreview()
    {
        if (!IsVisible || _liveSlot?.Take() is not { } frame) return;
        _emptyPreview.Visibility = Visibility.Collapsed;
        _liveImage.Source = frame.Image;
        _liveCaption.Text = Format("Shorts.LivePreviewFrame", frame.Scene, frame.Pass, frame.Step, frame.Steps);
        _liveLabel.Visibility = Visibility.Visible;
    }

    private void EndLivePreview()
    {
        _liveTimer.Stop();
        _liveSlot = null;
        _liveImage.Source = null;
        _liveLabel.Visibility = Visibility.Collapsed;
        _liveCaption.Text = "";
    }
}
