using System.Windows;
using System.Windows.Automation;
using AIHub.Models;
using AIHub.Services;
using Wpf = System.Windows.Controls;

namespace AIHub.Controls;

// Private commands are scoped to this project, never added to history or the tray.
internal sealed class StoppedWorkButton : Wpf.Button
{
    private readonly Func<string?> _project;
    private readonly string[] _kinds;
    private readonly Action<Exception> _onError;
    private readonly Func<string, string> _localize;
    private BackgroundOperationController? _controller;

    internal StoppedWorkButton(Func<string?> project, Func<string, string> localize,
        Action<Exception> onError, params string[] kinds)
    {
        _project = project;
        _kinds = kinds;
        _localize = localize;
        _onError = onError;
        Visibility = Visibility.Collapsed;
        Padding = new Thickness(10, 4, 10, 4);
        Margin = new Thickness(0, 0, 6, 4);
        AutomationProperties.SetAutomationId(this, "EmergencyStop.Resume." + kinds[0]);
        Loaded += (_, _) =>
        {
            _controller = ApplicationBackgroundOperations.Current;
            if (_controller is not null) _controller.Changed += Changed;
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            if (_controller is not null) _controller.Changed -= Changed;
            _controller = null;
        };
        Click += (_, _) =>
        {
            var menu = new Wpf.ContextMenu { PlacementTarget = this };
            foreach (var job in Jobs())
            {
                var item = new Wpf.MenuItem { Header = $"{job.Title} · {job.UpdatedUtc.LocalDateTime:g}" };
                item.Click += async (_, _) =>
                {
                    if (_controller is not { } controller || !Jobs().Any(current => current.Id == job.Id)) return;
                    try { await controller.ResumeAsync(job.Id, ApplicationBackgroundOperations.ExitToken); }
                    catch (OperationCanceledException) { }
                    catch (Exception error) { _onError(error); }
                };
                menu.Items.Add(item);
            }
            menu.IsOpen = menu.Items.Count > 0;
        };
    }

    private IEnumerable<BackgroundOperationState> Jobs() =>
        _kinds.SelectMany(kind => _controller?.StoppedFor(kind, _project()) ?? [])
            .Where(state => state.Private && state.Project == _project());

    private void Changed()
    {
        if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(Refresh);
    }

    internal void Refresh()
    {
        Content = _localize("EmergencyStop.Resume");
        Visibility = Jobs().Any() ? Visibility.Visible : Visibility.Collapsed;
        IsEnabled = _controller is { BlocksNewWork: false };
    }
}
