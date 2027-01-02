using AIHub.Services.Reports;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub;

internal sealed partial class ReportPanel
{
    private TextBox? _packet;
    private Button? _back, _next, _clear;
    private TextBlock? _position;
    private TextBlock? _summary;
    private StackPanel? _history;
    private string[] _parts = [];
    private int _index;

    private void DetailPage()
    {
        if (_page == Page.Preview)
        {
            Body.Children.Add(Label(T("PreviewHelp")));
            Body.Children.Add(Label(T("Envelope"), 13, muted: true));
            if (Unsaved) Body.Children.Add(Label(T("Unsaved"), 14, bold: true));
            var pager = new WrapPanel();
            _back = ActionButton("Previous", () => ShowPart(_index - 1));
            _next = ActionButton("Next", () => ShowPart(_index + 1));
            _position = Label("", bold: true);
            _position.Margin = new(6, 11, 12, 0);
            pager.Children.Add(_back);
            pager.Children.Add(_position);
            pager.Children.Add(_next);
            Body.Children.Add(pager);
            _summary = Label("");
            Body.Children.Add(_summary);
            _packet = new TextBox
            {
                IsReadOnly = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 14, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 160, MaxHeight = 385
            };
            AutomationProperties.SetAutomationId(_packet, "Reports.Packet");
            AutomationProperties.SetName(_packet, T("Preview"));
            Body.Children.Add(_packet);
            _index = 0;
        }
        else
        {
            Body.Children.Add(Label(T("HistoryHelp")));
            _history = new StackPanel();
            Body.Children.Add(_history);
            _clear = ActionButton("ClearHistory", () => _ = RunAsync(async () =>
            {
                if (!await _center!.ClearHistoryAsync()) { Alert(T("Failed"), true); return; }
                RefreshPackets();
                Alert(T("Cleared"));
            }));
            Actions.Children.Add(_clear);
        }
        if (!_inline) Actions.Children.Add(ActionButton("Close", () => Accepted?.Invoke()));
        RefreshPackets();
    }

    private void RefreshPackets()
    {
        if (_center == null) return;
        if (_page == Page.Preview && _packet != null)
        {
            _parts = _center.Preview();
            ShowPart(_index);
        }
        else if (_page == Page.History && _history != null)
        {
            _history.Children.Clear();
            var history = _center.History();
            foreach (var item in history.OrderByDescending(row => row.Date))
            {
                var row = new StackPanel();
                var categories = Categories.Where(flag => item.Flags.HasFlag(flag)).Select(flag => T("Category." + flag));
                row.Children.Add(Label($"{item.Date.UtcDateTime:yyyy-MM-dd} UTC    ·    {T("State." + item.Result)}", bold: true));
                row.Children.Add(Label(string.Join(" · ", categories), 13, muted: true));
                _history.Children.Add(Card(row));
            }
            if (history.Length == 0) _history.Children.Add(Label(T("EmptyHistory"), muted: true));
            _clear!.IsEnabled = history.Length != 0;
        }
    }

    private void ShowPart(int index)
    {
        _index = Math.Clamp(index, 0, Math.Max(0, _parts.Length - 1));
        _back!.IsEnabled = _index > 0;
        _next!.IsEnabled = _index + 1 < _parts.Length;
        _position!.Text = _parts.Length == 0 ? T("Empty") : T("Part", _index + 1, _parts.Length);
        var text = _parts.Length == 0 ? "" : _parts[_index];
        if (_packet!.Text != text) _packet.Text = text;
        _packet.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _summary!.Text = text.Length == 0 ? "" : PartSummary(text);
    }

    private string PartSummary(string text)
    {
        using var json = JsonDocument.Parse(text);
        var root = json.RootElement;
        var details = new List<string>();
        if (root.TryGetProperty("alias", out var alias)) details.Add(T("IncludedAlias", alias.GetString() ?? ""));
        foreach (var category in Categories)
        {
            if (!root.TryGetProperty(category.ToString().ToLowerInvariant(), out var block)) continue;
            var label = T("Category." + category);
            if (block.ValueKind == JsonValueKind.Array) label += $" ({block.GetArrayLength()})";
            details.Add(label);
        }
        return string.Join(" · ", details);
    }
}
