using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using AIHub.Models;
using AIHub.Services;
using Microsoft.Win32;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using Screen = System.Windows.Forms.Screen;

namespace AIHub.Controls;

// Deliberately ownerless: Windows hides owned windows when their owner minimizes.
internal sealed class SongClipWatchWindow : Window
{
    private readonly Image _frame = new() { Stretch = Stretch.Uniform };
    private readonly ProgressBar _progress = new() { Maximum = 1, Height = 3, BorderThickness = new(0),
        Background = Brushes.DimGray, Foreground = Brushes.MediumSpringGreen };
    private readonly TextBlock _caption = Label(13);
    private readonly TextBlock _status = Label(12);
    private readonly TextBlock _lyrics = Label(15);
    private readonly string _path;
    private readonly InterfaceLayoutService _placement = new();
    private RememberedWindowPlacement? _normal;
    private bool _showLyrics;
    private string _currentLyrics = "";
    private bool _closed;

    internal SongClipWatchWindow(Func<string, string> l, Action returnToMain, string? placementPath = null)
    {
        _path = placementPath ?? Path.Combine(AppDataPaths.BaseDirectory, "song-clip-watch.json");
        Title = l("SongClip.LivePreviewTitle");
        AutomationProperties.SetAutomationId(this, "SongClip.Watch.Window");
        WindowStyle = WindowStyle.None;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new(6),
            GlassFrameThickness = new(0), CornerRadius = new(0), UseAeroCaptionButtons = false });
        Width = 480; Height = 270; MinWidth = 264; MinHeight = 156;
        Topmost = true;
        ShowActivated = false;
        Background = Brushes.Black;
        var grid = new Grid { ClipToBounds = true, Background = Brushes.Black };
        Content = grid;
        AutomationProperties.SetAutomationId(_frame, "SongClip.Watch.Image");
        AutomationProperties.SetAutomationId(_caption, "SongClip.Watch.Caption");
        AutomationProperties.SetAutomationId(_lyrics, "SongClip.Watch.Lines");
        AutomationProperties.SetAutomationId(_status, "SongClip.Watch.Status");
        AutomationProperties.SetAutomationId(_progress, "SongClip.Watch.Progress");
        grid.Children.Add(_frame);
        var bottom = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false,
            Background = new SolidColorBrush(Color.FromArgb(176, 0, 0, 0)) };
        bottom.Children.Add(_lyrics);
        bottom.Children.Add(_caption);
        bottom.Children.Add(_status);
        bottom.Children.Add(_progress);
        grid.Children.Add(bottom);
        _lyrics.Visibility = Visibility.Collapsed;
        _lyrics.FontWeight = FontWeights.SemiBold;
        _status.Foreground = Brushes.LightGray;
        _status.TextWrapping = TextWrapping.NoWrap;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(8),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        grid.Children.Add(tools);
        var lyrics = Add("Lyrics", "T");
        var pin = Add("Pin", "◆");
        var restore = Add("Return", "↙");
        var close = Add("Close", "×");
        void State(Button button, bool enabled, string key)
        {
            button.Background = enabled ? Brushes.RoyalBlue : Brushes.Black;
            button.ToolTip = l("SongClip.Watch." + key);
            AutomationProperties.SetName(button, (string)button.ToolTip);
        }
        State(pin, Topmost, "Unpin");
        State(lyrics, false, "Lyrics");
        pin.Click += (_, _) => { Topmost = !Topmost; State(pin, Topmost, Topmost ? "Unpin" : "Pin"); };
        lyrics.Click += (_, _) =>
        {
            _showLyrics = !_showLyrics;
            State(lyrics, _showLyrics, _showLyrics ? "HideLyrics" : "Lyrics");
            UpdateLyrics();
        };
        restore.Click += (_, _) => { Close(); returnToMain(); };
        close.Click += (_, _) => Close();
        void Hover()
        {
            var show = IsMouseOver || tools.IsKeyboardFocusWithin;
            tools.Opacity = show ? 1 : 0;
            tools.IsHitTestVisible = show;
        }
        MouseEnter += (_, _) => Hover();
        MouseLeave += (_, _) => Hover();
        tools.IsKeyboardFocusWithinChanged += (_, _) => Hover();
        Hover();
        grid.MouseLeftButtonDown += (_, e) =>
        {
            if (tools.IsMouseOver) return;
            e.Handled = true;
            if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else if (e.LeftButton == MouseButtonState.Pressed && WindowState == WindowState.Normal) DragMove();
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        SourceInitialized += (_, _) =>
        {
            try
            {
                if (File.Exists(_path)) _normal = JsonSerializer.Deserialize<RememberedWindowPlacement>(File.ReadAllText(_path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            FitScreen(restore: true);
            SystemEvents.DisplaySettingsChanged += ScreensChanged;
        };
        LocationChanged += (_, _) => Remember();
        SizeChanged += (_, _) => { _lyrics.MaxHeight = Math.Max(24, ActualHeight * .4); Remember(); };
        DpiChanged += (_, _) => ScheduleFit();
        Closed += (_, _) =>
        {
            _closed = true;
            SystemEvents.DisplaySettingsChanged -= ScreensChanged;
            _frame.Source = null;
            if (_normal is null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                File.WriteAllText(_path, JsonSerializer.Serialize(_normal));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        };

        Button Add(string key, string symbol)
        {
            var button = new Button { Content = symbol, Width = 32, Height = 30, MinWidth = 0, MinHeight = 0,
                Padding = new(0), Margin = new(2), Background = Brushes.Black, Foreground = Brushes.White, FontSize = 16,
                ToolTip = l("SongClip.Watch." + key) };
            AutomationProperties.SetName(button, (string)button.ToolTip);
            AutomationProperties.SetAutomationId(button, "SongClip.Watch." + key);
            tools.Children.Add(button);
            return button;
        }
    }

    private static TextBlock Label(double size) => new() { FontSize = size, Foreground = Brushes.White,
        TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new(6, 1, 6, 1) };

    internal void Present(ImageSource? frame, string caption, string lyrics)
    {
        _frame.Source = frame;
        _caption.Text = caption;
        _caption.Visibility = caption.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _currentLyrics = lyrics;
        UpdateLyrics();
    }

    internal void SetStatus(double fraction, string status)
    {
        _progress.Value = Math.Clamp(fraction, 0, 1);
        _status.Text = status;
    }

    private void UpdateLyrics()
    {
        _lyrics.Text = _showLyrics ? _currentLyrics : "";
        _lyrics.Visibility = _lyrics.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ScreensChanged(object? sender, EventArgs e) => ScheduleFit();
    private void ScheduleFit() => Dispatcher.InvokeAsync(() => FitScreen(restore: false));

    private void Remember()
    {
        if (!IsVisible || WindowState != WindowState.Normal || _closed) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var r)) return;
        var screen = Screen.FromHandle(handle);
        _normal = _placement.CapturePlacement(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top),
            Area(screen), screen.DeviceName, false);
    }

    private static Rect Area(Screen screen)
    {
        var a = screen.WorkingArea;
        return new Rect(a.Left, a.Top, a.Width, a.Height);
    }

    private void FitScreen(bool restore)
    {
        if (_closed || WindowState != WindowState.Normal) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var r)) return;
        var screen = restore && _normal?.HasValue == true
            ? Screen.AllScreens.FirstOrDefault(x => x.DeviceName == _normal.MonitorDeviceName) ?? Screen.FromHandle(handle)
            : Screen.FromHandle(handle);
        var area = Area(screen);
        if (area.IsEmpty || area.Width <= 0 || area.Height <= 0) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var bounds = restore && _normal?.HasValue == true
            ? _placement.CalculateRememberedBounds(_normal, area, MinWidth * dpi.DpiScaleX, MinHeight * dpi.DpiScaleY)
            : restore ? new Rect(area.Right - Width * dpi.DpiScaleX - 18, area.Bottom - Height * dpi.DpiScaleY - 18,
                Width * dpi.DpiScaleX, Height * dpi.DpiScaleY)
            : new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        var width = Math.Min(area.Width, bounds.Width);
        var height = Math.Min(area.Height, bounds.Height);
        SetWindowPos(handle, IntPtr.Zero, (int)Math.Clamp(bounds.Left, area.Left, area.Right - width),
            (int)Math.Clamp(bounds.Top, area.Top, area.Bottom - height), (int)Math.Round(width), (int)Math.Round(height),
            0x0004 | 0x0010); // Keep Z order and focus.
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr handle, out NativeRect rect);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);
}
