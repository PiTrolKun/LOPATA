using System.Diagnostics;
using System.Globalization;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AIHub.Services;

namespace AIHub.Controls;

public partial class HeaderResourceMonitor : System.Windows.Controls.UserControl
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private Func<IEnumerable<string>>? _paths;
    private Func<string, string> _localize = key => key;
    private HeaderResourceSampler? _sampler;
    private HeaderResourceSample? _sample;
    private bool _ownOnly;
    private bool _reading;
    private bool _closing;
    private string[] _diskLabels = [];
    private const string ChipIcon = "M 3,3 H 11 V 11 H 3 Z M 5,1 V 3 M 9,1 V 3 M 5,11 V 13 M 9,11 V 13 M 1,5 H 3 M 1,9 H 3 M 11,5 H 13 M 11,9 H 13";
    private const string GraphicsIcon = "M 2,3 H 14 V 11 H 2 Z M 2,2 V 13 M 5,11 V 13 H 10 M 11,7 A 2,2 0 1 1 7,7 A 2,2 0 1 1 11,7";
    private const string MemoryIcon = "M 1,3 H 15 V 10 H 1 Z M 4,5 V 8 M 7,5 V 8 M 10,5 V 8 M 4,10 V 12 M 7,10 V 12 M 10,10 V 12 M 13,10 V 12";
    private const string TemperatureIcon = "M 5,2 A 2,2 0 0 1 9,2 V 8 A 3,3 0 1 1 5,8 Z M 7,5 V 11 M 9,4 H 12 M 9,6 H 11";
    private readonly Meter[] _meters =
    [
        new(45, ChipIcon), new(45, TemperatureIcon), new(47, MemoryIcon, endsGroup: true),
        new(45, GraphicsIcon), new(45, TemperatureIcon, endsGroup: true), new(94, isNetwork: true)
    ];

    public HeaderResourceMonitor()
    {
        InitializeComponent();
        Metrics.ItemsSource = _meters[..^1];
        NetworkMetric.Content = _meters[^1];
        DiskCard.Visibility = Visibility.Collapsed;
        _timer.Tick += (_, _) => ReadOnTick();
        Loaded += (_, _) => { _closing = false; _timer.Start(); };
        Unloaded += (_, _) => Stop();
    }

    internal void Configure(Func<IEnumerable<string>> paths, Func<string, string> localize)
    {
        _paths = paths;
        _localize = localize;
        Render();
    }

    internal void RefreshLanguage() => Render();

    protected override void OnPreviewMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseRightButtonUp(e);
        ToggleScope();
        e.Handled = true;
    }

    private void ScopeButton_Click(object sender, RoutedEventArgs e) => ToggleScope();

    private void ToggleScope()
    {
        _ownOnly = !_ownOnly;
        Render();
    }

    private async void ReadOnTick()
    {
        if (_reading || _paths is null || !IsVisible || ActualWidth < 12 ||
            Window.GetWindow(this)?.WindowState == WindowState.Minimized) return;
        _reading = true;
        try
        {
            var paths = _paths().ToArray();
            var current = _sampler;
            var result = await Task.Run(async () =>
            {
                var sampler = current ?? new HeaderResourceSampler();
                try { return (Sampler: sampler, Sample: await sampler.ReadAsync(paths).ConfigureAwait(false)); }
                catch { if (current is null) sampler.Dispose(); throw; }
            });
            _sampler = result.Sampler;
            _sample = result.Sample;
            if (!_closing) Render();
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or
            System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
        {
            Debug.WriteLine($"Resource monitor sample: {error.GetType().Name}");
        }
        finally
        {
            _reading = false;
            if (_closing) DisposeSampler();
        }
    }

    private void Stop()
    {
        _closing = true;
        _timer.Stop();
        if (!_reading) DisposeSampler();
    }

    private void DisposeSampler()
    {
        var sampler = _sampler;
        _sampler = null;
        if (sampler is not null) _ = Task.Run(sampler.Dispose);
    }

    private void Render()
    {
        string T(string key) => _localize("Resources." + key);
        ScopeLabel.Text = T(_ownOnly ? "Scope.Own" : "Scope.All");
        ToolTip = T("Interaction");
        var current = _sample;
        var disks = current?.Disks.Select(disk => disk.UsedBytes is { } used && disk.TotalBytes is { } total
            ? $"{disk.Drive} {FormatSize(used)}/{FormatSize(total)}" : $"{disk.Drive} —").ToArray() ?? [];
        if (!_diskLabels.SequenceEqual(disks))
        {
            _diskLabels = disks;
            Disks.ItemsSource = disks;
            DiskCard.Visibility = disks.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        var network = HeaderNetworkUsage.Read();
        var description = T("Network") + ". " + T(network.TransportMeasured ? "NetworkMeasured" : "NetworkPartial");
        if (network.LastActivityAt > 0)
        {
            var lastActivity = DateTimeOffset.Now - Stopwatch.GetElapsedTime(network.LastActivityAt);
            description += $" {T("NetworkLastActivity")} {lastActivity:T}.";
        }
        _meters[0].Update(T("Cpu"), Percent(_ownOnly ? current?.OwnCpu : current?.SystemCpu));
        _meters[1].Update(T("Cpu"), Temperature(current?.CpuTemperature), description: T("CpuTemperature"));
        _meters[2].Update(T("Ram"), Percent(_ownOnly ? current?.OwnRam : current?.SystemRam));
        _meters[3].Update(T("Gpu"), Percent(_ownOnly ? current?.OwnGpu : current?.SystemGpu));
        _meters[4].Update(T("Gpu"), Temperature(current?.GpuTemperature), description: T("GpuTemperature"));
        _meters[5].Update(T("Network"), Rate(network.ReceiveRate, network.TransportMeasured), Rate(network.SendRate, network.TransportMeasured), description,
            NetworkMeterReading.IsRecent(network.ReceiveAt), NetworkMeterReading.IsRecent(network.SendAt));
    }

    private string Rate(double? rate, bool measured) => rate is { } bytes
        ? (measured ? "" : "≈ ") + FormatSize(bytes) + _localize("Resources.PerSecond") : "—";

    private string FormatSize(double bytes)
    {
        var (value, units) = bytes switch
        {
            >= 1L << 40 => (bytes / (1L << 40), "Resources.Tb"),
            >= 1L << 30 => (bytes / (1L << 30), "Units.Gb"),
            >= 1L << 20 => (bytes / (1L << 20), "Units.Mb"),
            >= 1L << 10 => (bytes / (1L << 10), "Units.Kb"),
            _ => (bytes, "Units.Bytes")
        };
        return value.ToString(value < 10 && units != "Units.Bytes" ? "0.#" : "0", CultureInfo.CurrentCulture)
            + " " + _localize(units);
    }

    private static string Percent(double? value) => value is { } n ? n.ToString("0") + "%" : "—";
    private static string Temperature(double? value) => value is { } n ? n.ToString("0") + " °C" : "—";

    private void DiskScroll_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (DiskScroll.ScrollableHeight <= 0) return;
        DiskScroll.ScrollToVerticalOffset(DiskScroll.VerticalOffset + (e.Delta > 0 ? -16 : 16));
        e.Handled = true;
    }

    private void MetricScroll_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (DiskScroll.IsMouseOver && DiskScroll.ScrollableHeight > 0 || MetricScroll.ScrollableWidth <= 0) return;
        MetricScroll.ScrollToHorizontalOffset(MetricScroll.HorizontalOffset + (e.Delta > 0 ? -58 : 58));
        e.Handled = true;
    }

    private sealed class Meter(double width, string? icon = null, bool endsGroup = false, bool isNetwork = false)
        : INotifyPropertyChanged
    {
        public double Width { get; } = width;
        public Geometry? Icon { get; } = icon is null ? null : Geometry.Parse(icon);
        public bool EndsGroup { get; } = endsGroup;
        public bool IsNetwork { get; } = isNetwork;
        public string Label { get; private set; } = "";
        public string Value { get; private set; } = "";
        public string Secondary { get; private set; } = "";
        public string Accessibility { get; private set; } = "";
        public bool ReceiveActive { get; private set; }
        public bool SendActive { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void Update(string label, string value, string secondary = "", string? description = null,
            bool receiveActive = false, bool sendActive = false)
        {
            var accessibility = IsNetwork
                ? $"{description ?? label} ↓ {value} ↑ {secondary}" : $"{description ?? label} {value}";
            if (Label == label && Value == value && Secondary == secondary && Accessibility == accessibility
                && ReceiveActive == receiveActive && SendActive == sendActive) return;
            Label = label;
            Value = value;
            Secondary = secondary;
            Accessibility = accessibility;
            ReceiveActive = receiveActive;
            SendActive = sendActive;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        }
    }
}
