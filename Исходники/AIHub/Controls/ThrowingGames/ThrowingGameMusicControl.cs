using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using AIHub.Controls.VideoEditor;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using Orientation = System.Windows.Controls.Orientation;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameMusicControl : UserControl
{
    private const string Prefix = "ThrowingGames.Music.";
    private readonly ThrowingGameProjects _store;
    private readonly string _projectId;
    private readonly Action<IReadOnlySet<Guid>?> _updateGame;
    private readonly MusicAudioPlayer _preview = new();
    private readonly StackPanel _tracks = new();
    private readonly ComboBox _era = new() { MinWidth = 142, Margin = new(0, 3, 5, 3) };
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 100, IsSnapToTickEnabled = true, MinWidth = 140 };
    private readonly DispatcherTimer _saveVolume = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly TextBlock _volumeLabel = Text();
    private readonly TextBlock _eraLabel = Text();
    private readonly TextBlock _status = Text();
    private readonly Slider _seek = new() { Minimum = 0, SmallChange = 1, LargeChange = 5, IsMoveToPointEnabled = true };
    private readonly TextBlock _previewTime = Text();
    private readonly DockPanel _previewTimeline = new() { Margin = new(0, 0, 4, 4) };
    private readonly DispatcherTimer _previewClock = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly Button _import;
    private readonly Button _generate;
    private readonly Button _cancel;
    private readonly Button _delete;
    private readonly HashSet<Guid> _marked = [];
    private readonly Dictionary<Guid, Button> _previewButtons = [];
    private readonly Dictionary<Guid, StackPanel> _previewRows = [];
    private Func<string, string> _localize;
    private ThrowingGameMusic _music = ThrowingGameMusic.Empty;
    private CancellationTokenSource? _work;
    private string? _statusKey;
    private bool _refreshing;
    private bool _updatingTimeline;
    private bool _scrubbing;
    private bool _available = true;
    private Guid? _previewTrack;
    private StackPanel? _timelineRow;

    internal bool Busy => _work is not null;
    internal event Action? BusyChanged;

    internal ThrowingGameMusicControl(ThrowingGameProjects store, string projectId, Func<string, string> localize,
        Action<IReadOnlySet<Guid>?> updateGame)
    {
        _store = store;
        _projectId = projectId;
        _localize = localize;
        _updateGame = updateGame;
        Margin = new(10, 0, 10, 10);
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        AutomationProperties.SetAutomationId(this, Prefix + "Workspace");
        var content = new StackPanel();
        Content = content;

        _import = Command("Import", () => _ = ImportAsync());
        _generate = Command("Generate", () => _ = GenerateAsync());
        _cancel = Command("Cancel", () => _work?.Cancel());
        _delete = Command("DeleteMarked", () => _ = DeleteAsync());
        _eraLabel.Margin = new(0, 0, 5, 0);
        _eraLabel.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(_era, Prefix + "Era");
        AutomationProperties.SetLabeledBy(_era, _eraLabel);
        var actions = new WrapPanel { Children = { _import, _eraLabel, _era, _generate, _cancel } };
        content.Children.Add(actions);

        _volumeLabel.Margin = new(0, 3, 5, 3);
        _volumeLabel.VerticalAlignment = VerticalAlignment.Center;
        _volume.Margin = new(2, 4, 5, 4);
        AutomationProperties.SetAutomationId(_volume, Prefix + "Volume");
        AutomationProperties.SetLabeledBy(_volume, _volumeLabel);
        content.Children.Add(new WrapPanel { Children = { _volumeLabel, _volume } });
        _status.Margin = new(0, 4, 0, 0);
        AutomationProperties.SetAutomationId(_status, Prefix + "Status");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        content.Children.Add(_status);
        content.Children.Add(_tracks);
        content.Children.Add(new WrapPanel { Children = { _delete } });

        _previewTime.Margin = new(8, 0, 0, 0);
        _previewTime.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(_seek, Prefix + "Seek");
        AutomationProperties.SetAutomationId(_previewTime, Prefix + "Time");
        DockPanel.SetDock(_previewTime, Dock.Right);
        _previewTimeline.Children.Add(_previewTime);
        _previewTimeline.Children.Add(_seek);
        _seek.ValueChanged += (_, e) =>
        {
            if (_updatingTimeline || !_preview.IsReady) return;
            var position = TimeSpan.FromSeconds(e.NewValue);
            if (!_scrubbing) _preview.Seek(position);
            ShowPreviewTime(position);
        };
        _seek.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _scrubbing = true));
        _seek.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, e) =>
        {
            _scrubbing = false;
            if (!e.Canceled && _preview.IsReady) _preview.Seek(TimeSpan.FromSeconds(_seek.Value));
            UpdateTimeline();
        }));

        _era.SelectionChanged += (_, _) =>
        {
            if (!_refreshing && _era.SelectedItem is ComboBoxItem { Tag: ThrowingGameMusicEra selected } && selected != _music.Era)
            {
                SaveVolume();
                SaveSettings(() => _store.SetMusicOptions(_projectId, era: selected));
            }
        };
        _volume.ValueChanged += (_, _) =>
        {
            if (_refreshing) return;
            _preview.Volume = Volume / 100d;
            RefreshVolumeLabel();
            _saveVolume.Stop();
            _saveVolume.Start();
        };
        _saveVolume.Tick += (_, _) => SaveVolume();
        _previewClock.Tick += (_, _) => UpdateTimeline();
        _preview.Changed += RefreshPreview;
        _preview.Failed += _ =>
        {
            ClearPreview();
            Status("PlaybackFailed");
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            StopPreview();
        };
        Unloaded += (_, _) =>
        {
            _work?.Cancel();
            StopPreview();
        };

        try { _music = _store.LoadMusic(_projectId); }
        catch (Exception error) when (IsMusicError(error))
        {
            _available = false;
            Trace.TraceWarning("Throwing game music load: {0}", error);
            _statusKey = "ReadFailed";
        }
        Configure(localize);
    }

    private int Volume => (int)_volume.Value;

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        AutomationProperties.SetName(this, localize("ThrowingGames.Audio.Music"));
        AutomationProperties.SetName(_seek, T("Seek"));
        _refreshing = true;
        _eraLabel.Text = T("Era");
        _era.Items.Clear();
        foreach (var era in Enum.GetValues<ThrowingGameMusicEra>())
            _era.Items.Add(new ComboBoxItem { Tag = era, Content = EraName(era), IsSelected = era == _music.Era });
        _refreshing = false;
        Label(_import, "Import");
        Label(_cancel, "Cancel");
        Label(_delete, "DeleteMarked");
        RefreshRows();
        Status(_statusKey);
    }

    internal void StopPreview()
    {
        ClearPreview();
        SaveVolume();
    }

    private void RefreshRows()
    {
        _marked.IntersectWith(_music.Tracks.Select(track => track.Id));
        AttachTimeline(null);
        _tracks.Children.Clear();
        _previewButtons.Clear();
        _previewRows.Clear();
        foreach (var track in _music.Tracks)
        {
            var title = Text(track.Title, heading: true);
            var suffix = "." + track.Id.ToString("N");
            AutomationProperties.SetAutomationId(title, Prefix + "Track" + suffix);
            var preview = Command("Listen", () => Preview(track.Id), suffix);
            _previewButtons.Add(track.Id, preview);
            var enabled = Toggle("InGame", track.Enabled, suffix, title, value =>
            {
                SaveVolume();
                SaveSettings(() => _store.EnableMusicTrack(_projectId, track.Id, value));
            });
            var marked = Toggle("Marked", _marked.Contains(track.Id), suffix, title, value =>
            {
                if (value) _marked.Add(track.Id);
                else _marked.Remove(track.Id);
                _delete.IsEnabled = !Busy && _marked.Count > 0;
            });
            var controls = new WrapPanel { Children = { preview, enabled, marked } };
            var row = new StackPanel { Children = { title, controls } };
            _previewRows.Add(track.Id, row);
            var card = new Border { Child = row, Padding = new(3, 7, 3, 5), BorderThickness = new(0, 1, 0, 0) };
            card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            _tracks.Children.Add(card);
        }
        RefreshControls();
        RefreshPreview();
    }

    private void RefreshControls()
    {
        _refreshing = true;
        _volume.Value = _music.Volume;
        _era.SelectedIndex = (int)_music.Era;
        _refreshing = false;
        RefreshVolumeLabel();
        _preview.Volume = Volume / 100d;
        Label(_generate, _music.Tracks.Any(track => track.Era == _music.Era) ? "Regenerate" : "Generate");
        _cancel.Visibility = Busy ? Visibility.Visible : Visibility.Collapsed;
        _import.IsEnabled = _generate.IsEnabled = _era.IsEnabled = _tracks.IsEnabled = _volume.IsEnabled = _available && !Busy;
        _delete.IsEnabled = _available && !Busy && _marked.Count > 0;
    }

    private void RefreshVolumeLabel() => _volumeLabel.Text = string.Format(CultureInfo.CurrentCulture, T("Volume"), Volume);

    private void RefreshPreview()
    {
        foreach (var (id, button) in _previewButtons)
            Label(button, id == _previewTrack && _preview.IsPlaying ? "PauseListening" : "Listen");
        var row = _previewTrack is { } active ? _previewRows.GetValueOrDefault(active) : null;
        AttachTimeline(row);
        if (row is not null && _preview.IsPlaying) _previewClock.Start();
        else _previewClock.Stop();
        UpdateTimeline();
    }

    private void AttachTimeline(StackPanel? row)
    {
        if (ReferenceEquals(_timelineRow, row)) return;
        _timelineRow?.Children.Remove(_previewTimeline);
        _timelineRow = row;
        row?.Children.Add(_previewTimeline);
    }

    private void UpdateTimeline()
    {
        var duration = _preview.Duration;
        _seek.IsEnabled = _preview.IsReady && duration > TimeSpan.Zero;
        if (_scrubbing) return;
        var position = _preview.Position;
        _updatingTimeline = true;
        _seek.Maximum = duration.TotalSeconds;
        _seek.Value = Math.Clamp(position.TotalSeconds, 0, _seek.Maximum);
        _updatingTimeline = false;
        ShowPreviewTime(position > duration ? duration : position);
    }

    private void ShowPreviewTime(TimeSpan position) => _previewTime.Text =
        FormatTime(position) + " / " + FormatTime(_preview.Duration);

    private static string FormatTime(TimeSpan value) => value.TotalHours >= 1
        ? $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}"
        : $"{value.Minutes}:{value.Seconds:00}";

    private void ClearPreview()
    {
        _scrubbing = false;
        _previewTrack = null;
        _preview.Open(null);
    }

    private void Preview(Guid trackId)
    {
        try
        {
            Status(null);
            if (_previewTrack != trackId)
            {
                var path = _store.GetMusicPath(_projectId, trackId);
                _scrubbing = false;
                _previewTrack = trackId;
                _preview.Open(path);
            }
            _preview.Toggle();
        }
        catch (Exception error) when (IsMusicError(error)) { Report("PlaybackFailed", error); }
    }

    private async Task ImportAsync()
    {
        if (Window.GetWindow(this) is not { } owner) return;
        var dialog = new OpenFileDialog { Title = T("Import"), Filter = T("FileFilter"), CheckFileExists = true };
        if (dialog.ShowDialog(owner) != true) return;
        await RunAsync("Importing", "ImportFailed", token =>
            Task.Run(() => ThrowingGameMusicWork.ImportAsync(_store, _projectId, dialog.FileName, token), token));
    }

    private async Task GenerateAsync()
    {
        if (Window.GetWindow(this) is not { } owner) return;
        var era = _music.Era;
        var baseName = EraName(era);
        var number = 1;
        while (_music.Tracks.Any(track => track.Title == FormatTitle(baseName, number))) number++;
        var title = FormatTitle(baseName, number);
        await RunAsync("Preparing", "GenerateFailed", async token =>
        {
            using var auxiliary = ApplicationBackgroundOperations.Current?.BeginAuxiliary(ref token, Prefix + "Busy");
            using var lease = await ModelStorageWorkGate.Current.EnterWorkAsync(token);
            using var audit = ComponentAudit.CaptureOperation();
            var models = ThrowingGameMusicModels.Resolve();
            if (!await models.PrepareAsync(false, new Progress<ManagedModelDownloadProgress>(), token))
            {
                var preparation = new VideoPreparationWindow(owner, _localize, T("ModelPreparation"), models.PrepareAsync, token);
                if (preparation.ShowDialog() != true) throw new OperationCanceledException();
            }
            var progress = new Progress<string>(key => { if (Busy && !token.IsCancellationRequested) Status(key); });
            return await ThrowingGameMusicWork.GenerateAsync(_store, _projectId, models, era, title, progress, token);
        });
    }

    private async Task DeleteAsync()
    {
        if (_marked.Count == 0 || Window.GetWindow(this) is not { } owner) return;
        var question = string.Format(CultureInfo.CurrentCulture, T("ConfirmDelete"), _marked.Count);
        if (MessageBox.Show(owner, question, T("DeleteMarked"), MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var ids = _marked.ToHashSet();
        await RunAsync("Deleting", "DeleteFailed", token =>
        {
            _updateGame(ids);
            return Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                return _store.DeleteMusicTracks(_projectId, ids);
            }, token);
        });
    }

    private async Task RunAsync(string working, string failed, Func<CancellationToken, Task<ThrowingGameMusic>> action)
    {
        if (!_available || Busy) return;
        StopPreview();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _work = cancel;
        BusyChanged?.Invoke();
        RefreshControls();
        Status(working);
        try
        {
            _music = await action(cancel.Token);
            Status(working == "Deleting" ? "Deleted" : "Added");
        }
        catch (OperationCanceledException) { Status("Interrupted"); }
        catch (Exception error) when (IsMusicError(error))
        {
            Report(failed, error);
            try { _music = _store.LoadMusic(_projectId); }
            catch (Exception readError) when (IsMusicError(readError)) { Trace.TraceWarning("Throwing game music reload: {0}", readError); }
        }
        finally
        {
            _work = null;
            RefreshRows();
            BusyChanged?.Invoke();
            _updateGame(null);
        }
    }

    private void SaveVolume()
    {
        _saveVolume.Stop();
        if (!Busy && _available && Volume != _music.Volume)
            SaveSettings(() => _store.SetMusicOptions(_projectId, volume: Volume));
    }

    private void SaveSettings(Func<ThrowingGameMusic> save)
    {
        try
        {
            _music = save();
            Status(null);
            RefreshControls();
            _updateGame(null);
        }
        catch (Exception error) when (IsMusicError(error))
        {
            Report("SaveFailed", error);
            RefreshRows();
        }
    }

    internal static bool IsMusicError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or JsonException or InvalidOperationException or ArgumentException or TimeoutException or HttpRequestException
        or AggregateException or KeyNotFoundException or NotSupportedException;

    private void Report(string key, Exception error)
    {
        Trace.TraceWarning("Throwing game music ({0}): {1}", key, error);
        Status(error.Message.StartsWith(Prefix, StringComparison.Ordinal) ? error.Message[Prefix.Length..] : key);
    }

    private void Status(string? key)
    {
        _statusKey = key;
        _status.Text = key is null ? "" : T(key);
        _status.Visibility = key is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private string T(string key) => _localize(Prefix + key);
    private string EraName(ThrowingGameMusicEra era) => T("Era." + era);
    private static string FormatTitle(string name, int number) => $"{name} · {number}";

    private Button Command(string key, Action clicked, string suffix = "")
    {
        var button = MusicWishUi.Button(T(key), Prefix + key + suffix, clicked);
        button.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
        return button;
    }

    private void Label(Button button, string key)
    {
        ((TextBlock)button.Content).Text = T(key);
        AutomationProperties.SetName(button, T(key));
    }

    private CheckBox Toggle(string key, bool active, string suffix, TextBlock title, Action<bool> changed)
    {
        var box = MusicWishUi.Check(T(key), active, changed);
        box.Margin = new(5, 0, 5, 0);
        AutomationProperties.SetName(box, title.Text + " · " + T(key));
        AutomationProperties.SetAutomationId(box, Prefix + key + suffix);
        return box;
    }

    private static TextBlock Text(string text = "", bool heading = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal };
        block.SetResourceReference(TextBlock.ForegroundProperty, heading ? "TextPrimaryBrush" : "TextSecondaryBrush");
        block.SetResourceReference(TextBlock.FontSizeProperty, "UiSmallFontSize");
        return block;
    }
}
