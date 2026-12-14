using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AIHub.Models;
using AIHub.Services;
using Button = System.Windows.Controls.Button;
using Control = System.Windows.Controls.Control;
using ListBox = System.Windows.Controls.ListBox;
using ProgressBar = System.Windows.Controls.ProgressBar;
using SelectionMode = System.Windows.Controls.SelectionMode;
using TextBox = System.Windows.Controls.TextBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using OpenFolderDialog = Microsoft.Win32.OpenFolderDialog;

namespace AIHub.Controls;

internal sealed class MusicLoraTrainingWindow : Window
{
    private const double BytesPerGiB = 1_073_741_824d;
    private readonly string _root;
    private readonly Func<string, string> _localize;
    private readonly BackgroundOperationController? _controller = ApplicationBackgroundOperations.Current;
    private readonly TextBox _name = new() { MaxLength = 100 };
    private readonly TextBox _style = new() { MinHeight = 75, MaxLength = 2000, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _exclusion = new() { MinHeight = 58, MaxLength = 1000, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _outputFolder = new();
    private readonly ListBox _references = new() { MinHeight = 95, MaxHeight = 155, SelectionMode = SelectionMode.Extended };
    private readonly ListBox _negatives = new() { MinHeight = 95, MaxHeight = 155, SelectionMode = SelectionMode.Extended };
    private readonly Slider _cpu = BudgetSlider();
    private readonly Slider _vram = BudgetSlider();
    private readonly TextBlock _formStatus = MusicWishUi.Text("");
    private readonly TextBlock _phase = MusicWishUi.Text("", heading: true);
    private readonly TextBlock _resources = MusicWishUi.Text("");
    private readonly ProgressBar _progress = new() { Height = 8, Margin = new(0, 7, 0, 12) };
    private readonly TextBox _log = new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        MinHeight = 150
    };
    private readonly Button _pause;
    private readonly Button _resume;
    private readonly Button _cancel;
    private readonly Button _newRun;
    private readonly Button _openMusic;
    private readonly Button _openFolder;
    private readonly FrameworkElement _form;
    private readonly FrameworkElement _journal;
    private BackgroundOperationState? _lastState;
    private string? _lastStage;
    private string? _acknowledged;
    private string? _savedAdapter;
    private bool _windowClosed;
    private bool _starting;

    internal string? JobId { get; private set; }

    internal MusicLoraTrainingWindow(Window owner, string modelsRoot, Func<string, string> localize, Action openMusic,
        BackgroundOperationState? state = null, MusicLoraTrainingOptions? options = null)
    {
        Owner = owner;
        _root = modelsRoot;
        _localize = localize;
        MusicWishUi.PrepareWindow(this, T("Title"), "Music.Training.Window", 820);
        MinWidth = 540;
        Height = 785;
        MaxHeight = Math.Max(560, SystemParameters.WorkArea.Height - 28);
        _pause = MusicWishUi.Button(T("Pause"), "Music.Training.Pause", () => _ = PauseAsync());
        _resume = MusicWishUi.Button(T("Resume"), "Music.Training.Resume", () => _ = ResumeAsync());
        _cancel = MusicWishUi.Button(_localize("Common.Cancel"), "Music.Training.Cancel", () => _ = CancelAsync());
        _newRun = MusicWishUi.Button(T("New"), "Music.Training.New", ResetForm);
        _openMusic = MusicWishUi.Button(T("OpenMusic"), "Music.Training.OpenMusic", () => { Close(); openMusic(); });
        _openFolder = MusicWishUi.Button(T("OpenFolder"), "Music.Training.OpenFolder", OpenOutputFolder);
        _openFolder.Visibility = Visibility.Collapsed;
        _form = BuildForm();
        _journal = BuildJournal();
        MusicLoraTrainingWork.ProgressChanged += ReceiveProgress;
        if (_controller is not null) _controller.Changed += QueueRefresh;
        Loaded += (_, _) => RefreshActions();
        Closed += (_, _) =>
        {
            _windowClosed = true;
            MusicLoraTrainingWork.ProgressChanged -= ReceiveProgress;
            if (_controller is not null) _controller.Changed -= QueueRefresh;
        };
        Content = _form;
        _outputFolder.Text = options?.OutputDirectory ?? "";
        if (options is not null)
        {
            _name.Text = options.Name;
            _style.Text = options.Style;
            _exclusion.Text = options.Exclusion;
            foreach (var path in options.References) _references.Items.Add(path);
            foreach (var path in options.Negatives) _negatives.Items.Add(path);
            _cpu.Value = options.CpuPercent;
            _vram.Value = options.VramPercent;
        }
        if (state is not null)
        {
            _lastState = state;
            OpenJournal(state.Id);
            foreach (var update in MusicLoraTrainingWork.ReadJournal(state.Id)) ShowUpdate(update);
            RefreshActions();
        }
    }

    private string T(string key) => _localize("Music.Training." + key);
    private static Slider BudgetSlider() => new()
    {
        Minimum = 1, Maximum = 100, Value = 50, TickFrequency = 1,
        SmallChange = 1, LargeChange = 5, IsSnapToTickEnabled = true, AutoToolTipPlacement = AutoToolTipPlacement.TopLeft
    };

    private FrameworkElement BuildForm()
    {
        var panel = new StackPanel { Margin = new(22) };
        panel.Children.Add(MusicWishUi.Text(T("Model"), heading: true));
        AddInput(panel, "Name", _name);
        AddInput(panel, "Style", _style);
        AddInput(panel, "Exclusion", _exclusion);
        panel.Children.Add(MusicWishUi.Text(T("ExclusionHelp")));
        var recordings = new Grid { Margin = new(0, 5, 0, 6) };
        recordings.ColumnDefinitions.Add(new ColumnDefinition());
        recordings.ColumnDefinitions.Add(new ColumnDefinition());
        var referencePanel = FilesPanel("References", _references, _negatives);
        referencePanel.Margin = new(0, 0, 8, 0);
        var negativePanel = FilesPanel("Negatives", _negatives, _references);
        negativePanel.Margin = new(8, 0, 0, 0);
        Grid.SetColumn(negativePanel, 1);
        recordings.Children.Add(referencePanel);
        recordings.Children.Add(negativePanel);
        panel.Children.Add(recordings);
        AddBudget(panel, "Cpu", _cpu);
        AddBudget(panel, "Vram", _vram, MusicLoraTrainingComponents.DedicatedVideoMemoryBytes());
        panel.Children.Add(MusicWishUi.Text(T("OutputFolder")));
        var folderRow = new Grid();
        folderRow.ColumnDefinitions.Add(new ColumnDefinition());
        folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _outputFolder.Margin = new(0, 3, 8, 3);
        AutomationProperties.SetName(_outputFolder, T("OutputFolder"));
        AutomationProperties.SetAutomationId(_outputFolder, "Music.Training.OutputFolder");
        folderRow.Children.Add(_outputFolder);
        var browse = MusicWishUi.Button(_localize("AudioShell.Browse"), "Music.Training.OutputFolder.Browse", BrowseOutputFolder);
        Grid.SetColumn(browse, 1);
        folderRow.Children.Add(browse);
        panel.Children.Add(folderRow);
        panel.Children.Add(MusicWishUi.Text(T("OutputHelp")));
        panel.Children.Add(_formStatus);
        var actions = new WrapPanel();
        actions.Children.Add(MusicWishUi.Button(T("Start"), "Music.Training.Start", () => _ = StartAsync()));
        actions.Children.Add(MusicWishUi.Button(_localize("Common.Close"), "Music.Training.Close", Close));
        panel.Children.Add(actions);
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    private void AddInput(StackPanel panel, string label, Control field)
    {
        panel.Children.Add(MusicWishUi.Text(T(label)));
        field.Margin = new(0, 0, 0, 5);
        AutomationProperties.SetName(field, T(label));
        AutomationProperties.SetAutomationId(field, "Music.Training." + label);
        panel.Children.Add(field);
    }

    private StackPanel FilesPanel(string label, ListBox list, ListBox other)
    {
        var panel = new StackPanel();
        AddInput(panel, label, list);
        var actions = new WrapPanel();
        actions.Children.Add(MusicWishUi.Button(T("AddFiles"), "Music.Training." + label + ".Add", () => AddFiles(list, other)));
        actions.Children.Add(MusicWishUi.Button(T("RemoveFiles"), "Music.Training." + label + ".Remove", () =>
        {
            foreach (var item in list.SelectedItems.Cast<object>().ToArray()) list.Items.Remove(item);
        }));
        panel.Children.Add(actions);
        return panel;
    }

    private void AddFiles(ListBox destination, ListBox other)
    {
        var dialog = new OpenFileDialog { Filter = _localize("VideoPrep.BoardAudioFilter"), Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        var present = destination.Items.Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var otherSet = other.Items.Cast<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var wanted = dialog.FileNames.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (wanted.Any(otherSet.Contains))
        {
            _formStatus.Text = T("FileConflict");
            return;
        }
        foreach (var path in wanted.Where(path => !present.Contains(path))) destination.Items.Add(path);
        _formStatus.Text = "";
    }

    private void BrowseOutputFolder()
    {
        var dialog = new OpenFolderDialog { Title = T("OutputFolder") };
        if (Directory.Exists(_outputFolder.Text)) dialog.InitialDirectory = _outputFolder.Text;
        if (dialog.ShowDialog(this) != true) return;
        _outputFolder.Text = dialog.FolderName;
        _formStatus.Text = "";
    }

    private void OpenOutputFolder()
    {
        if (_savedAdapter is null) return;
        try
        {
            if (Path.GetDirectoryName(_savedAdapter) is { } folder && Directory.Exists(folder))
            {
                using var process = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
                return;
            }
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) { }
        Append(T("FolderOpenFailed"));
    }

    private void AddBudget(StackPanel panel, string name, Slider budget, long totalBytes = 0)
    {
        var label = MusicWishUi.Text("");
        var title = T(name);
        AutomationProperties.SetName(budget, title);
        AutomationProperties.SetAutomationId(budget, "Music.Training." + name);
        void Refresh()
        {
            var display = totalBytes > 0
                ? string.Format(CultureInfo.CurrentCulture, T("BudgetWithMemory"), title, budget.Value, totalBytes * budget.Value / 100 / BytesPerGiB)
                : string.Format(CultureInfo.CurrentCulture, T("Budget"), title, budget.Value);
            label.Text = display;
        }
        budget.ValueChanged += (_, _) => Refresh();
        Refresh();
        panel.Children.Add(label);
        panel.Children.Add(budget);
    }

    private FrameworkElement BuildJournal()
    {
        var layout = new DockPanel { Margin = new(22) };
        var header = new StackPanel();
        header.Children.Add(_phase);
        header.Children.Add(_resources);
        AutomationProperties.SetName(_progress, T("Progress"));
        header.Children.Add(_progress);
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        var actions = new WrapPanel { Margin = new(0, 8, 0, 0) };
        foreach (var button in new[] { _pause, _resume, _cancel, _openMusic, _openFolder, _newRun }) actions.Children.Add(button);
        actions.Children.Add(MusicWishUi.Button(_localize("Common.Close"), "Music.Training.Log.Close", Close));
        DockPanel.SetDock(actions, Dock.Bottom);
        layout.Children.Add(actions);
        AutomationProperties.SetName(_log, T("Journal"));
        AutomationProperties.SetAutomationId(_log, "Music.Training.Journal");
        layout.Children.Add(_log);
        return layout;
    }

    private async Task StartAsync()
    {
        if (_starting || JobId is not null) return;
        if (string.IsNullOrWhiteSpace(_name.Text) || string.IsNullOrWhiteSpace(_style.Text) || _references.Items.Count == 0)
        {
            _formStatus.Text = T("Required");
            return;
        }
        if (_controller?.BlocksNewWork == true)
        {
            _formStatus.Text = T("ActiveTask");
            return;
        }
        var enteredFolder = _outputFolder.Text.Trim();
        string? folder = null;
        if (enteredFolder.Length > 0)
        {
            try
            {
                if (Path.IsPathFullyQualified(enteredFolder)) folder = Path.GetFullPath(enteredFolder);
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException) { }
            if (folder is null)
            {
                _formStatus.Text = T("OutputFolderInvalid");
                _outputFolder.Focus();
                return;
            }
        }
        var options = new MusicLoraTrainingOptions(_name.Text.Trim(), _style.Text.Trim(), _exclusion.Text.Trim(),
            _references.Items.Cast<string>().ToArray(), _negatives.Items.Cast<string>().ToArray(), (int)_cpu.Value, (int)_vram.Value)
            { OutputDirectory = folder };
        _outputFolder.Text = folder ?? "";
        var id = Guid.NewGuid().ToString("N");
        _starting = true;
        OpenJournal(id);
        RefreshActions();
        try { await MusicLoraTrainingWork.StartAsync(id, new(_root, options), CancellationToken.None); }
        catch (OperationCanceledException) { Append(T("Cancelled")); }
        catch (Exception error) { Append(ErrorText(error)); }
        finally { _starting = false; RefreshActions(); }
    }

    private void OpenJournal(string id)
    {
        JobId = id;
        Title = T("Journal");
        Content = _journal;
        _phase.Text = T("Starting");
        _progress.IsIndeterminate = true;
    }

    private void ResetForm()
    {
        if (JobId is { } id && _controller?.HasLiveOperation(id) == true) return;
        JobId = null;
        _lastState = null;
        _lastStage = null;
        _savedAdapter = null;
        _openFolder.Visibility = Visibility.Collapsed;
        _log.Clear();
        _outputFolder.Clear();
        _resources.Text = "";
        _formStatus.Text = "";
        _progress.Value = 0;
        Title = T("Title");
        Content = _form;
    }

    private Task PauseAsync() => CommandAsync(id => _controller?.PauseAsync(id) ?? Task.CompletedTask);
    private Task ResumeAsync() => CommandAsync(id => _controller?.ResumeAsync(id, CancellationToken.None) ?? Task.CompletedTask);
    private Task CancelAsync() => CommandAsync(id => MusicLoraTrainingWork.CancelAsync(id, _controller));

    private async Task CommandAsync(Func<string, Task> action)
    {
        if (JobId is not { } id) return;
        try { await action(id); }
        catch (OperationCanceledException) { }
        catch (Exception error) { Append(ErrorText(error)); }
        RefreshActions();
    }

    private void QueueRefresh()
    {
        if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(new Action(RefreshActions));
    }

    private void ReceiveProgress(string id, MusicLoraTrainingUpdate report)
    {
        if (string.Equals(JobId, id, StringComparison.Ordinal) && !Dispatcher.HasShutdownStarted)
            Dispatcher.BeginInvoke(new Action(() => { if (!_windowClosed && JobId == id) ShowUpdate(report); }));
    }

    private void ShowUpdate(MusicLoraTrainingUpdate report)
    {
        if (report.Stage is not ("resources" or "logging") && report.Stage != _lastStage)
        {
            _lastStage = report.Stage;
            _phase.Text = LocalizedOr("Stage." + report.Stage, report.Stage);
            Append(_phase.Text);
        }
        if (report.Stage == "cuda_restart" &&
            int.TryParse(report.Message, NumberStyles.None, CultureInfo.InvariantCulture, out var attempt))
            Append(string.Format(CultureInfo.CurrentCulture, T("RestartAttempt"),
                attempt, MusicLoraTrainingSession.MaximumCudaAttempts));
        else if (!string.IsNullOrWhiteSpace(report.Message))
            Append(report.Message);
        if (report.Stage == "export_path" && !string.IsNullOrWhiteSpace(report.Message) && Path.IsPathFullyQualified(report.Message))
        {
            _savedAdapter = report.Message;
            RefreshActions();
        }
        if (report.Progress is { } progress && double.IsFinite(progress))
        {
            _progress.IsIndeterminate = false;
            _progress.Value = 100 * Math.Clamp(progress, 0, 1);
        }
        else if (report.Stage is "selection" or "weights" or "cuda_warmup" or "cuda_restart" or "placement" or "export")
            _progress.IsIndeterminate = true;
        if (report.CpuPercent.HasValue || report.VramGiB.HasValue || report.GpuPercent.HasValue)
            _resources.Text = string.Format(CultureInfo.CurrentCulture, T("Resources"),
                Resource(report.CpuPercent), Resource(report.VramGiB), Resource(report.GpuPercent));
    }

    private static string Resource(double? value) => value?.ToString("0.#", CultureInfo.CurrentCulture) ?? "—";

    private string LocalizedOr(string key, string fallback)
    {
        var phrase = T(key);
        return phrase == "Music.Training." + key ? fallback : phrase;
    }

    private string ErrorText(Exception error)
    {
        var message = error.Message;
        return T("Failed") + " " + (message.StartsWith("Music.", StringComparison.Ordinal) && _localize(message) != message
            ? _localize(message) : message);
    }

    private void Append(string line)
    {
        if (_log.Text.Length > 40_000)
        {
            var boundary = _log.Text.IndexOf('\n', 18_000);
            if (boundary >= 0) _log.Text = _log.Text[(boundary + 1)..];
        }
        _log.AppendText($"{DateTime.Now:HH:mm:ss}  {line}{Environment.NewLine}");
        _log.ScrollToEnd();
    }

    private void RefreshActions()
    {
        if (_windowClosed || JobId is not { } id) return;
        var state = _controller?.FindIslandOperation(id) ?? _lastState;
        if (state is not null) _lastState = state;
        var phase = state?.Phase;
        var active = phase is BackgroundOperationPhase.Running or BackgroundOperationPhase.Pausing or BackgroundOperationPhase.Countdown;
        var parked = phase is BackgroundOperationPhase.Waiting or BackgroundOperationPhase.Paused;
        _pause.IsEnabled = phase == BackgroundOperationPhase.Running;
        _resume.IsEnabled = parked;
        _cancel.IsEnabled = active || parked;
        _newRun.IsEnabled = !_starting && !active && !parked;
        _openMusic.IsEnabled = phase == BackgroundOperationPhase.Completed;
        _openFolder.Visibility = phase == BackgroundOperationPhase.Completed && _savedAdapter is not null
            ? Visibility.Visible : Visibility.Collapsed;
        if (phase is BackgroundOperationPhase.Pausing or BackgroundOperationPhase.Paused or BackgroundOperationPhase.Waiting
            or BackgroundOperationPhase.Completed or BackgroundOperationPhase.Failed or BackgroundOperationPhase.Canceled)
        {
            _progress.IsIndeterminate = false;
            _phase.Text = T(phase switch
            {
                BackgroundOperationPhase.Pausing => "Pausing",
                BackgroundOperationPhase.Paused => "Paused",
                BackgroundOperationPhase.Waiting => "Waiting",
                BackgroundOperationPhase.Completed => "Ready",
                BackgroundOperationPhase.Canceled => "Cancelled",
                _ => "Failed"
            });
        }
        if (phase == BackgroundOperationPhase.Completed)
        {
            _progress.Value = 100;
            if (IsVisible && _acknowledged != id)
            {
                _acknowledged = id;
                _controller?.Acknowledge(id);
            }
        }
    }
}
