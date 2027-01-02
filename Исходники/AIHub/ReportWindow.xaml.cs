using AIHub.Services;
using AIHub.Services.Reports;
using System.Windows;
using System.Windows.Input;
using Media = System.Windows.Media;

namespace AIHub;

internal sealed partial class ReportWindow : Window
{
    internal ReportPanel Panel { get; }
    internal bool IsDemo => Panel.IsDemo;

    internal ReportWindow(Window owner, Func<string, string> text, ReportCenter? center, bool introduction,
        Action<ReportActivity, string> simulate)
    {
        InitializeComponent();
        if (owner.IsLoaded) Owner = owner;
        Icon = owner.Icon;
        FontFamily = owner.FontFamily;
        if (owner.TryFindResource("WindowBackgroundBrush") is null) MainWindow.ApplyShellColors(Resources, false);
        Resources.MergedDictionaries.Add(owner.Resources);
        Width = Math.Min(800, SystemParameters.WorkArea.Width);
        Height = Math.Min(center == null ? 340 : introduction ? 594 : 760, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(460, Width);
        MinHeight = Math.Min(320, Height);
        Panel = new ReportPanel(text, center, simulate, inline: false, introduction: introduction)
        {
            Margin = new Thickness(22, 16, 16, 14)
        };
        Content = Panel;
        Title = System.Windows.Automation.AutomationProperties.GetName(Panel);
        Panel.Accepted += Close;
        Panel.ExpandRequested += Expand;
        SourceInitialized += (_, _) => ApplyTitleTheme();
        Closed += (_, _) => Panel.EndSession();
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            Close();
        };
        Closing += (_, args) =>
        {
            if (Panel.Busy && Owner is { IsVisible: true } && !Dispatcher.HasShutdownStarted) args.Cancel = true;
        };
    }

    private void Expand(bool introduction)
    {
        if (WindowState != WindowState.Normal) return;
        var height = Math.Min(introduction ? 594 : 760, SystemParameters.WorkArea.Height);
        if (height <= Height) return;
        if (IsLoaded && Owner is { IsVisible: true } host)
            Top = host.Top + Math.Max(0, (host.ActualHeight - height) / 2);
        Height = height;
    }

    internal void ApplyTitleTheme() => WindowTitleBarThemeService.Apply(this,
        TryFindResource("WindowBackgroundBrush") is Media.SolidColorBrush brush && brush.Color.R < 128);

    internal void RefreshLanguage()
    {
        Panel.RefreshLanguage();
        Title = System.Windows.Automation.AutomationProperties.GetName(Panel);
    }
}
