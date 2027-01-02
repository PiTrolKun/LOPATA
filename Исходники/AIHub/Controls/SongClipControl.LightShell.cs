using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{

    private Grid? _lightHost;
    private object? _lightOriginal;
    private SongClipProject? _lightReturn;
    private TextBlock? _lightStatus;
    private TextBlock? _lightSaved;
    private System.Windows.Controls.ProgressBar? _lightProgressBar;
    private LightStudio? _lightStudio;
    private LightProDraft Light => _project.LightPro!;
    private CancellationTokenSource? _lightCts;
    private int _lightGeneration;
    private bool _lightWorking, _lightChecked, _lightLaunching;
    private int _lightFailures;
    private string _lightMessage = "";
    private bool LightRussian => _l("LightPro.Director.Language") == "Russian";
    private LightStudio Studio => _lightStudio ??= new(_project, _store, LightRussian);

    internal void OpenLightPro() => OpenLightProDraft(SongClipProject.CreateDraft());

    private void OpenLightProDraft(SongClipProject draft)
    {
        if (_lightHost != null) return;
        if (_busy || _openingScreenwriter || _screenwriter != null || _ultraChecking != null || !Checkpoint())
        {
            _status.Text = _l("SongClip.OtherOperation");
            return;
        }
        _lightReturn = _project;
        ReleaseWorkspacePreview();
        _lightOriginal = Content;
        _lightHost = new Grid { Margin = new(8, 4, 8, 4), MaxWidth = 1620 };
        AutomationProperties.SetAutomationId(_lightHost,"SongClip.LightPro");
        Content = _lightHost;
        LightOpen(draft);
    }

    private void LightOpen(SongClipProject project)
    {
        LightStopWork();
        _project = project;
        project.LightPro ??= new();
        Light.Revoke();
        Light.Step = Math.Clamp(Light.Step, 1, 12);
        LightSettings();
        _lightChecked = false;
        _lightMessage = "";
        LoadFields();
        LightRefresh();
        if (project.Song.Length > 0 && Light.Production.Script == null) _ = LightAnalyzeAsync();
    }

    private void LightSettings()
    {
        var set = Light.Vertical ? SongClipUltra.Create("RV91",2160,3840,SongClipLipSync.Enhanced)
            : SongClipUltra.Create("RV91",3840,2160,SongClipLipSync.Enhanced);
        _project.NewDirection = true;
        _project.Model = H3MusicRunner.ModelId;
        _project.ScreenwriterModel = null;
        _project.UltraSettings = set;
        _project.Settings = _project.Settings with { Deno = set, Motion = new() { Mode = SongClipDeno.Mode }, Fps = 24 };
        _project.IntroEnabled = true;
        _project.Credits = (_project.Credits ?? new()) with { Enabled = true };
    }

    private void LightSongChanged()
    {
        LightStopWork();
        LightSettings();
        LightChanged();
        LightRefresh();
        _ = LightAnalyzeAsync();
    }

    private Window LightDialog(Window owner, string title, double width)
    {
        var dialog = SongClipScreenwriterUi.Dialog(owner, title, width);
        // The owner supplies the palette. Separate windows also need the wizard's control styles.
        dialog.Resources.MergedDictionaries.Add(Resources);
        return dialog;
    }

    private void LightChooseProject()
    {
        if (_lightWorking || _materialImport || Window.GetWindow(this) is not { } owner || !Checkpoint()) return;
        try
        {
            var window = LightDialog(owner, _l("LightPro.Projects"), 640);
            var list = new StackPanel { Margin = new(18) };
            SongClipProject? selected = null;
            foreach (var item in _store.List().Where(CanOpenLightDraft).OrderByDescending(x=>x.UpdatedUtc))
            {
                var title = $"{item.Name}   ·   {item.LightPro!.Step}/12   ·   {item.UpdatedUtc.LocalDateTime:g}";
                list.Children.Add(LightButton(title, () => { selected = item; window.DialogResult = true; }, "Draft." + item.Id));
            }
            if (list.Children.Count == 0) list.Children.Add(LightText(_l("LightPro.Empty")));
            window.Content = ScrollMaterial(list);
            if (window.ShowDialog() == true && selected is not null) LightOpen(selected);
        }
        catch (Exception error) { LightNotice(error.Message); }
    }

    private void LightLeave(bool launch)
    {
        if (_lightHost is null) return;
        LightStopWork();
        _saveTimer.Stop();
        if (!launch && _lightReturn != null && _lightReturn.Id != _project.Id) _project = _lightReturn;
        _lightReturn = null;
        LiterarySpellChecking.ReleaseTree(_lightHost);
        _lightHost = null;
        _lightStatus = null;
        _lightSaved = null;
        _lightProgressBar = null;
        Content = _lightOriginal;
        _lightOriginal = null;
        LoadFields();
    }

    internal bool LeaveSongClipPage()
    {
        if (!Checkpoint()) return false;
        if (_lightHost == null) return true;
        if (_materialImport || _lightWorking || _trustOpen)
        {
            LightNotice(_l("LightPro.BusyLeave"));
            return false;
        }
        LightLeave(false);
        return true;
    }

    private void LightChanged()
    {
        if (_lightHost == null) return;
        _lightChecked = false;
        if (Light.Step <= 5 && Light.Production.Script != null)
            LightNotice(_l("LightPro.PlanOutdated"));
        Light.Change(Light.Step);
        LightSaveLater();
    }
    private void LightSaveLater()
    {
        if (_lightSaved != null) _lightSaved.Text = "";
        _saveTimer.Stop();
        _saveTimer.Start();
    }
    private void LightNotice(string localizedText)
    {
        _lightMessage = localizedText;
        if (_lightStatus != null)
            _lightStatus.Text = (_project.LightPro?.Automatic == true ? _l("LightPro.Authorized") + "   " : "") + localizedText;
    }
    private void LightGo(int step)
    {
        LightProRevisit.Go(Light, step);
        _lightMessage = "";
        LightRefresh();
        Checkpoint();
    }
    private void LightBack()
    {
        if (_lightWorking || LightMaterialBack(Light.Step)) return;
        Light.Revoke();
        if (Light.Step == 1)
        {
            if (!Checkpoint()) return;
            LightLeave(false);
            BackRequested?.Invoke();
            return;
        }
        LightGo(Light.Step - 1);
    }
    private TextBlock LightText(string text, double size = 16, bool bold = false)
    {
        var block = new TextBlock { Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Margin = new(5,4,5,4), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        block.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        return block;
    }
    private Button LightButton(string text, Action action, string id, bool primary = false)
    {
        var b = new Button { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center }, Padding = new(14,8,14,8), Margin = new(4), MinHeight = 38,
            VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center };
        b.SetResourceReference(StyleProperty,"SettingsActionButtonStyle");
        if (primary)
        {
            b.Background = new SolidColorBrush(Color.FromRgb(37,91,205));
            ((TextBlock)b.Content).Foreground = Brushes.White;
            b.Foreground = Brushes.White;
            b.FontWeight = FontWeights.SemiBold;
        }
        AutomationProperties.SetName(b,text);
        AutomationProperties.SetAutomationId(b,"SongClip.LightPro." + id);
        b.Click += (_,_) => action();
        return b;
    }
    private void LightRefresh()
    {
        if (_lightHost is not { } root) return;
        LiterarySpellChecking.ReleaseTree(root);
        root.Children.Clear();
        var step = Light.Step;
        var body = new DockPanel();
        root.Children.Add(body);
        var badge = LightText("lightPRO",17,true);
        badge.Foreground = Brushes.White;
        _lightSaved = LightText(_project.Song.Length > 0 && !_saveTimer.IsEnabled && File.Exists(_store.Resolve(_project.Id,"project.json"))
            ? _l("LightPro.Saved") : "",14);
        _lightSaved.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var title = LightText(_project.Name,17,true);
        title.TextWrapping = TextWrapping.NoWrap;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.ToolTip = _project.Name;
        var heading = MG((0,LightText(_l("SongClip.Title"),23,true)),(0,new Border { Background = new SolidColorBrush(Color.FromRgb(35,87,187)),
            CornerRadius = new(7), Padding = new(6,0,6,0), Child = badge, Margin = new(10,4,17,4) }),
            (1,title),(0,_lightSaved),(0,LightButton(_l("LightPro.Projects"),LightChooseProject,"Projects")));
        heading.IsEnabled = !_lightWorking;
        var steps = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new(0,6,0,11) };
        string[] labels = _l("LightPro.Steps").Split('·');
        for (int i = 1; i <= 12; i++)
        {
            var color = i < step ? Color.FromRgb(22,126,97) : i == step ? Color.FromRgb(38,98,220) : Color.FromRgb(77,94,121);
            var n = new TextBlock { Text = i < step ? "✓" : i.ToString(), Foreground = Brushes.White, FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            var dot = new Border { Child = n, Width = 27, Height = 27, CornerRadius = new(15), Background = new SolidColorBrush(color) };
            var line = new Grid();
            line.Children.Add(new Border { Background = dot.Background, Height = 1, VerticalAlignment = VerticalAlignment.Center });
            line.Children.Add(dot);
            var label = LightText(labels[i-1],14, i == step);
            label.TextAlignment = TextAlignment.Center;
            steps.Children.Add(MS(line,label));
        }
        var top = MS(heading,steps);
        DockPanel.SetDock(top,Dock.Top);
        body.Children.Add(top);
        var page = step <= 5 ? LightMaterialPage(step) : LightCreativePage(step);
        page.IsEnabled = !_lightWorking;
        var footer = LightFooter();
        DockPanel.SetDock(footer,Dock.Bottom);
        body.Children.Add(footer);
        body.Children.Add(page);
    }

}
