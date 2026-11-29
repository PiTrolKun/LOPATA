using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using Binding = System.Windows.Data.Binding;
using Image = System.Windows.Controls.Image;
using ListBox = System.Windows.Controls.ListBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private readonly Dictionary<(string Folder, string Hash), BitmapSource> _historyThumbnails = new();

    private sealed class HistoryRow(
        string id, bool isVersion, string title, DateTimeOffset createdAt,
        ProfessionalImageProvenance? provenance, ProfessionalImageAsset asset,
        Func<string> path, Func<ProfessionalImageAsset, Func<string>, BitmapSource?> thumbnail)
    {
        public string Id { get; } = id;
        public bool IsVersion { get; } = isVersion;
        public string Title { get; } = title;
        public DateTimeOffset CreatedAt { get; } = createdAt;
        public string Subtitle { get; } = createdAt.LocalDateTime.ToString("g") +
            (provenance is null ? "" : " · " + ImageGenerationCatalog.DisplayName(provenance.ModelId));
        public string Name => Title + " · " + Subtitle;
        public string Prompt { get; } = provenance?.Parameters.GetValueOrDefault("originalPrompt", provenance.Prompt) ?? "";
        public BitmapSource? Thumbnail => thumbnail(asset, path);
        public BitmapSource? ReadPreview() => ReadHistoryBitmap(asset, path, 720);
    }

    private void OpenHistory()
    {
        if (!_history.IsEnabled || _project is not { } project) return;

        var rows = HistoryRows(project);
        var window = NewDialog("History", 870);
        window.Height = 620;
        var list = ListStyle(new ListBox { ItemsSource = rows }, double.PositiveInfinity, "HistoryItems");
        AutomationProperties.SetName(list, T("History"));
        ConfigureHistoryRows(list);

        var preview = new Image { Stretch = Stretch.Uniform, Margin = new(8) };
        AutomationProperties.SetAutomationId(preview, "ProfessionalImage.HistoryPreview");
        var heading = new TextBlock { FontWeight = FontWeights.SemiBold };
        var detail = new TextBlock { TextWrapping = TextWrapping.Wrap };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var details = Scroll(detail);
        details.MaxHeight = 86;
        var previewPanel = new DockPanel { Margin = new(12, 0, 0, 0) };
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(details, Dock.Bottom);
        previewPanel.Children.Add(heading);
        previewPanel.Children.Add(details);
        previewPanel.Children.Add(preview);

        var continueFromSelection = false;
        var open = ButtonFor("HistoryOpen", () => Choose(continueFrom: false));
        open.IsDefault = true;
        var resume = ButtonFor("HistoryContinue", () => Choose(continueFrom: true));
        var cancel = ButtonFor("Cancel", window.Close);
        cancel.IsCancel = true;
        var footer = Row(open, resume, cancel);
        footer.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        var root = new Grid { Margin = new(14) };
        root.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.ColumnDefinitions.Add(new() { Width = new(2, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new() { Width = new(3, GridUnitType.Star) });
        Add(root, list, 0, 0);
        Add(root, previewPanel, 0, 1);
        Add(root, footer, 1, 0, 2);
        window.Content = root;

        list.SelectionChanged += (_, _) =>
        {
            var row = list.SelectedItem as HistoryRow;
            open.IsEnabled = row is not null;
            resume.IsEnabled = row is not null && CanContinue(row);
            preview.Source = row?.ReadPreview();
            heading.Text = row?.Title ?? "";
            var note = row is { IsVersion: false } && !resume.IsEnabled ? T("SourceMismatch") : "";
            detail.Text = string.Join("\n", new[] { row?.Subtitle, row?.Prompt, note }.Where(text => !string.IsNullOrWhiteSpace(text)));
        };
        AttachListCommandMenu(list, "HistoryItems", open, resume);
        list.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton == System.Windows.Input.MouseButton.Left && e.OriginalSource is DependencyObject element &&
                ItemsControl.ContainerFromElement(list, element) is ListBoxItem)
                Choose(continueFrom: false);
        };
        var selectedId = _candidate?.Id ?? _viewVersion?.Id ?? project.CurrentVersionId;
        list.SelectedItem = rows.FirstOrDefault(row => row.Id == selectedId && row.IsVersion == (_candidate is null)) ?? rows[0];
        window.Loaded += (_, _) =>
        {
            list.ScrollIntoView(list.SelectedItem);
            list.Focus();
        };

        if (window.ShowDialog() != true || !_history.IsEnabled || !ReferenceEquals(_project, project) ||
            list.SelectedItem is not HistoryRow selected) return;

        OpenHistoryRow(project, selected);
        if (continueFromSelection)
        {
            if (selected.IsVersion) Branch();
            else Accept(partial: false, allowCommit: true);
        }

        bool CanContinue(HistoryRow row) => row.IsVersion
            ? row.Id != project.CurrentVersionId
            : CanCompose(project, project.Candidates.Single(candidate => candidate.Id == row.Id));

        void Choose(bool continueFrom)
        {
            if (list.SelectedItem is not HistoryRow row || (continueFrom && !CanContinue(row))) return;
            continueFromSelection = continueFrom;
            window.DialogResult = true;
        }
    }

    private HistoryRow[] HistoryRows(ProfessionalImageProject project)
    {
        var candidates = project.Candidates.Select((candidate, index) => new HistoryRow(
            candidate.Id, false, string.Format(T("VariantNumber"), index + 1), candidate.CreatedAt,
            candidate.Provenance, candidate.Asset, () => _store.GetAssetPath(project, candidate), ReadThumbnail));
        var versions = project.Versions.Select((version, index) =>
        {
            var title = string.Format(T("RevisionNumber"), index + 1);
            if (version.Id == project.CurrentVersionId) title += " · " + T("HistoryCurrentBase");
            return new HistoryRow(version.Id, true, title, version.CreatedAt,
                version.Provenance, version.Asset, () => _store.GetAssetPath(project, version), ReadThumbnail);
        });
        return candidates.Concat(versions).OrderByDescending(row => row.CreatedAt).ToArray();

        BitmapSource? ReadThumbnail(ProfessionalImageAsset asset, Func<string> path)
        {
            var key = (project.RootFolder, asset.Sha256);
            if (_historyThumbnails.TryGetValue(key, out var cached)) return cached;
            if (ReadHistoryBitmap(asset, path, 96) is not { } bitmap) return null;
            if (_historyThumbnails.Count >= 48) _historyThumbnails.Remove(_historyThumbnails.Keys.First());
            _historyThumbnails.Add(key, bitmap);
            return bitmap;
        }
    }

    private void OpenHistoryRow(ProfessionalImageProject project, HistoryRow row)
    {
        RememberBasisSelection();
        if (row.IsVersion)
        {
            if (_candidate is null && (_viewVersion?.Id ?? project.CurrentVersionId) == row.Id) return;
            _viewVersion = row.Id == project.CurrentVersionId ? null : project.Versions.Single(version => version.Id == row.Id);
            _candidate = null;
        }
        else
        {
            if (_candidate?.Id == row.Id) return;
            _candidate = project.Candidates.Single(candidate => candidate.Id == row.Id);
            _viewVersion = null;
        }
        ClearSelection();
        _changes.IsChecked = false;
        RefreshCanvas();
        UpdateCommands();
    }

    private void ConfigureHistoryRows(ListBox list)
    {
        var thumbnail = new FrameworkElementFactory(typeof(Image));
        thumbnail.SetBinding(Image.SourceProperty, new Binding(nameof(HistoryRow.Thumbnail)));
        thumbnail.SetValue(WidthProperty, 46d);
        thumbnail.SetValue(HeightProperty, 40d);
        thumbnail.SetValue(MarginProperty, new Thickness(0, 0, 8, 0));
        thumbnail.SetValue(Image.StretchProperty, Stretch.Uniform);
        thumbnail.SetValue(DockPanel.DockProperty, Dock.Left);

        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty, new Binding(nameof(HistoryRow.Title)));
        title.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        var model = new FrameworkElementFactory(typeof(TextBlock));
        model.SetBinding(TextBlock.TextProperty, new Binding(nameof(HistoryRow.Subtitle)));
        model.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        model.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var text = new FrameworkElementFactory(typeof(StackPanel));
        text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        text.AppendChild(title);
        text.AppendChild(model);
        var row = new FrameworkElementFactory(typeof(DockPanel));
        row.SetBinding(ToolTipProperty, new Binding(nameof(HistoryRow.Name)));
        row.AppendChild(thumbnail);
        row.AppendChild(text);
        list.ItemTemplate = new DataTemplate { VisualTree = row };

        var itemStyle = new Style(typeof(ListBoxItem), (Style)FindResource("SettingsListBoxItemStyle"));
        itemStyle.Setters.Add(new Setter(AutomationProperties.NameProperty, new Binding(nameof(HistoryRow.Name))));
        list.ItemContainerStyle = itemStyle;
    }

    private static BitmapSource? ReadHistoryBitmap(ProfessionalImageAsset asset, Func<string> path, int maximumSide)
    {
        try
        {
            using var stream = File.OpenRead(path());
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            if (asset.Width >= asset.Height)
                bitmap.DecodePixelWidth = Math.Min(asset.Width, maximumSide);
            else
                bitmap.DecodePixelHeight = Math.Min(asset.Height, maximumSide);
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or NotSupportedException or FileFormatException)
        {
            // Keep the entry selectable so opening it can report the original asset error.
            return null;
        }
    }

    private static int VariantNumber(ProfessionalImageProject project, ProfessionalImageCandidate candidate)
    {
        for (var i = 0; i < project.Candidates.Count; i++)
        {
            if (project.Candidates[i].Id == candidate.Id) return i + 1;
        }
        return 0;
    }
}
