using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AIHub.Services;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls;

/// <summary>Navigation and input for the interactive tag planet.</summary>
public sealed partial class ScenarioTagCloudControl : UserControl
{
    private readonly Grid _surface = new() { Background = System.Windows.Media.Brushes.Transparent, ClipToBounds = true };
    private readonly System.Windows.Controls.MenuItem _pauseItem = new();
    private Window? _host;
    private Func<string, string> _localize = key => key;
    private bool _descriptionOpen, _menuOpen, _keyboardNavigation;
    private long _lastFrame;
    private double _yaw = -Math.PI / 2, _pitch;
    public bool IsManuallyPaused { get; private set; }
    public bool IsRenderingActive { get; private set; }
    public long RenderedFrameCount { get; private set; }
    public event Action<ScenarioNavigationTag>? DescriptionRequested;

    public ScenarioTagCloudControl()
    {
        AutomationProperties.SetAutomationId(this, "Navigation.TagCloud");
        var root = new Grid { Margin = new Thickness(18, 0, 0, 0) };
        root.Children.Add(_surface);
        InitializePlanet();
        Content = root;
        Loaded += OnLoaded; Unloaded += OnUnloaded;
        IsVisibleChanged += (_, _) =>
        {
            EnsurePlanetTexture();
            SyncAnimation();
        };
        IsKeyboardFocusWithinChanged += (_, _) =>
        {
            _keyboardNavigation = IsKeyboardFocusWithin && InputManager.Current.MostRecentInputDevice is KeyboardDevice;
            SyncAnimation();
        };
        PreviewKeyDown += (_, _) => { _keyboardNavigation = true; SyncAnimation(); };
        PreviewMouseDown += (_, _) => { _keyboardNavigation = false; SyncAnimation(); };
        InitializePointerInput();
        var menu = new System.Windows.Controls.ContextMenu();
        menu.SetResourceReference(BackgroundProperty, "PanelBrush");
        menu.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        _pauseItem.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(_pauseItem, "Cloud.ToggleRotation");
        _pauseItem.Click += (_, _) => SetManualPause(!IsManuallyPaused);
        menu.Items.Add(_pauseItem);
        menu.Opened += (_, _) => { _menuOpen = true; UpdatePauseLabel(); SyncAnimation(); };
        menu.Closed += (_, _) => { _menuOpen = false; SyncAnimation(); };
        ContextMenu = menu;
    }

    public void Configure(Func<string, string> localize)
    {
        _localize = localize;
        UpdatePauseLabel();
        var tags = ScenarioNavigationCatalog.CloudTags.Where(tag =>
            ScenarioNavigationCatalog.Get(tag.TargetId).IsAvailable).ToArray();
        ConfigurePlanet(tags);
    }

    public void SetManualPause(bool paused)
    { IsManuallyPaused = paused; UpdatePauseLabel(); SyncAnimation(); }

    public void SuspendForDescription(bool open)
    { _descriptionOpen = open; SyncAnimation(); }

    private void UpdatePauseLabel() => _pauseItem.Header = _localize(IsManuallyPaused ? "Cloud.Resume" : "Cloud.Pause");

    private void RequestDescription(ScenarioNavigationTag tag) => DescriptionRequested?.Invoke(tag);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _host = Window.GetWindow(this);
        if (_host is not null) _host.StateChanged += HostStateChanged;
        SystemParameters.StaticPropertyChanged += AnimationSettingsChanged;
        EnsurePlanetTexture();
        RefreshPositions(); SyncAnimation();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopAnimation();
        if (_host is not null) _host.StateChanged -= HostStateChanged;
        _host = null; SystemParameters.StaticPropertyChanged -= AnimationSettingsChanged;
        _gesture.Cancel(); SetPlanetHover(null);
        _planetOrbit.ResetThrow(); _planetSound.Dispose();
    }

    private void HostStateChanged(object? sender, EventArgs e) => SyncAnimation();
    private void AnimationSettingsChanged(object? sender, PropertyChangedEventArgs e)
    { if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) Dispatcher.BeginInvoke(SyncAnimation); }

    private void SyncAnimation()
    {
        var allowed = IsLoaded && IsVisible && _host?.WindowState != WindowState.Minimized
            && SystemParameters.ClientAreaAnimation && !IsManuallyPaused && !_descriptionOpen
            && !_menuOpen
            && !(IsKeyboardFocusWithin && _keyboardNavigation) && !_gesture.IsPressed;
        if (allowed && !IsRenderingActive)
        {
            _lastFrame = Stopwatch.GetTimestamp(); IsRenderingActive = true;
            CompositionTarget.Rendering += OnFrame;
        }
        else if (!allowed) StopAnimation();
    }

    private void StopAnimation()
    {
        if (!IsRenderingActive) return;
        CompositionTarget.Rendering -= OnFrame; IsRenderingActive = false;
        _planetSound.Follow(0);
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = (now - _lastFrame) / (double)Stopwatch.Frequency;
        if (elapsed < 1d / 75) return;
        _lastFrame = now;
        (_yaw, _pitch) = _planetOrbit.Advance(_yaw, _pitch, Math.Min(elapsed, .1));
        UpdatePlanetSound();
        RefreshPositions(); RenderedFrameCount++;
    }

    public void RefreshPositions() => _planet.Orient(_yaw, _pitch);
}
