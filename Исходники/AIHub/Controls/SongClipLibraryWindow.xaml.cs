using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using AIHub.Services;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;

namespace AIHub.Controls;

internal sealed partial class SongClipLibraryWindow : Window
{
    private readonly SongClipStore _store;
    private readonly SongClipProjectArchive _archive;
    private readonly Func<string, string> _localize;
    private readonly Action<SongClipProject, bool> _sync;
    private readonly Func<string, bool> _beforeDelete;
    private readonly List<SongClipLibraryCard> _items = [];
    private readonly string _currentId;
    private CancellationTokenSource? _refresh;
    private CancellationTokenSource? _transfer;
    private bool _changing;
    private readonly bool _browseOnly;
    internal string? SelectedId { get; private set; }

    internal SongClipLibraryWindow(Window? owner, SongClipStore store, Func<string, string> localize, string currentId,
        string modelsRoot, int connections, Action<SongClipProject, bool> sync, Func<string, bool> beforeDelete, bool browseOnly = false)
    {
        _browseOnly = browseOnly;
        _store = store;
        _archive = new SongClipProjectArchive(store, modelsRoot, connections);
        _localize = localize;
        _currentId = currentId;
        _sync = sync;
        _beforeDelete = beforeDelete;
        InitializeComponent();
        PromptDialogUi.Configure(this, owner, L("Title"));
        Width = 990; Height = 720; MinHeight = 430; MinWidth = 740;
        MaxHeight = SystemParameters.WorkArea.Height;
        MaxWidth = SystemParameters.WorkArea.Width;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        ThemeTitle(this);
        Heading.Text = L(browseOnly ? "BrowseOnly" : "Title");
        Placeholder.Text = L("Search");
        AutomationProperties.SetName(Query, Placeholder.Text);
        ImportButton.Content = L("Import");
        OpenButton.Content = localize("SongClip.Open");
        OpenButton.IsEnabled = false;
        CancelButton.Content = localize("Common.Cancel");
        Fill(Scope, "Scope", ["All", "Pinned", "Hidden"]);
        Fill(StateFilter, "State", ["AllStates", .. Enum.GetNames<ClipLibraryStatus>()]);
        Fill(Sort, "Sort", ["Recent", "ByName", "BySize"]);
        Query.TextChanged += (_, _) => Filter();
        ImportButton.IsEnabled = !browseOnly;
        Cards.SelectionChanged += (_, _) => OpenButton.IsEnabled = !browseOnly && Cards.SelectedItem is SongClipLibraryCard && _transfer == null;
        var controller = ApplicationBackgroundOperations.Current;
        Loaded += async (_, _) =>
        {
            if (controller != null) controller.Changed += OperationsChanged;
            Query.Focus();
            await Reload(_currentId);
        };
        Closing += (_, e) =>
        {
            if (_transfer == null) return;
            e.Cancel = true;
            _transfer.Cancel();
        };
        Closed += (_, _) =>
        {
            if (controller != null) controller.Changed -= OperationsChanged;
            _refresh?.Cancel();
        };
    }

    private void OperationsChanged() => Dispatcher.InvokeAsync(async () =>
    {
        if (!IsVisible || _transfer != null) return;
        if (_items.Any(c => c.Entry.Status != SongClipLibraryEntry.Describe(c.Project,
                SongClipLibraryEntry.Operation(c.Project.Id)).Status))
            await Reload((Cards.SelectedItem as SongClipLibraryCard)?.Project.Id);
    });

    private static void ThemeTitle(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            if (window.Background is SolidColorBrush brush)
            {
                var c = brush.Color;
                WindowTitleBarThemeService.Apply(window, .2126 * c.R + .7152 * c.G + .0722 * c.B < 128);
            }
        };
    }

    private string L(string key) => _localize("SongClip.Library." + key);
    private string Size(long bytes) => SongClipLibraryCard.FormatSize(bytes, _localize);
    private void Fill(ComboBox box, string label, string[] choices)
    {
        PromptDialogUi.Label(box, L(label));
        box.ItemsSource = choices.Select(L).ToArray();
        box.SelectedIndex = 0;
        box.SelectionChanged += (_, _) => Filter();
    }

    private async Task Reload(string? select = null)
    {
        _refresh?.Cancel();
        using var refresh = new CancellationTokenSource();
        _refresh = refresh;
        var token = refresh.Token;
        Loading.Visibility = Visibility.Visible;
        Empty.Text = L("Loading");
        try
        {
            var library = await Task.Run(() => _store.ReadLibrary(token), token);
            token.ThrowIfCancellationRequested();
            _items.Clear();
            _items.AddRange(library.Projects.Select(p => new SongClipLibraryCard(
                SongClipLibraryEntry.Describe(p, SongClipLibraryEntry.Operation(p.Id)), _localize)
                { CanEdit = !_browseOnly, HasHistory = SongClipWriterJournal.Available(_store, p.Id) }));
            Filter(select);
            if (library.Unavailable > 0) Notice.Text = string.Format(L("Skipped"), library.Unavailable);
            var index = await Task.Run(() => _store.IndexLibrary(token), token);
            token.ThrowIfCancellationRequested();
            foreach (var card in _items.ToArray())
            {
                try
                {
                    var (footprint, version) = await Task.Run(() =>
                    {
                        var measure = _store.Measure(card.Project, index, token);
                        var legacy = card.Entry.Result is { GeneratedWith: null } result ?
                            SongClipLibraryMetadata.Version(_store, card.Project, result) : null;
                        return (measure, legacy);
                    }, token);
                    token.ThrowIfCancellationRequested();
                    card.Update(footprint, version);
                }
                catch (Exception ex) when (SongClipStore.LibraryReadError(ex)) { card.Update(null, null); }
            }
            Filter();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Failure(ex); }
        finally
        {
            if (_refresh == refresh)
            {
                _refresh = null;
                if (_transfer == null) Loading.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void Filter(string? id = null)
    {
        if (_changing) return;
        Placeholder.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var selected = id ?? (Cards.SelectedItem as SongClipLibraryCard)?.Project.Id;
        var filtered = _items.Where(c => c.Project.Hidden == (Scope.SelectedIndex == 2)
            && (Scope.SelectedIndex != 1 || c.Project.Pinned)
            && (StateFilter.SelectedIndex <= 0 || (int)c.Entry.Status == StateFilter.SelectedIndex - 1)
            && c.Name.Contains(Query.Text.Trim(), StringComparison.CurrentCultureIgnoreCase));
        var order = filtered.OrderByDescending(c => c.Project.Pinned);
        var visible = (Sort.SelectedIndex switch
        {
            1 => order.ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase),
            2 => order.ThenByDescending(c => c.Footprint?.Bytes),
            _ => order.ThenByDescending(c => c.Project.UpdatedUtc)
        }).ToArray();
        Cards.ItemsSource = visible;
        Cards.SelectedItem = visible.FirstOrDefault(c => c.Project.Id == selected) ?? visible.FirstOrDefault();
        if (id != null && Cards.SelectedItem != null) Cards.ScrollIntoView(Cards.SelectedItem);
        Totals.Text = string.Format(L("Totals"), visible.Length, Size(visible.Sum(x => x.Footprint?.Bytes ?? 0)))
            + (visible.Any(c => c.Footprint == null) ? " · " + L("Partial") : "");
        Empty.Text = L("Empty");
        Empty.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DoubleClickCard(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source) return;
        for (var item = source; item != null && item != Cards; item = VisualTreeHelper.GetParent(item))
        {
            if (item is Button) return;
            if (item is ListBoxItem) { OpenClick(sender, e); return; }
        }
    }

    private void OpenClick(object sender, RoutedEventArgs e)
    {
        if (_browseOnly || _transfer != null || Cards.SelectedItem is not SongClipLibraryCard card) return;
        if (card.Project.Hidden && !UpdateFlags(card, hidden: false)) return;
        SelectedId = card.Project.Id;
        DialogResult = true;
    }

    private void PinClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SongClipLibraryCard card }) UpdateFlags(card, pinned: !card.Project.Pinned);
    }

    private bool UpdateFlags(SongClipLibraryCard card, bool? pinned = null, bool? hidden = null)
    {
        if (_browseOnly || _transfer != null) return false;
        try
        {
            var saved = _store.SetLibraryFlags(card.Project.Id, pinned, hidden);
            card.Project.Pinned = saved.Pinned;
            card.Project.Hidden = saved.Hidden;
            _sync(saved, false);
            card.Refresh();
            Filter(card.Project.Id);
            Notice.Text = hidden == true ? L("HiddenHint") : "";
            return true;
        }
        catch (Exception ex) { Failure(ex); return false; }
    }
}
