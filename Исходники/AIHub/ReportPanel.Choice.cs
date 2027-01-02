using AIHub.Services.Reports;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub;

internal sealed partial class ReportPanel
{
    internal static readonly ReportFlags[] Categories =
    [
        ReportFlags.General, ReportFlags.Hardware, ReportFlags.Usage,
        ReportFlags.Performance, ReportFlags.Errors, ReportFlags.Timings
    ];

    private void Introduction()
    {
        Body.Children.Add(Label(T("Purpose"), 16));
        var list = new StackPanel();
        list.Children.Add(Label(T("Included"), 15, bold: true));
        foreach (var category in Categories[..5])
            list.Children.Add(Label("•  " + T("Include." + category)));
        Body.Children.Add(Card(list));
        Body.Children.Add(Label(T("Optional"), bold: true));
        Disclosure();
        Body.Children.Add(Label(T("Remind"), muted: true));
        Actions.Children.Add(ActionButton("Decline", () => Save(ReportFlags.None, "")));
        Actions.Children.Add(ActionButton("Customize", () => ShowPage(Page.Options)));
        Actions.Children.Add(ActionButton("Accept", () => Save(ReportFlags.Basic, ""), true));
    }

    private void Disclosure()
    {
        Body.Children.Add(Label(T("Destination")));
        Body.Children.Add(Label(T("Privacy"), muted: true));
    }

    private void Options()
    {
        if (_inline) Body.Children.Add(Label(T(IsDemo ? "InlineDemo" : "InlineHelp"), muted: true));
        else Body.Children.Add(Label(T("Purpose")));
        if (!_inline) Disclosure();
        var cards = new UniformGrid { Columns = 2 };
        cards.SizeChanged += (_, e) => cards.Columns = e.NewSize.Width >= 645 ? 2 : 1;
        foreach (var category in Categories)
        {
            var name = T("Category." + category);
            var check = new CheckBox
            {
                Content = name, IsChecked = _selection.HasFlag(category),
                VerticalContentAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold,
                FontSize = 15, Margin = new(0, 0, 0, 5)
            };
            check.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
            AutomationProperties.SetAutomationId(check, "Reports.Allow." + category);
            void UpdateSelection(object sender, RoutedEventArgs args)
            {
                _selection = check.IsChecked == true ? _selection | category : _selection & ~category;
                ShowDraftHint();
            }
            check.Checked += UpdateSelection;
            check.Unchecked += UpdateSelection;
            var stack = new StackPanel();
            stack.Children.Add(check);
            var example = Label(Example(category), 13, muted: true);
            AutomationProperties.SetHelpText(check, example.Text);
            stack.Children.Add(example);
            var card = Card(stack);
            card.Margin = new(0, 3, 5, 3);
            cards.Children.Add(card);
        }
        Body.Children.Add(cards);
        Body.Children.Add(Label(T("Alias"), 15, bold: true));
        var alias = new TextBox { Text = _alias, MaxLength = 32, Margin = new(0, 0, 0, 5) };
        AutomationProperties.SetAutomationId(alias, "Reports.Alias");
        AutomationProperties.SetName(alias, T("Alias"));
        alias.TextChanged += (_, _) => { _alias = alias.Text; ShowDraftHint(); };
        Body.Children.Add(alias);
        Body.Children.Add(Label(T("AliasHelp"), 13, muted: true));
        if (_inline) Disclosure();
        Body.Children.Add(Label(T("Envelope"), 13, muted: true));
        if (_center?.Choice.InstallId is { Length: > 0 } id)
        {
            Body.Children.Add(Label(T("InstallId", id)));
            Body.Children.Add(Label(T("ResetHelp"), 13, muted: true));
            Body.Children.Add(ActionButton("Reset", () => _ = RunAsync(ResetAsync)));
        }
        Body.Children.Add(Label(T(IsDemo ? "PingDemoHelp" : "PingHelp"), 13));
        Body.Children.Add(ActionButton("Ping", () => _ = RunAsync(PingAsync)));
        if (IsDemo)
        {
            var demo = ActionButton("Simulate", () => _ = RunAsync(SimulateAsync));
            demo.IsEnabled = _center?.Choice.Flags != ReportFlags.None;
            demo.ToolTip = T("SimulateHelp");
            ToolTipService.SetShowOnDisabled(demo, true);
            Actions.Children.Add(demo);
        }
        Actions.Children.Add(ActionButton("DisableAll", () => Save(ReportFlags.None, "")));
        Actions.Children.Add(ActionButton("Save", () => Save(_selection, _alias), true));
        ShowDraftHint();
    }

    private string Example(ReportFlags category)
    {
        if (category is not (ReportFlags.General or ReportFlags.Hardware)) return T("Example." + category);
        var context = _center!.Context;
        string Known(string? value) => string.IsNullOrWhiteSpace(value) || value.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            ? T("Unknown") : value;
        if (category == ReportFlags.General)
            return T("Actual.General", Known(context.Version), Known(context.Os), Known(context.Language));
        var hardware = context.Hardware();
        string Size(int? n) => n is > 0 ? T("GiB", n.Value) : T("Unknown");
        return T("Actual.Hardware", Known(hardware?.Cpu), Size(hardware?.RamGiB), Known(hardware?.Gpu), Size(hardware?.VramGiB));
    }

    private bool Unsaved => _center is { } center && (_selection != center.Choice.Flags || _alias != center.Choice.Alias);
    private void ShowDraftHint() => Alert(Unsaved ? T("Unsaved")
        : _center is { Choice.Decided: false } ? T("EmptyChoice") : "");

    private void Save(ReportFlags flags, string alias)
    {
        alias = flags == ReportFlags.None ? "" : alias.Trim();
        if (!ReportCenter.ValidAlias(alias)) { Alert(T("AliasInvalid"), true); return; }
        _ = RunAsync(async () =>
        {
            if (!await _center!.SaveAsync(flags, alias))
            {
                Alert(T("Failed"), true);
                return;
            }
            if (_closed) return;
            if (_page == Page.Introduction && !IsDemo)
            {
                _busy = false;
                Accepted?.Invoke();
                return;
            }
            ReadChoice();
            ShowPage(Page.Options);
            Alert(T(IsDemo ? "DemoSaved" : flags == ReportFlags.None ? "OptedOut" : "Saved"));
        });
    }

    private async Task ResetAsync()
    {
        if (!await _center!.ResetCodeAsync()) { Alert(T("Failed"), true); return; }
        _applied = _center.Choice;
        ShowPage(Page.Options);
        Alert(T("ResetDone"));
    }

    private async Task PingAsync()
    {
        var result = await _center!.PingAsync();
        Alert((IsDemo ? T("Simulation") + " · " : "") + T("State." + result), result != ReportActivity.Ready);
    }

    private async Task SimulateAsync()
    {
        if (!IsDemo || _center == null) return;
        await _center.RunDemoAsync();
        if (!_closed) ShowPage(Page.Preview);
    }
}
