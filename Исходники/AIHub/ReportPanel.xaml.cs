using AIHub.Services.Reports;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using Media = System.Windows.Media;

namespace AIHub;

internal sealed partial class ReportPanel : System.Windows.Controls.UserControl
{
    private readonly bool _inline;
    private ReportChoice? _applied;
    internal bool Busy => _busy;
    internal event Action? Accepted;
    internal event Action<bool>? ExpandRequested;
    private enum Page { Introduction, Options, Preview, History, Inactive }
    private readonly Func<string, string> _text;
    private readonly Action<ReportActivity, string> _simulate;
    private ReportCenter? _center;
    private Page _page;
    private ReportFlags _selection;
    private string _alias = "";
    private DirectoryInfo? _temporary;
    private bool _busy, _closed;
    internal bool IsDemo => _temporary != null;

    internal ReportPanel(Func<string, string> text, ReportCenter? center, Action<ReportActivity, string> simulate,
        bool inline, bool introduction = false)
    {
        InitializeComponent();
        _text = text;
        _inline = inline;
        _simulate = simulate;
        _center = center;
        if (_inline)
        {
            // Diagnostics already owns the scroll viewer. Keep one wheel and keyboard scroll target.
            Scroll.Content = null;
            LayoutRoot.Children.Remove(Scroll);
            LayoutRoot.Children.Add(Body);
            Body.Margin = new Thickness(0);
            Heading.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        }
        if (_center != null) _center.Changed += Changed;
        _page = center == null ? Page.Inactive : introduction ? Page.Introduction : Page.Options;
        ReadChoice();
        RefreshLanguage();
        if (_inline && center == null) StartDemo();
    }

    private void ReadChoice()
    {
        _applied = _center?.Choice;
        _selection = _applied?.Flags ?? ReportFlags.None;
        _alias = _applied?.Alias ?? "";
    }

    internal void RefreshLanguage()
    {
        AutomationProperties.SetName(this, T("Title"));
        ShowPage(_page);
    }
    private string T(string suffix, params object[] values)
    {
        var label = _text("Reports." + suffix);
        return values.Length == 0 ? label : string.Format(label, values);
    }

    private void Changed()
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.InvokeAsync(() =>
            {
                if (_closed) return;
                // A decision from the other view supersedes any stale permissions in this form.
                if (!_busy && _center?.Choice != _applied)
                {
                    ReadChoice();
                    ShowPage(_page == Page.Introduction ? Page.Options : _page);
                    return;
                }
                PresentActivity();
                if (!_busy && _page is Page.Preview or Page.History)
                    RefreshPackets();
            });
    }

    private void PresentActivity()
    {
        if (_center == null)
        {
            ActivityLabel.Text = T("UnavailableBuild");
            return;
        }
        var state = _center.Activity;
        var current = state is ReportActivity.Idle or ReportActivity.Disabled
            ? !_center.Choice.Decided ? T("Undecided")
            : _center.Choice.Flags == ReportFlags.None ? T("OptedOut")
            : T("State." + state) : T("State." + state);
        ActivityLabel.Text = IsDemo ? T("Simulation") + " · " + current : current;
        if (IsDemo) _simulate(state, T("Title") + " · " + ActivityLabel.Text);
    }

    private void StartDemo()
    {
        if (_center != null || _temporary != null) return;
        try
        {
            _temporary = Directory.CreateTempSubdirectory("Lopata-report-demo-");
            _center = ReportCenter.CreateDemo(_temporary.FullName);
            _center.Changed += Changed;
            ReadChoice();
            ShowPage(_inline ? Page.Options : Page.Introduction);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            RemoveDemo();
            Alert(T("Failed"), true);
        }
    }

    internal void EndSession()
    {
        _closed = true;
        if (_center != null) _center.Changed -= Changed;
        if (IsDemo)
        {
            _center?.Dispose();
            RemoveDemo();
        }
    }

    private void RemoveDemo()
    {
        if (_temporary == null) return;
        try { _temporary.Delete(recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine("Reports demo cleanup: " + error.GetType().Name);
        }
        _temporary = null;
    }

    private void ShowPage(Page page)
    {
        if (!_inline && page != _page && _page is Page.Inactive or Page.Introduction)
            ExpandRequested?.Invoke(page == Page.Introduction);
        _page = page;
        PresentActivity();
        Heading.Text = T(page == Page.Introduction ? "Question" : "Title");
        Body.Children.Clear();
        Actions.Children.Clear();
        Navigation.Children.Clear();
        Alert("");
        if (page == Page.Inactive)
        {
            Body.Children.Add(Label(T("Purpose")));
            Body.Children.Add(Label(T("DemoHelp"), 16));
            Actions.Children.Add(ActionButton("Demo", StartDemo, true));
        }
        else if (page == Page.Introduction)
        {
            Introduction();
        }
        else
        {
            foreach (var target in new[] { Page.Options, Page.Preview, Page.History })
                Navigation.Children.Add(ActionButton(target.ToString(), () => ShowPage(target), target == page));
            if (page == Page.Options) Options();
            else DetailPage();
        }
        if (!_inline) Scroll.ScrollToTop();
    }

    private static TextBlock Label(string text, double size = 14, bool muted = false, bool bold = false)
    {
        var block = new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size, Margin = new(0, 0, 0, 6),
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, muted ? "TextSecondaryBrush" : "TextPrimaryBrush");
        return block;
    }

    private static Border Card(UIElement content)
    {
        var card = new Border
        {
            CornerRadius = new(8), BorderThickness = new(1), Padding = new(13, 10, 13, 6),
            Margin = new(0, 2, 0, 6), Child = content
        };
        card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        return card;
    }

    private Button ActionButton(string key, Action action, bool primary = false)
    {
        var button = new Button { Content = T(key) };
        AutomationProperties.SetAutomationId(button, "Reports." + key);
        button.Click += (_, _) => action();
        if (primary)
        {
            button.Background = new Media.SolidColorBrush(Media.Color.FromRgb(32, 90, 206));
            button.BorderBrush = button.Background;
            button.Foreground = Media.Brushes.White;
        }
        return button;
    }

    private void Alert(string text, bool error = false)
    {
        Notice.SetResourceReference(TextBlock.ForegroundProperty, error ? "FirstLaunchDownloadAllBrush" : "TextPrimaryBrush");
        Notice.Text = text;
        Notice.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy || _closed) return;
        _busy = true;
        Body.IsEnabled = Actions.IsEnabled = Navigation.IsEnabled = false;
        Alert(T("Working"));
        try { await action(); }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine("Reports action: " + error.GetType().Name);
            if (!_closed) Alert(T("Failed"), true);
        }
        finally
        {
            _busy = false;
            Body.IsEnabled = Actions.IsEnabled = Navigation.IsEnabled = true;
        }
    }
}
