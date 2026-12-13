using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIHub.Services;
using AIHub.Services.LyricVideo;
using AIHub.Services.PhotoNarrator;
using Binding = System.Windows.Data.Binding;
using Button = System.Windows.Controls.Button;
using FileDialog = Microsoft.Win32.OpenFileDialog;
using Orientation = System.Windows.Controls.Orientation;
using ProgressBar = System.Windows.Controls.ProgressBar;
using SaveDialog = Microsoft.Win32.SaveFileDialog;

namespace AIHub.Controls.PhotoNarrator;

internal sealed partial class PhotoNarratorWindow : Window
{
    private readonly PhotoNarratorSession _session = new();
    private readonly Func<string, string> _l;
    private readonly Func<bool> _dark;
    private readonly Func<string> _language;
    private readonly Action<string> _openResult;
    private readonly Dictionary<NarratorLayer, NarratorLayerEditor> _layers = [];
    private readonly Dictionary<NarratorLayer, (NarratorImage File, BitmapSource Bitmap)> _images = [];
    private readonly NarratorCanvas _preview = new() { MinHeight = 240 };
    private readonly TextBlock _hint, _size, _audioName, _guideName, _status, _clock;
    private readonly Slider _seek = new() { SmallChange = 1, LargeChange = 5, IsMoveToPointEnabled = true, IsEnabled = false };
    private readonly ProgressBar _progress;
    private readonly FrameworkElement _editing;
    private readonly Button _listen, _guide, _create, _cancel, _install, _view, _editFace;
    private readonly NarratorAudioPlayer _player;
    private readonly DispatcherTimer _transport = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private NarratorAnimation? _animation;
    private NarratorMotion? _playingMotion;
    private readonly Dictionary<NarratorGuide, NarratorMotion> _motions = [];
    private bool _syncSeek;
    private NarratorAudio? _audio;
    private NarratorFace? _face;
    private JsonElement? _annotation;
    private string? _markMethod;
    private NarratorGuide _choice = NarratorGuide.Voice;
    private int _blinkSeed = Random.Shared.Next();
    private NarratorGuideWindow? _guideWindow;
    private NarratorFaceWindow? _faceWindow;
    private string? _result;
    private CancellationTokenSource? _operation;
    private bool _closeWhenStopped, _keepForRecovery;
    private string? _pendingImage;
    private NarratorLayer _pendingRole;

    internal PhotoNarratorWindow(Window owner, Func<string, string> l, Func<string> language, Func<bool> dark, Action<string> openResult)
    {
        Owner = owner;
        _l = l;
        _language = language;
        _dark = dark;
        _openResult = openResult;
        MusicWishUi.PrepareWindow(this, l("PhotoNarrator.Title"), "PhotoNarrator.Window", 1240);
        if (!Resources.MergedDictionaries.Contains(owner.Resources))
            Resources.MergedDictionaries.Insert(0, owner.Resources);
        Resources.MergedDictionaries.Add(new ResourceDictionary
        { Source = new Uri("/AIHub;component/Controls/PhotoNarrator/NarratorResources.xaml", UriKind.Relative) });
        Width = Math.Min(1240, SystemParameters.WorkArea.Width);
        Height = Math.Min(870, SystemParameters.WorkArea.Height);
        MinWidth = 790;
        MinHeight = 530;
        SourceInitialized += (_, _) => ApplyTitleTheme();
        _hint = Muted(l("PhotoNarrator.PickFiles"));
        _size = Muted("");
        _status = MusicWishUi.Text(l("PhotoNarrator.PickFiles"));
        _player = new(message => _status.Text = l("PhotoNarrator.AudioInvalid") + " " + message);
        _progress = new ProgressBar { Height = 6, Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(_progress, "PhotoNarrator.Progress");
        AutomationProperties.SetAutomationId(_status, "PhotoNarrator.Status");
        _audioName = MusicWishUi.Text(l("PhotoNarrator.NoFile"));
        _guideName = Muted("");
        _clock = Muted("");
        AutomationProperties.SetAutomationId(_seek, "PhotoNarrator.Preview.Seek");
        AutomationProperties.SetName(_seek, l("PhotoNarrator.PreviewTime"));
        _seek.ValueChanged += (_, _) =>
        {
            if (!_syncSeek) _player.Seek(_seek.Value);
            RefreshPlayback();
        };
        _transport.Tick += (_, _) => AdvancePlayback();
        _listen = MusicWishUi.Button(l("PhotoNarrator.PlayAnimated"), "PhotoNarrator.Listen", Listen);
        _editFace = MusicWishUi.Button(l("PhotoNarrator.Face") + "…", "PhotoNarrator.EditFace", ReviewFace);
        _player.OriginalPlaybackChanged += playing =>
        {
            if (_listen.Content is TextBlock listenLabel)
                listenLabel.Text = l(playing ? "PhotoNarrator.StopListening" : "PhotoNarrator.PlayAnimated");
            if (playing) _transport.Start();
            else
            {
                _transport.Stop();
                _preview.Animate(null, null, null);
            }
        };
        _guide = MusicWishUi.Button(l("PhotoNarrator.Guide"), "PhotoNarrator.Guide", () => _ = OpenGuideAsync());
        _create = MusicWishUi.Button(l("PhotoNarrator.Create"), "PhotoNarrator.Create", () => _ = ExportAsync());
        _create.SetResourceReference(StyleProperty, "SettingsPrimaryActionStyle");
        if (_create.Content is TextBlock caption)
            caption.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(Button.Foreground)) { Source = _create });
        _cancel = MusicWishUi.Button(l("PhotoNarrator.Cancel"), "PhotoNarrator.CancelWork", () => _operation?.Cancel());
        _install = MusicWishUi.Button(l("PhotoNarrator.Install"), "PhotoNarrator.Install", () => _ = InstallAsync());
        _install.Visibility = Visibility.Collapsed;
        _view = MusicWishUi.Button(l("PhotoNarrator.View"), "PhotoNarrator.View", () =>
        {
            if (_result is { } path && File.Exists(path)) _openResult(path);
        });
        _view.Visibility = Visibility.Collapsed;
        _editing = BuildEditor();
        Content = BuildContent();
        _preview.LayerMoved += (role, transform) => _layers[role].Set(transform);
        RefreshEnabled();
    }

    private Grid BuildContent()
    {
        var root = new Grid { Margin = new(18) };
        root.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star), MinWidth = 270 });
        root.ColumnDefinitions.Add(new() { Width = new(425), MinWidth = 340 });
        root.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });

        var visual = new DockPanel { Margin = new(0, 0, 16, 0) };
        var heading = MusicWishUi.Text(_l("PhotoNarrator.Preview"), true);
        DockPanel.SetDock(heading, Dock.Top);
        visual.Children.Add(heading);
        var foot = new StackPanel();
        var transport = new DockPanel();
        _clock.Margin = new(8, 3, 0, 0);
        DockPanel.SetDock(_clock, Dock.Right);
        transport.Children.Add(_clock);
        transport.Children.Add(_seek);
        foot.Children.Add(transport);
        foot.Children.Add(_hint);
        foot.Children.Add(_size);
        DockPanel.SetDock(foot, Dock.Bottom);
        visual.Children.Add(foot);
        var border = new Border { Child = _preview, BorderThickness = new(1), Padding = new(8) };
        border.SetResourceReference(Border.BackgroundProperty, "SecondaryButtonBackgroundBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        AutomationProperties.SetAutomationId(border, "PhotoNarrator.Preview");
        visual.Children.Add(border);
        root.Children.Add(visual);
        Grid.SetColumn(_editing, 1);
        root.Children.Add(_editing);

        var actions = new StackPanel { Margin = new(0, 12, 0, 0) };
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_create);
        buttons.Children.Add(_cancel);
        buttons.Children.Add(_install);
        buttons.Children.Add(_view);
        actions.Children.Add(buttons);
        actions.Children.Add(_progress);
        actions.Children.Add(_status);
        Grid.SetRow(actions, 1);
        Grid.SetColumnSpan(actions, 2);
        root.Children.Add(actions);
        return root;
    }

    private ScrollViewer BuildEditor()
    {
        var panel = new StackPanel { Margin = new(0, 0, 5, 0) };
        panel.Children.Add(MusicWishUi.Text(_l("PhotoNarrator.Audio"), true));
        _audioName.TextTrimming = TextTrimming.CharacterEllipsis;
        _audioName.TextWrapping = TextWrapping.NoWrap;
        AutomationProperties.SetAutomationId(_audioName, "PhotoNarrator.Audio.File");
        panel.Children.Add(_audioName);
        var audioActions = new WrapPanel();
        audioActions.Children.Add(MusicWishUi.Button(_l("PhotoNarrator.ChooseAudio"), "PhotoNarrator.ChooseAudio", SelectAudio));
        audioActions.Children.Add(_listen);
        audioActions.Children.Add(_guide);
        panel.Children.Add(audioActions);
        panel.Children.Add(_guideName);
        panel.Children.Add(MusicWishUi.Text(_l("PhotoNarrator.Composition"), true));
        panel.Children.Add(_editFace);
        foreach (var role in Enum.GetValues<NarratorLayer>())
        {
            var layer = new NarratorLayerEditor(role, _l, () => ChooseImage(role), () => ClearLayer(role));
            _layers.Add(role, layer);
            panel.Children.Add(layer);
            layer.Expanded += (_, args) =>
            {
                if (!ReferenceEquals(args.Source, layer)) return;
                _preview.Selected = role;
                foreach (var other in _layers.Values.Where(other => other != layer)) other.IsExpanded = false;
            };
            layer.Collapsed += (_, args) =>
            {
                if (ReferenceEquals(args.Source, layer) && _preview.Selected == role) _preview.Selected = null;
            };
            layer.TransformChanged += value => _preview.Update(role, _images.GetValueOrDefault(role).Bitmap, value);
        }
        _layers[NarratorLayer.Portrait].IsExpanded = true;
        return new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private static TextBlock Muted(string value)
    {
        var label = MusicWishUi.Text(value);
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return label;
    }

    internal void ApplyTitleTheme()
    {
        WindowTitleBarThemeService.Apply(this, _dark());
        if (_guideWindow is { } dialog) WindowTitleBarThemeService.Apply(dialog, _dark());
        if (_faceWindow is { } face) WindowTitleBarThemeService.Apply(face, _dark());
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_operation is not null && !ApplicationBackgroundOperations.ExitToken.IsCancellationRequested)
        {
            e.Cancel = true;
            _closeWhenStopped = true;
            _operation.Cancel();
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _transport.Stop();
        _player.Dispose();
        if (_operation is null && !_keepForRecovery) PhotoNarratorRuntime.Clean(_session.Folder);
        base.OnClosed(e);
    }
}
