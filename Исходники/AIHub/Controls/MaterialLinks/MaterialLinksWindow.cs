using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using AIHub.Services.MaterialLinks;
using Microsoft.Win32;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using ProgressBar = System.Windows.Controls.ProgressBar;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls.MaterialLinks;

internal sealed partial class MaterialLinksWindow : Window
{
    private readonly Func<string, string> _localize;
    private readonly MaterialLinkQueue _queue;
    private readonly Func<string, Task> _openEditor;
    private readonly ObservableCollection<QueueRow> _rows = [];
    private readonly ListBox _queueList = new() { DisplayMemberPath = nameof(QueueRow.Label) };
    private readonly ComboBox _filter = new() { SelectedIndex = 0 };
    private readonly ComboBox _site = new() { MinWidth = 155, IsTextSearchEnabled = true };
    private readonly ComboBox _video = new() { DisplayMemberPath = nameof(Option<MaterialFormat>.Label) };
    private readonly ComboBox _audio = new() { DisplayMemberPath = nameof(Option<MaterialFormat>.Label) };
    private readonly ComboBox _language = new() { DisplayMemberPath = nameof(Option<MaterialCaption>.Label) };
    private readonly ComboBox _files = new() { DisplayMemberPath = nameof(Option<MaterialOutput>.Label) };
    private readonly Dictionary<MaterialKind, CheckBox> _materials = [];
    private readonly TextBlock _title = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _status = PublisherUi.Text("");
    private readonly ProgressBar _progressBar = new() { Maximum = 1, Height = 6, Margin = new(0, 4, 0, 4), Visibility = Visibility.Collapsed };
    private readonly TextBox _limit;
    private readonly TextBox _links;
    private readonly TextBox _folder;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private Button? _start, _batch, _pause, _retry, _cancel, _report, _open, _send;
    private Guid? _selected;
    private Guid? _displayedJob;
    private MaterialInfo? _info;
    private MaterialOutput[]? _outputs;
    private MaterialJob? Current => _selected is Guid id ? _queue.Snapshot().Jobs.FirstOrDefault(job => job.Id == id) : null;

    internal MaterialLinksWindow(Window owner, Func<string, string> localize, MaterialLinkQueue queue, Func<string, Task> openEditor)
    {
        _localize = localize;
        _queue = queue;
        _openEditor = openEditor;
        PublisherUi.Prepare(this, owner, T("Title"), 1330, 855);
        MinWidth = Math.Min(865, Width);
        MinHeight = Math.Min(560, Height);
        ShowInTaskbar = true;
        _links = PublisherUi.Input("MaterialLinks.Urls", T("Links"));
        _links.AcceptsReturn = true;
        _links.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _links.MinHeight = 59;
        _links.MaxHeight = 95;
        _folder = PublisherUi.Input("MaterialLinks.Folder", T("Folder"), queue.Snapshot().Folder);
        _folder.IsReadOnly = true;
        _limit = PublisherUi.Input("MaterialLinks.Limit", T("Limit"), "2");
        _limit.Width = 58;
        Content = BuildLayout();
        _queueList.ItemsSource = _rows;
        _queueList.SelectionChanged += (_, _) => Select((_queueList.SelectedItem as QueueRow)?.Id);
        _filter.SelectionChanged += (_, _) => Refresh();
        _site.SelectionChanged += (_, _) => { if (_site.SelectedItem is string site) _limit.Text = _queue.SiteLimit(site).ToString(CultureInfo.InvariantCulture); };
        _files.SelectionChanged += (_, _) => PreviewLocal((_files.SelectedItem as Option<MaterialOutput>)?.Value);
        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { Refresh(); _timer.Start(); };
        Closed += (_, _) => { _timer.Stop(); ResetPreview(); };
    }

    private string T(string key) => _localize("MaterialLinks." + key);

    private Button ActionButton(string key, Action action) => PublisherUi.Button(T(key), "MaterialLinks." + key, () => Guard(action));

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            _status.Text = exception is MaterialLinkException problem ? T("Error." + problem.Code) : T("Error.Failure");
        }
    }

    private void AddLinks()
    {
        var jobs = _queue.Inspect(_links.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        _links.Clear();
        _filter.SelectedIndex = 0;
        _selected = jobs[0].Id;
        Refresh();
    }

    private void SaveLimit()
    {
        if (_site.SelectedItem is not string site || !int.TryParse(_limit.Text, CultureInfo.InvariantCulture, out var value))
            throw new MaterialLinkException("InvalidLimit", "Invalid number of simultaneous downloads.");
        _queue.UpdateSettings(_folder.Text, site, value);
        _status.Text = T("SettingsSaved");
    }

    private void ChooseFolder()
    {
        var dialog = new OpenFolderDialog { Title = T("Folder"), InitialDirectory = _folder.Text };
        if (dialog.ShowDialog(this) != true) return;
        var site = _site.SelectedItem as string ?? "YouTube";
        _queue.UpdateSettings(dialog.FolderName, site, _queue.SiteLimit(site));
        _folder.Text = dialog.FolderName;
    }

    private void StartDownload()
    {
        if (Current is not { } job) return;
        var choices = _materials.Where(pair => pair.Value.IsEnabled && pair.Value.IsChecked == true).Select(pair => pair.Key switch
        {
            MaterialKind.Video => new MaterialChoice(pair.Key, (_video.SelectedItem as Option<MaterialFormat>)?.Value?.Id),
            MaterialKind.Audio => new MaterialChoice(pair.Key, (_audio.SelectedItem as Option<MaterialFormat>)?.Value?.Id),
            MaterialKind.Subtitles or MaterialKind.Text => new MaterialChoice(pair.Key,
                Language: (_language.SelectedItem as Option<MaterialCaption>)?.Value?.Language,
                Automatic: (_language.SelectedItem as Option<MaterialCaption>)?.Value?.Automatic == true),
            _ => new MaterialChoice(pair.Key)
        }).ToArray();
        _queue.Enqueue(job.Id, choices, _folder.Text);
        Refresh();
    }

    private void Select(Guid? id)
    {
        if (_refreshing) return;
        _selected = id;
        if (Current is { } job) _site.SelectedItem = job.Site;
        Refresh();
    }

    private bool _refreshing;
    private void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var data = _queue.Snapshot();
            _batch!.IsEnabled = data.Jobs.Any(job => job.State == MaterialState.Ready && job.Info is { } info
                && (info.Video.Length > 0 || info.Audio.Length > 0));
            var sites = new[] { "VK Видео", MaterialLinkVkWall.SiteName, "YouTube", "Rutube", "Одноклассники", "TikTok", "SoundCloud", "Twitch", "Vimeo", "Bilibili" }
                .Concat(data.Jobs.Select(job => job.Site)).Concat(data.Limits.Keys).Distinct().ToArray();
            if (_site.ItemsSource is not string[] values || !values.SequenceEqual(sites))
            {
                var previous = _site.SelectedItem as string;
                _site.ItemsSource = sites;
                _site.SelectedItem = previous ?? sites[0];
            }
            var visible = data.Jobs.Where(Visible).Select(job => new QueueRow(job.Id, Label(job))).ToArray();
            if (!_rows.SequenceEqual(visible))
            {
                for (var index = 0; index < visible.Length; index++)
                {
                    if (index >= _rows.Count) _rows.Add(visible[index]);
                    else if (_rows[index] != visible[index]) _rows[index] = visible[index];
                }
                while (_rows.Count > visible.Length) _rows.RemoveAt(_rows.Count - 1);
            }
            var selected = _rows.FirstOrDefault(row => row.Id == _selected) ?? _rows.FirstOrDefault();
            _selected = selected?.Id;
            _queueList.SelectedItem = selected;
            var job = Current;
            RenderJob(job);
        }
        finally { _refreshing = false; }
    }

    private bool Visible(MaterialJob job) => _filter.SelectedIndex switch
    {
        1 => job.State is MaterialState.Waiting or MaterialState.Downloading or MaterialState.Inspecting or MaterialState.Paused or MaterialState.WaitingForConsent,
        2 => job.State == MaterialState.Completed,
        3 => job.State == MaterialState.Failed,
        _ => true
    };

    private string Label(MaterialJob job)
    {
        var name = job.Info?.Title ?? job.Url;
        var status = T("State." + job.State);
        var kinds = string.Join(", ", job.Choices.Select(choice => T("Kind." + choice.Kind) + (choice.Format is null ? "" : " " + choice.Format)));
        var progress = job.Progress is double value ? " · " + value.ToString("P0", CultureInfo.CurrentCulture) : "";
        if (job.Speed is double speed) progress += " · " + (speed / 1024d).ToString("N0", CultureInfo.CurrentCulture) + " " + T("SpeedUnit");
        if (job.Eta is >= 0 and < 86400) progress += " · " + TimeSpan.FromSeconds(job.Eta.Value).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
        return $"{name}\n{job.Site} · {status}{progress}" + (kinds.Length == 0 ? "" : " · " + kinds);
    }

    private void RenderJob(MaterialJob? job)
    {
        _title.Text = job?.Info?.Title ?? job?.Url ?? T("Empty");
        var live = job?.State is MaterialState.Inspecting or MaterialState.Downloading or MaterialState.Waiting or MaterialState.WaitingForConsent;
        _start!.IsEnabled = job?.Info is not null && !live;
        _pause!.IsEnabled = _cancel!.IsEnabled = live;
        _retry!.IsEnabled = job?.State is MaterialState.Failed or MaterialState.Paused or MaterialState.Canceled;
        _report!.IsEnabled = job?.Problem is not null;
        _progressBar.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        _progressBar.IsIndeterminate = live && job?.Progress is null;
        _progressBar.Value = job?.Progress ?? (job?.State == MaterialState.Completed ? 1 : 0);
        if (_displayedJob != job?.Id || !ReferenceEquals(_info, job?.Info))
        {
            _displayedJob = job?.Id;
            RenderOptions(job?.Info, job?.Choices ?? []);
        }
        if (!ReferenceEquals(_outputs, job?.Outputs))
        {
            _outputs = job?.Outputs;
            var was = (_files.SelectedItem as Option<MaterialOutput>)?.Value?.Path;
            var options = (job?.Outputs ?? []).Select(item => new Option<MaterialOutput>(T("Kind." + item.Choice.Kind) + " · " + Path.GetFileName(item.Path), item)).ToArray();
            _files.ItemsSource = options;
            _files.SelectedItem = options.FirstOrDefault(option => option.Value?.Path == was) ?? options.FirstOrDefault();
        }
        var file = (_files.SelectedItem as Option<MaterialOutput>)?.Value;
        _open!.IsEnabled = file is not null && File.Exists(file.Path);
        _send!.IsEnabled = _open.IsEnabled && file?.Choice.Kind is MaterialKind.Video or MaterialKind.Audio;
        _problem.Text = job?.Problem is { } error ? T("Error." + error.Code) + "\n" + error.Detail : "";
    }

    private void RenderOptions(MaterialInfo? info, MaterialChoice[] choices)
    {
        _info = info;
        _previewTextButton!.Content = PublisherUi.Text(info?.PostText is not null ? T("PreviewPost") : T("PreviewText"));
        _previewTextButton.IsEnabled = info is not null && (info.PostText is not null || info.Captions.Length > 0);
        ResetPreview();
        ShowCover(info?.Cover);
        _video.ItemsSource = Options(info?.Video ?? []);
        _audio.ItemsSource = Options(info?.Audio ?? []);
        _language.ItemsSource = (info?.Captions ?? []).Select(track => new Option<MaterialCaption>(
            $"{track.Name ?? track.Language} ({track.Language})" + (track.Automatic ? " · " + T("Automatic") : ""), track)).ToArray();
        _video.SelectedIndex = _audio.SelectedIndex = _language.SelectedIndex = 0;
        foreach (var (kind, check) in _materials)
        {
            check.IsEnabled = info is not null && (kind switch
            {
                MaterialKind.Video => info.Video.Length > 0, MaterialKind.Audio => info.Audio.Length > 0,
                MaterialKind.Subtitles => info.Captions.Length > 0,
                MaterialKind.Text => info.CanSaveText,
                MaterialKind.Cover => info.Cover is not null, _ => true
            });
            check.IsChecked = check.IsEnabled && (choices.Length != 0 ? choices.Any(choice => choice.Kind == kind)
                : kind == MaterialKind.Video || kind == MaterialKind.Audio && info!.Video.Length == 0);
        }
        RestoreFormat(_video, MaterialKind.Video);
        RestoreFormat(_audio, MaterialKind.Audio);
        if (choices.FirstOrDefault(choice => choice.Kind is MaterialKind.Text or MaterialKind.Subtitles) is { Language: { } language } captions)
            _language.SelectedItem = _language.Items.OfType<Option<MaterialCaption>>().FirstOrDefault(option =>
                option.Value?.Language == language && option.Value.Automatic == captions.Automatic) ?? _language.SelectedItem;
        _video.IsEnabled = info?.Video.Length > 0;
        _audio.IsEnabled = info?.Audio.Length > 0;
        _language.IsEnabled = info?.Captions.Length > 0;

        void RestoreFormat(ComboBox selector, MaterialKind kind)
        {
            if (choices.FirstOrDefault(choice => choice.Kind == kind)?.Format is { } id)
                selector.SelectedItem = selector.Items.OfType<Option<MaterialFormat>>().FirstOrDefault(option => option.Value?.Id == id)
                    ?? selector.SelectedItem;
        }
    }

    private Option<MaterialFormat>[] Options(MaterialFormat[] formats) => formats.Length == 0 ? []
        : [new(T("Maximum") + " · " + FormatLabel(formats[0]), null), .. formats.Select(format => new Option<MaterialFormat>(FormatLabel(format), format))];

    private string FormatLabel(MaterialFormat format)
    {
        var tags = new List<string> { format.Extension.ToUpperInvariant() };
        if (format.Height is int height) tags.Add(format.Width is int width ? $"{width}×{height}" : $"{height}p");
        if (format.HasVideo && format.Fps is double fps) tags.Add($"{fps:0.#} fps");
        if (!format.HasVideo && format.AudioKbps is double kbps) tags.Add($"{kbps:0} " + T("BitrateUnit"));
        if (format.Language is { } language) tags.Add(language);
        if (format.Bytes is long bytes) tags.Add((format.Approximate ? "≈" : "") + $"{bytes / (1024d * 1024):0.#} " + T("Mb"));
        tags.Add(format.Id);
        return string.Join(" · ", tags);
    }

    private sealed record QueueRow(Guid Id, string Label);
    private sealed record Option<T>(string Label, T? Value) where T : class;
}
