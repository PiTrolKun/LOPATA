using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;
using Button = System.Windows.Controls.Button;
using ProgressBar = System.Windows.Controls.ProgressBar;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private void OpenUltraHelp()
    {
        if (!IsUltra || _project.Settings.Deno is not { UltraProfile: { } selected } size
            || Window.GetWindow(this) is not { } owner) return;
        string L(string key) => _l("SongClip.Ultra." + key);
        var window = new Window { Owner = owner, ShowInTaskbar = false };
        MusicWishUi.PrepareWindow(window, SongClipUltra.Title, "SongClip.Ultra.Info", 680);
        window.MaxHeight = Math.Max(350, SystemParameters.WorkArea.Height - 40);
        var panel = new StackPanel { Margin = new(18, 8, 18, 8) };
        var body = new DockPanel();
        window.Content = body;
        var footer = new StackPanel { Margin = new(18, 4, 18, 12) };
        DockPanel.SetDock(footer, Dock.Bottom);
        body.Children.Add(footer);
        body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var header = MusicWishUi.Text($"{_l(SongClipUltra.NameKey(selected))} · {size.Width} × {size.Height}", true);
        panel.Children.Add(header);
        panel.Children.Add(MusicWishUi.Text(L("Finish")));
        var estimates = new Dictionary<string, TextBlock>();
        foreach (var profile in SongClipUltra.Profiles)
        {
            var key = SongClipUltra.NameKey(profile);
            var row = new DockPanel { Margin = new(0, 7, 0, 0) };
            var forecast = MusicWishUi.Text("");
            forecast.FontWeight = FontWeights.SemiBold;
            AutomationProperties.SetAutomationId(forecast, "SongClip.Ultra.Estimate." + profile);
            estimates.Add(profile, forecast);
            DockPanel.SetDock(forecast, Dock.Right);
            row.Children.Add(forecast);
            row.Children.Add(MusicWishUi.Text((selected == profile ? "✓  " : "") + _l(key), true));
            panel.Children.Add(row);
            panel.Children.Add(MusicWishUi.Text(_l(key + ".Help")));
        }
        var detail = MusicWishUi.Text("");
        panel.Children.Add(detail);
        panel.Children.Add(MusicWishUi.Text(L("Accuracy")));
        panel.Children.Add(MusicWishUi.Text(L("Sample")));
        var status = MusicWishUi.Text("");
        AutomationProperties.SetAutomationId(status, "SongClip.Ultra.Status");
        var progress = new ProgressBar { Height = 6, Maximum = 1, Visibility = Visibility.Collapsed };
        footer.Children.Add(status);
        footer.Children.Add(progress);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        footer.Children.Add(actions);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        CancellationTokenSource? run = null;
        var start = new Button { Content = L("Measure"), IsEnabled = false, Margin = new(0, 6, 6, 0) };
        AutomationProperties.SetAutomationId(start, "SongClip.Ultra.Measure");
        var cancel = new Button { Content = L("Dismiss"), Margin = new(0, 6, 0, 0) };
        actions.Children.Add(start);
        actions.Children.Add(cancel);
        var sample = SongClipUltraEstimate.Read(size.Width, size.Height);
        double? length = null;
        SongClipMontageSlot[]? slots = null;
        bool Allowed() => UltraReady && !_busy && OwnOperationState is null && ScriptOperation is null;

        void Display()
        {
            var duration = length is double seconds ? TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss") : L("PerMinute");
            header.Text = $"{_l(SongClipUltra.NameKey(selected))} · {size.Width} × {size.Height} · {duration}";
            bool stale = sample is not null && sample.Fingerprint != SongClipUltraEstimate.MachineKey();
            detail.Text = stale ? L("Stale") : sample is null ? L("NoEstimate")
                : string.Format(L("Measured"), sample.MeasuredUtc.ToLocalTime(), sample.Device);
            foreach (var (profile, label) in estimates)
            {
                label.Text = sample is null || stale ? "" : string.Format(L("Minutes"),
                    Math.Max(1, Math.Round(sample.Predict(profile, length ?? 60, slots) / 60)));
            }
        }

        window.Loaded += async (_, _) =>
        {
            try
            {
                if (_project.Song.Length > 0)
                {
                    await VideoRuntime.PrepareAsync(lifetime.Token);
                    using var audio = await VideoRuntime.ProbeAsync(_store.Resolve(_project.Id, _project.Song), lifetime.Token);
                    if (double.TryParse(audio.RootElement.GetProperty("format").GetProperty("duration").GetString(),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && SongClipVisualProtocol.CanRepresentDuration(seconds, 24))
                        length = seconds;
                    slots = ReadUltraSlots();
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { status.Text = L("AudioUnknown"); ComponentAuditFailures.Report(ex); }
            if (!window.IsVisible) return;
            Display();
            start.IsEnabled = Allowed();
            if (!start.IsEnabled) status.Text = L("Unavailable");
        };
        start.Click += async (_, _) =>
        {
            if (run is not null || !Allowed()) return;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            run = stop;
            start.IsEnabled = false;
            cancel.Content = L("StopMeasure");
            progress.Value = 0;
            progress.Visibility = Visibility.Visible;
            status.Text = L("Measuring");
            IProgress<double> updates = new Progress<double>(value =>
            {
                if (run == stop && double.IsFinite(value)) progress.Value = Math.Clamp(value, 0, 1);
            });
            try
            {
                sample = await SongClipUltraBenchmark.MeasureAsync(_root, _connections, size.Width, size.Height,
                    (value, _) => updates.Report(value), stop.Token);
                Display();
                status.Text = L("Done");
            }
            catch (OperationCanceledException) { status.Text = _l("SongClip.Canceled"); }
            catch (Exception error)
            {
                ComponentAuditFailures.Report(error);
                var reason = _l(error.Message);
                status.Text = L("Failed") + " " + (reason == error.Message ? error.Message.Split('\n')[0] : reason);
            }
            finally
            {
                run = null;
                progress.Visibility = Visibility.Collapsed;
                cancel.Content = L("Dismiss");
                cancel.IsEnabled = true;
                start.IsEnabled = Allowed();
            }
        };
        cancel.Click += (_, _) =>
        {
            if (run is null) window.Close();
            else { cancel.IsEnabled = false; run.Cancel(); }
        };
        window.Closing += (_, e) =>
        {
            if (run is null) return;
            e.Cancel = !ApplicationBackgroundOperations.ExitToken.IsCancellationRequested;
            run.Cancel();
        };
        window.Closed += (_, _) => lifetime.Cancel();
        window.ShowDialog();
    }

    private SongClipMontageSlot[]? ReadUltraSlots()
    {
        if (_generationAttempt is { } active && active.ProjectId == _project.Id && active.Song == _project.Song
            && active.ApprovedScript is { } approved) return approved.Analysis.Slots;
        if (_project.ScreenwriterModel is null) return null;
        var path = _store.Resolve(_project.Id, "screenwriter/script.json");
        if (!File.Exists(path)) return null;
        try
        {
            var state = JsonSerializer.Deserialize<SongClipScreenwriterState>(File.ReadAllText(path));
            return state?.Selected is { Complete: true } version ? version.Slots(state.Analysis) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
