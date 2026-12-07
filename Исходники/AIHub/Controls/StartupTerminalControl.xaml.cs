using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using Media = System.Windows.Media;

namespace AIHub.Controls;

internal enum StartupStepState
{
    Waiting,
    Running,
    Completed,
    Skipped,
    Failed,
    Cancelled
}

public partial class StartupTerminalControl : System.Windows.Controls.UserControl
{
    private readonly ObservableCollection<StartupTerminalRow> _history = [];
    private Func<string, string> _localize = key => key;
    private string _summaryKey = "Startup.Terminal.Preparing";
    private int _eventRevision;

    public static readonly DependencyProperty WaitingProperty = ColorProperty(nameof(Waiting));
    public static readonly DependencyProperty ActiveProperty = ColorProperty(nameof(Active));
    public static readonly DependencyProperty SuccessProperty = ColorProperty(nameof(Success));
    public static readonly DependencyProperty WarningProperty = ColorProperty(nameof(Warning));
    public static readonly DependencyProperty ErrorProperty = ColorProperty(nameof(Error));

    public Media.Brush Waiting => (Media.Brush)GetValue(WaitingProperty);
    public Media.Brush Active => (Media.Brush)GetValue(ActiveProperty);
    public Media.Brush Success => (Media.Brush)GetValue(SuccessProperty);
    public Media.Brush Warning => (Media.Brush)GetValue(WarningProperty);
    public Media.Brush Error => (Media.Brush)GetValue(ErrorProperty);

    private static DependencyProperty ColorProperty(string name) =>
        DependencyProperty.Register(name, typeof(Media.Brush), typeof(StartupTerminalControl));

    public StartupTerminalControl()
    {
        InitializeComponent();
        HistoryList.ItemsSource = _history;
    }

    internal event EventHandler? RetryRequested;
    internal event EventHandler? ContinueRequested;

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        TitleText.Text = _localize("Startup.Terminal.Title");
        SummaryText.Text = _localize(_summaryKey);
        RetryButton.Content = _localize("Startup.Terminal.Retry");
        ContinueButton.Content = _localize("Startup.Terminal.Continue");
    }

    internal void ApplyTheme(bool dark)
    {
        Surface.Background = ColorBrush(dark ? "#0C1422" : "#EFF3F9");
        SetValue(WaitingProperty, ColorBrush(dark ? "#A4B3CB" : "#4D5C71"));
        SetValue(ActiveProperty, ColorBrush(dark ? "#72CBFC" : "#065F95"));
        SetValue(SuccessProperty, ColorBrush(dark ? "#7CE5AE" : "#1C6942"));
        SetValue(WarningProperty, ColorBrush(dark ? "#F0C777" : "#825610"));
        SetValue(ErrorProperty, ColorBrush(dark ? "#FF9A9A" : "#A11B29"));
    }

    private static Media.Brush ColorBrush(string value)
    {
        var brush = new Media.SolidColorBrush((Media.Color)Media.ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }

    internal void Report(string id, StartupStepState state, int percent, string detail)
    {
        percent = state == StartupStepState.Completed ? 100 : Math.Clamp(percent, 0, 99);
        var entry = new StartupTerminalRow(DateTime.Now.ToString("HH:mm:ss"), _localize("Startup.Terminal.Step." + id),
            state, _localize("Startup.Terminal.State." + state), $"{percent}%", detail);
        var follow = HistoryScroll.ScrollableHeight - HistoryScroll.VerticalOffset < 8;
        _history.Add(entry);
        if (_history.Count > 250) _history.RemoveAt(0);
        var revision = ++_eventRevision;
        if (follow && IsVisible)
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (revision == _eventRevision) HistoryScroll.ScrollToEnd();
            });
    }

    internal void ShowSummary(string key, bool offerRecovery = false)
    {
        _summaryKey = key;
        SummaryText.Text = _localize(key);
        RecoveryActions.Visibility = offerRecovery ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void UseDownloadMode(bool downloading)
    {
        _history.Clear();
        _eventRevision++;
        TitleText.Text = _localize(downloading ? "FirstLaunch.Download.Title" : "Startup.Terminal.Title");
        RetryButton.Content = _localize(downloading ? "FirstLaunch.Download.Retry" : "Startup.Terminal.Retry");
    }

    internal void SetDownloadPause(bool active)
    {
        RetryButton.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        ContinueButton.Content = _localize(active ? "FirstLaunch.Download.Pause" : "Startup.Terminal.Continue");
        if (active) RecoveryActions.Visibility = Visibility.Visible;
    }

    private void RetryButton_Click(object sender, RoutedEventArgs e) => RetryRequested?.Invoke(this, EventArgs.Empty);
    private void ContinueButton_Click(object sender, RoutedEventArgs e) => ContinueRequested?.Invoke(this, EventArgs.Empty);

    private sealed record StartupTerminalRow(string Time, string Title, StartupStepState State,
        string StateText, string PercentText, string Detail);
}
