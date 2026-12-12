using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.MaterialLinks;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Clipboard = System.Windows.Clipboard;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace AIHub.Controls.MaterialLinks;

internal sealed partial class MaterialLinksWindow
{
    private readonly TextBlock _problem = PublisherUi.Text("");
    private Button? _previewTextButton;

    private UIElement BuildLayout()
    {
        var root = new DockPanel { Margin = new(18) };
        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        header.Children.Add(PublisherUi.Text(T("Links")));
        var entry = new DockPanel();
        var inspect = ActionButton("Inspect", AddLinks);
        DockPanel.SetDock(inspect, Dock.Right);
        entry.Children.Add(inspect);
        entry.Children.Add(_links);
        header.Children.Add(entry);
        var folder = new DockPanel();
        var browse = ActionButton("Browse", ChooseFolder);
        DockPanel.SetDock(browse, Dock.Right);
        folder.Children.Add(browse);
        _folder.Margin = new(0, 4, 0, 4);
        folder.Children.Add(_folder);
        header.Children.Add(folder);

        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var feedback = PublisherUi.Buttons();
        feedback.Children.Add(ActionButton("Vk", () => PublisherUi.OpenLink("https://vk.ru/topic-242163015_67675517?offset=0")));
        feedback.Children.Add(ActionButton("Telegram", () => PublisherUi.OpenLink(CommunityLinks.Telegram)));
        feedback.Children.Add(ActionButton("GitHub", () => PublisherUi.OpenLink("https://github.com/PiTrolKun/LOPATA/issues")));
        _report = ActionButton("Report", CopyReport);
        feedback.Children.Add(_report);
        footer.Children.Add(feedback);
        footer.Children.Add(_status);

        var body = new Grid { Margin = new(0, 8, 0, 0) };
        body.ColumnDefinitions.Add(new() { Width = new(186) });
        body.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star), MinWidth = 250 });
        body.ColumnDefinitions.Add(new() { Width = new(4) });
        body.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star), MinWidth = 315 });
        root.Children.Add(body);
        var left = new StackPanel { Margin = new(0, 0, 12, 0) };
        body.Children.Add(left);
        left.Children.Add(PublisherUi.Text(T("Queue")));
        AutomationProperties.SetAutomationId(_filter, "MaterialLinks.Filter");
        _filter.ItemsSource = new[] { T("All"), T("Active"), T("Done"), T("Errors") };
        _filter.SelectedIndex = 0;
        left.Children.Add(_filter);
        left.Children.Add(PublisherUi.Text(T("Site")));
        AutomationProperties.SetAutomationId(_site, "MaterialLinks.Site");
        left.Children.Add(_site);
        left.Children.Add(PublisherUi.Text(T("Limit")));
        _limit.HorizontalAlignment = HorizontalAlignment.Left;
        left.Children.Add(_limit);
        left.Children.Add(ActionButton("Apply", SaveLimit));
        left.Children.Add(ActionButton("Clear", () => { _queue.ClearFinished(false); Refresh(); }));
        left.Children.Add(ActionButton("ClearInactive", () => { _queue.ClearFinished(true); Refresh(); }));

        var middle = new DockPanel { Margin = new(0, 0, 8, 0) };
        Grid.SetColumn(middle, 1);
        body.Children.Add(middle);
        var actions = PublisherUi.Buttons();
        DockPanel.SetDock(actions, Dock.Bottom);
        middle.Children.Add(actions);
        _pause = ActionButton("Pause", () => { if (_selected is Guid id) _queue.Stop(id, true); Refresh(); });
        _retry = ActionButton("Retry", () => { if (_selected is Guid id) _queue.Retry(id); Refresh(); });
        _cancel = ActionButton("Cancel", () => { if (_selected is Guid id) _queue.Stop(id, false); Refresh(); });
        _batch = ActionButton("Batch", () =>
        {
            _status.Text = string.Format(T("BatchQueued"), _queue.EnqueueReady(_folder.Text));
            Refresh();
        });
        actions.Children.Add(_pause);
        actions.Children.Add(_retry);
        actions.Children.Add(_cancel);
        actions.Children.Add(_batch);
        DockPanel.SetDock(_progressBar, Dock.Bottom);
        _progressBar.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "LineBrush");
        _progressBar.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "AccentBrush");
        middle.Children.Add(_progressBar);
        AutomationProperties.SetAutomationId(_queueList, "MaterialLinks.Queue");
        _queueList.SetResourceReference(StyleProperty, "SettingsListBoxStyle");
        middle.Children.Add(_queueList);
        var splitter = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
        splitter.SetResourceReference(BackgroundProperty, "LineBrush");
        Grid.SetColumn(splitter, 2);
        body.Children.Add(splitter);

        var detailScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new(10, 0, 0, 0) };
        Grid.SetColumn(detailScroll, 3);
        body.Children.Add(detailScroll);
        var details = new StackPanel { Margin = new(0, 0, 12, 0) };
        detailScroll.Content = details;
        details.Children.Add(_title);
        details.Children.Add(CreatePreview());
        var previewActions = PublisherUi.Buttons();
        previewActions.Children.Add(ActionButton("PreviewVideo", () => ShowRemoteMedia(MaterialKind.Video)));
        previewActions.Children.Add(ActionButton("PreviewAudio", () => ShowRemoteMedia(MaterialKind.Audio)));
        _previewTextButton = ActionButton("PreviewText", ShowAvailableText);
        _previewTextButton.IsEnabled = false;
        previewActions.Children.Add(_previewTextButton);
        previewActions.Children.Add(ActionButton("PlayPause", TogglePreview));
        details.Children.Add(previewActions);
        var materialGrid = new Grid { Margin = new(0, 8, 0, 4) };
        materialGrid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        materialGrid.ColumnDefinitions.Add(new());
        AddMaterialRow(MaterialKind.Video, _video);
        AddMaterialRow(MaterialKind.Audio, _audio);
        AddMaterialRow(MaterialKind.Subtitles, _language);
        AddMaterialRow(MaterialKind.Text);
        AddMaterialRow(MaterialKind.Cover);
        AddMaterialRow(MaterialKind.Metadata);
        details.Children.Add(materialGrid);
        _start = ActionButton("Download", StartDownload);
        _start.HorizontalAlignment = HorizontalAlignment.Left;
        details.Children.Add(_start);
        details.Children.Add(_problem);
        details.Children.Add(PublisherUi.Text(T("Files")));
        AutomationProperties.SetAutomationId(_files, "MaterialLinks.Files");
        details.Children.Add(_files);
        var fileActions = PublisherUi.Buttons();
        _open = ActionButton("OpenFile", () => WithOutput(file => PublisherUi.OpenLink(file.Path)));
        _send = ActionButton("Editor", () => WithOutput(file => _ = SendToEditorAsync(file.Path)));
        fileActions.Children.Add(_open);
        fileActions.Children.Add(ActionButton("OpenFolder", () => { var path = Current?.Folder ?? _folder.Text; if (Directory.Exists(path)) PublisherUi.OpenLink(path); }));
        fileActions.Children.Add(_send);
        details.Children.Add(fileActions);
        return root;

        void AddMaterialRow(MaterialKind kind, FrameworkElement? select = null)
        {
            var row = materialGrid.RowDefinitions.Count;
            materialGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var check = new CheckBox { Content = T("Kind." + kind), IsEnabled = false, Margin = new(0, 4, 10, 4), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(check, "MaterialLinks.Kind." + kind);
            _materials.Add(kind, check);
            Grid.SetRow(check, row);
            materialGrid.Children.Add(check);
            if (select is null) return;
            AutomationProperties.SetAutomationId(select, "MaterialLinks.Options." + kind);
            select.Margin = new(0, 2, 0, 2);
            Grid.SetRow(select, row);
            Grid.SetColumn(select, 1);
            materialGrid.Children.Add(select);
        }
    }

    private void CopyReport()
    {
        if (Current is not { Problem: { } problem } job) return;
        var tool = job.Site == MaterialLinkVkWall.SiteName && job.AttachmentUrl is null ? MaterialLinkVkWall.SiteName
            : job.Info?.Provider == MaterialLinkCobalt.Name || problem.Detail.Contains(MaterialLinkCobalt.Name, StringComparison.Ordinal)
            ? $"yt-dlp {MaterialLinkRuntime.YtDlpVersion} / Cobalt {MaterialLinkCobalt.Revision[..12]}" : $"yt-dlp {MaterialLinkRuntime.YtDlpVersion}";
        Clipboard.SetText($"LOPATA {ApplicationBuildVersion.Value}\n{job.Site} · {T("Stage." + problem.Stage)}\n"
            + $"{tool}\n{T("Error." + problem.Code)}\n{problem.Detail}");
        _status.Text = T("ReportCopied");
    }

    private void ShowAvailableText()
    {
        if (Current?.Info?.PostText is not { } text) { _ = ShowRemoteTextAsync(); return; }
        ResetPreview();
        _cover.Visibility = Visibility.Collapsed;
        _previewText.Text = text;
        _previewText.Visibility = Visibility.Visible;
    }

    private void WithOutput(Action<MaterialOutput> action)
    {
        if ((_files.SelectedItem as Option<MaterialOutput>)?.Value is { } file && File.Exists(file.Path)) action(file);
    }

    private async Task SendToEditorAsync(string path)
    {
        try { await _openEditor(path); }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        { _status.Text = T("Error.Failure"); }
    }
}
