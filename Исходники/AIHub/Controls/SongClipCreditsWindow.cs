using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VoiceNotifications;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

internal sealed class SongClipCreditsWindow : Window
{
    private readonly Slider _speed = new()
    {
        Minimum = 50, Maximum = 200, TickFrequency = 5, IsSnapToTickEnabled = true, SmallChange = 5,
        LargeChange = 10, IsMoveToPointEnabled = true, Margin = new(8, 0, 8, 0),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _time = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox[] _fields;
    private readonly string[] _automatic;
    private readonly CreditText _source;
    private readonly SongClipCredits _prior;
    private readonly string? _id;
    private readonly Func<string, string> _l;
    private CancellationTokenSource? _pending;
    private int _section;
    private readonly bool[] _explicit;
    internal SongClipCredits? Value { get; private set; }

    internal SongClipCreditsWindow(Window owner, Func<string, string> localize, SongClipCredits prior,
        string? id, CreditMetadata metadata)
    {
        _l = localize;
        _prior = prior;
        _id = id;
        var detail = prior.For(id);
        _explicit = [prior.Artists != null, prior.Song != null, detail.Video != null, detail.Computer != null];
        _source = metadata.Text;
        _automatic = _source.Automatic(prior).Sections;
        _automatic[2] = _source.EditableVideo;
        var initial = _source.Apply(prior, id).Sections;
        initial[2] = detail.Video ?? _automatic[2];
        _fields = initial.Select(PromptDialogUi.TextArea).ToArray();
        PromptDialogUi.Configure(this, owner, L("Title"));
        AutomationProperties.SetAutomationId(this, "SongClip.Credits.Window");
        Width = Math.Min(890, SystemParameters.WorkArea.Width * .93);
        Height = Math.Min(780, SystemParameters.WorkArea.Height * .92);
        MinHeight = 390;
        ShowInTaskbar = false;
        var root = new DockPanel { Margin = new(18, 12, 18, 12) };
        Content = root;

        var header = new DockPanel { Margin = new(0, 0, 0, 8) };
        header.Children.Add(new TextBlock { Text = L("Speed"), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(_time, Dock.Right);
        header.Children.Add(_time);
        _speed.Value = Math.Clamp(prior.SpeedPercent, 50, 200);
        _speed.ValueChanged += (_, _) => MeasureTime();
        AutomationProperties.SetAutomationId(_speed, "SongClip.Credits.Speed");
        AutomationProperties.SetAutomationId(_time, "SongClip.Credits.Duration");
        PromptDialogUi.Label(_speed, L("SpeedHint"));
        header.Children.Add(_speed);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var hint = new TextBlock { Text = L("Hint"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10) };
        hint.SetResourceReference(FontSizeProperty, "UiSmallFontSize");
        DockPanel.SetDock(hint, Dock.Top);
        root.Children.Add(hint);

        var actions = new DockPanel { Margin = new(0, 8, 0, 0) };
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var preview = PromptDialogUi.Button(L("Preview"), () => Preview());
        AutomationProperties.SetAutomationId(preview, "SongClip.Credits.Preview");
        buttons.Children.Add(preview);
        buttons.Children.Add(PromptDialogUi.Button(_l("Common.Cancel"), Close));
        var apply = PromptDialogUi.Button(L("Save"), Save, true);
        AutomationProperties.SetAutomationId(apply, "SongClip.Credits.Save");
        buttons.Children.Add(apply);
        DockPanel.SetDock(buttons, Dock.Right);
        actions.Children.Add(buttons);
        actions.Children.Add(_status);
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        var content = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        string[] names = ["Artists", "SongInfo", "Video", "Computer"];
        for (int i = 0; i < _fields.Length; i++)
        {
            int index = i;
            var field = _fields[index];
            field.SetResourceReference(BackgroundProperty, "InputBrush");
            field.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
            field.SetResourceReference(BorderBrushProperty, "LineBrush");
            field.SetResourceReference(TextBox.CaretBrushProperty, "TextPrimaryBrush");
            field.MaxLength = 32000;
            field.Height = index == 2 ? 185 : 132;
            field.AcceptsTab = false;
            field.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            var row = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new(0, 6, 0, 0) };
            string caption = $"{i + 1}. {L(names[i])}";
            row.Children.Add(new TextBlock { Text = caption, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 12, 0) });
            AutomationProperties.SetAutomationId(field, "SongClip.Credits." + names[i]);
            AutomationProperties.SetName(field, caption);
            row.Children.Add(PromptDialogUi.Button(L("Reset"), () => { field.Text = _automatic[index]; _explicit[index] = false; field.Focus(); }));
            row.Children.Add(PromptDialogUi.Button(L("Hide"), () => { field.Clear(); _explicit[index] = true; field.Focus(); }));
            if (i == 3 && string.IsNullOrEmpty(_automatic[i]))
                row.Children.Add(PromptDialogUi.Button(L("InsertPc"), () => { field.Text = CreditPassport.Capture(_l); field.Focus(); }));
            if (i == 1 && metadata.Extra.Count != 0)
            {
                var choose = new ComboBox { MinWidth = 110, MaxWidth = 200, Margin = new(4), ItemsSource = metadata.Extra.Keys, SelectedIndex = 0 };
                PromptDialogUi.Label(choose, L("Extra"));
                row.Children.Add(choose);
                row.Children.Add(PromptDialogUi.Button(L("Add"), () =>
                {
                    if (choose.SelectedItem is not string key) return;
                    field.AppendText((field.Text.Length > 0 ? "\r\n\r\n" : "") + key + "\r\n" + metadata.Extra[key]);
                    field.Focus();
                    field.ScrollToEnd();
                }));
            }
            content.Children.Add(row);
            if (index == 2 && _source.ModeCard is { } mode)
            {
                var modeLabel = new TextBlock { Text = mode.Replace("\n", " · "), TextWrapping = TextWrapping.Wrap,
                    Margin = new(4), FontWeight = FontWeights.SemiBold };
                AutomationProperties.SetAutomationId(modeLabel, "SongClip.Credits.Mode");
                content.Children.Add(modeLabel);
                void UpdateMode() => modeLabel.Visibility = _source.RequiredMode || !string.IsNullOrWhiteSpace(field.Text)
                    ? Visibility.Visible : Visibility.Collapsed;
                field.TextChanged += (_, _) => UpdateMode();
                UpdateMode();
            }
            content.Children.Add(field);
            field.GotKeyboardFocus += (_, _) => _section = index;
            field.TextChanged += (_, _) => { _explicit[index] = true; MeasureTime(); };
        }
        Closed += (_, _) => _pending?.Cancel();
        MeasureTime();
    }

    private string L(string key) => _l("SongClip.Credits." + key);
    private string Field(int i) => _fields[i].Text.ReplaceLineEndings("\n").Trim();
    private CreditText Current() => _source.WithMode(Field(2)) with { Artists = Field(0), Song = Field(1), Computer = Field(3) };

    private void MeasureTime()
    {
        _pending?.Cancel();
        var seconds = (int)Math.Ceiling(CreditPlan.Create(Current(), (int)_speed.Value).Seconds);
        _time.Text = string.Format(L("Duration"), _speed.Value, seconds / 60, seconds % 60);
        _status.Text = "";
    }

    private void Save()
    {
        string? Change(int index)
        {
            var value = Field(index);
            return value == _automatic[index].ReplaceLineEndings("\n").Trim() && !_explicit[index]
                ? null : value;
        }
        var detail = _prior.For(_id) with { Video = Change(2), Computer = Change(3) };
        var saved = _prior.WithDetails(_id, detail) with
        {
            SpeedPercent = (int)_speed.Value, Artists = Change(0), Song = Change(1)
        };
        try { saved.Validate(); }
        catch (System.IO.InvalidDataException) { _status.Text = L("Invalid"); return; }
        Value = saved;
        DialogResult = true;
    }

    private async void Preview()
    {
        if (_pending != null) { _pending.Cancel(); return; }
        int speed = (int)_speed.Value;
        var text = Current();
        var all = CreditPlan.Create(text, speed);
        if (all.Frames == 0) { _status.Text = L("Empty"); return; }
        var previous = text.Sections.Take(_section).Concat(Enumerable.Repeat("", 4 - _section)).ToArray();
        int skip = CreditPlan.Create(new(previous[0], previous[1], previous[2], previous[3]), speed).Cards.Length;
        var sample = all.Cards.Skip(skip >= all.Cards.Length ? 0 : skip).Take(2).ToArray();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _pending = cancel;
        _status.Text = L("Preparing");
        try
        {
            using var clip = await SongClipIntro.PreviewPartAsync(new(false, false, new(sample)), "", "", 960, 540, cancel.Token);
            if (cancel.IsCancellationRequested || !IsVisible) return;
            _status.Text = "";
            var media = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close };
            var player = new Window { Content = media, ShowInTaskbar = false };
            PromptDialogUi.Configure(player, this, L("Title"));
            player.Width = ActualWidth;
            player.Height = ActualWidth * 9 / 16 + 42;
            player.Background = System.Windows.Media.Brushes.Black;
            player.Loaded += (_, _) => { media.Source = new Uri(clip.File); VoiceMediaElement.Play(media); };
            media.MediaEnded += (_, _) => player.Close();
            media.MediaFailed += (_, _) => { _status.Text = _l("SongClip.Intro.PlaybackFailed"); player.Close(); };
            player.Closing += (_, _) => { media.IsMuted = true; VoiceMediaElement.Close(media); media.Source = null; };
            player.ShowDialog();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { _status.Text = ""; }
        catch (Exception error) { _status.Text = string.Format(_l("SongClip.Intro.PreviewFailed"), error.Message); }
        finally { _pending = null; }
    }
}
