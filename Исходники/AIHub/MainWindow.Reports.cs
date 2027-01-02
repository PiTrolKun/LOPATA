using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Services.Reports;

namespace AIHub;

public partial class MainWindow
{
    private readonly ReportReminder _reportReminder = new();
    private DispatcherTimer? _reportTimer;
    private ReportCenter? _reportCenter;
    private ReportWindow? _reportWindow;
    private ReportPanel? _reportSettings;
    private bool _reportsStarted, _reportsClosed, _reportsQueued;

    private void FitHeaderBrand(object sender, SizeChangedEventArgs args)
    {
        // Keep the network, report button and a scrollable strip of meters at large UI scales.
        var usual = ActualWidth < 980 ? 115 : ActualWidth < 1120 ? 175 : 300;
        var available = HeaderLayout.ActualWidth - HeaderActions.ActualWidth - 44 - 24 - 192;
        HeaderBrandText.MaxWidth = Math.Clamp(available, 0, usual);
        HeaderBrandText.Visibility = available < 90 ? Visibility.Collapsed : Visibility.Visible;
    }

    private ContentControl CreateReportSettings()
    {
        var host = new ContentControl { HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch, Focusable = false };
        AutomationProperties.SetAutomationId(host, "Settings.Reports");
        host.IsVisibleChanged += (_, _) =>
        {
            if (_reportsClosed) return;
            if (host.IsVisible && _reportSettings == null)
            {
                EnsureReportCenter();
                _reportSettings = new ReportPanel(L, _reportCenter, (activity, text) =>
                {
                    if (host.IsVisible && _reportWindow == null)
                        ResourcesHeader.ReportsButton.Present(activity, text);
                }, inline: true);
                host.Content = _reportSettings;
            }
            ScheduleReportUi();
        };
        return host;
    }

    private void InitializeReportUi()
    {
        ResourcesHeader.ReportsButton.Click += (_, _) => OpenReportWindow();
        ApplicationWorkspace.IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible && _reportWindow is { IsVisible: true } child) child.Hide();
            ScheduleReportUi();
        };
        Activated += (_, _) => ScheduleReportUi();
        StateChanged += (_, _) => ScheduleReportUi();
        IsEnabledChanged += (_, _) => ScheduleReportUi();
    }

    private void ScheduleReportUi()
    {
        if (_reportsQueued || _reportsClosed || Dispatcher.HasShutdownStarted) return;
        _reportsQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            _reportsQueued = false;
            if (_reportsClosed || _processShutdownComplete || _processShutdownPending) return;
            if (ApplicationWorkspace.IsVisible && WindowState != WindowState.Minimized)
            {
                EnsureReportCenter();
                if (_reportWindow is { IsVisible: false } child) child.Show();
            }
            RefreshReportUi();
        }, DispatcherPriority.ApplicationIdle);
    }

    private void EnsureReportCenter()
    {
        if (_reportsStarted || _reportsClosed) return;
        _reportsStarted = true;
        _reportCenter = ReportCenter.Open(() => _lastPassport, () => _appSettings.LanguageCode);
        if (_reportCenter != null) _reportCenter.Changed += OnReportEvent;
    }

    private void OnReportEvent()
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.InvokeAsync(RefreshReportUi, DispatcherPriority.Background);
    }

    private void RefreshReportUi()
    {
        if (_reportsClosed) return;
        if (_reportWindow is not { IsDemo: true } && _reportSettings is not { IsVisible: true, IsDemo: true, Busy: true })
        {
            var activity = _reportCenter?.Activity ?? ReportActivity.Disabled;
            var state = _reportCenter == null ? "UnavailableBuild" :
                activity == ReportActivity.Checking ? "State.Checking" :
                _reportCenter.Choice is { Decided: false } ? "Undecided" :
                _reportCenter.Choice.Flags == ReportFlags.None ? "OptedOut" : "State." + activity;
            ResourcesHeader.ReportsButton.Present(activity, L("Reports.Title") + " · " + L("Reports." + state));
        }
        _reportTimer?.Stop();
        if (_reportCenter == null || _reportCenter.Choice.Decided || _reportWindow != null || _reportSettings is { IsVisible: true } ||
            _processShutdownPending || _processShutdownComplete) return;
        var visible = ApplicationWorkspace.IsVisible && WindowState != WindowState.Minimized && IsActive && IsEnabled;
        if (!visible) return;
        var now = TimeSpan.FromMilliseconds(Environment.TickCount64);
        if (_reportReminder.Due(now, _reportCenter.Choice.Decided, visible, _reportWindow != null))
        {
            OpenReportWindow(introduction: true);
            return;
        }
        _reportTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher);
        _reportTimer.Interval = _reportReminder.Delay(now);
        _reportTimer.Tick -= ReportTimerTick;
        _reportTimer.Tick += ReportTimerTick;
        _reportTimer.Start();
    }

    private void ReportTimerTick(object? sender, EventArgs e) => RefreshReportUi();

    private void OpenReportWindow(bool introduction = false)
    {
        if (_reportsClosed || _processShutdownPending || _processShutdownComplete) return;
        EnsureReportCenter();
        if (_reportWindow is { } existing)
        {
            if (!existing.IsVisible) existing.Show();
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        _reportTimer?.Stop();
        if (!introduction && _reportSettings is { IsVisible: true } settings)
        {
            settings.Heading.BringIntoView();
            settings.Navigation.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
            return;
        }
        _reportWindow = new ReportWindow(this, L, _reportCenter, introduction,
            (activity, text) => ResourcesHeader.ReportsButton.Present(activity, text));
        _reportWindow.Closed += (_, _) =>
        {
            _reportWindow = null;
            if (_reportCenter is { Choice.Decided: false })
                _reportReminder.Dismiss(TimeSpan.FromMilliseconds(Environment.TickCount64));
            RefreshReportUi();
        };
        _reportWindow.Show();
    }

    private void DisposeReportUi()
    {
        _reportsClosed = true;
        _reportTimer?.Stop();
        if (_reportWindow is { IsLoaded: true } window) window.Close();
        _reportSettings?.EndSession();
        if (_reportCenter == null) return;
        _reportCenter.Changed -= OnReportEvent;
        _reportCenter.Dispose();
    }
}
