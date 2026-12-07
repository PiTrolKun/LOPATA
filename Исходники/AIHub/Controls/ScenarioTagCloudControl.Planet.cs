using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using AIHub.Services;
using Cursors = System.Windows.Input.Cursors;
using Point = System.Windows.Point;

namespace AIHub.Controls;

public sealed partial class ScenarioTagCloudControl
{
    private readonly ScenarioTagPlanet _planet = new();
    private readonly ScenarioTagPlanetOrbit _planetOrbit = new();
    private readonly ScenarioTagPlanetSound _planetSound = new();
    private IReadOnlyList<ScenarioNavigationTag> _planetTags = [];
    private bool _planetTexturePending;
    private int _keyboardTagIndex = -1;

    internal ScenarioTagPlanet Planet => _planet;

    private void InitializePlanet()
    {
        _surface.Focusable = true;
        _surface.Cursor = Cursors.SizeAll;
        _surface.Children.Add(_planet.GroundShadow);
        _surface.Children.Add(_planet.View);
        _surface.MouseLeave += (_, _) => SetPlanetHover(null);
        _surface.PreviewMouseWheel += (_, e) =>
        {
            _planet.ZoomBy(e.Delta);
            UpdatePlanetHover(e.GetPosition(_surface));
            e.Handled = true;
        };
        _surface.KeyDown += PlanetKeyDown;
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
    }

    private void ConfigurePlanet(IReadOnlyList<ScenarioNavigationTag> tags)
    {
        _planetTags = tags;
        _planetTexturePending = true;
        _keyboardTagIndex = -1;
        AutomationProperties.SetName(_surface, _localize("Cloud.PlanetName"));
        AutomationProperties.SetHelpText(_surface, _localize("Cloud.PlanetKeyboard"));
        AutomationProperties.SetHelpText(this, _localize("Cloud.PlanetHint"));
        SetPlanetHover(null);
        EnsurePlanetTexture();
        RefreshPositions();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property != ForegroundProperty) return;
        _planetTexturePending = true;
        EnsurePlanetTexture();
    }

    private void EnsurePlanetTexture()
    {
        if (!IsLoaded || !IsVisible || !_planetTexturePending || _planetTags.Count == 0) return;
        var dark = Foreground is not SolidColorBrush brush || brush.Color.R + brush.Color.G + brush.Color.B >= 384;
        _planet.UpdateTexture(_planetTags, _localize, dark);
        _planetTexturePending = false;
    }

    internal void CenterPlanetTag(ScenarioNavigationTag tag, double zoom)
    {
        if (_planet.Tags.FirstOrDefault(item => item.Entry.Id == tag.Id) is not { } target) return;
        _planetOrbit.ResetThrow();
        (_yaw, _pitch) = _planet.Focus(target, zoom);
        RefreshPositions();
    }

    private void PlanetKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var count = _planetTags.Count;
        if (count == 0) return;
        switch (e.Key)
        {
            case Key.Left:
            case Key.Right:
                var step = e.Key == Key.Left ? -1 : 1;
                _keyboardTagIndex = _keyboardTagIndex < 0
                    ? (step < 0 ? count - 1 : 0)
                    : (_keyboardTagIndex + step + count) % count;
                var tag = _planetTags[_keyboardTagIndex];
                CenterPlanetTag(tag, 2);
                AutomationProperties.SetName(_surface, _localize(tag.TitleKey));
                break;
            case Key.Enter when _keyboardTagIndex >= 0:
                RequestDescription(_planetTags[_keyboardTagIndex]);
                break;
            case Key.Home:
                _planetOrbit.ResetThrow();
                _planet.ShowOverview();
                _yaw = -Math.PI / 2;
                _pitch = 0;
                _keyboardTagIndex = -1;
                AutomationProperties.SetName(_surface, _localize("Cloud.PlanetName"));
                RefreshPositions();
                break;
            case Key.Add:
            case Key.OemPlus:
                _planet.ZoomBy(120);
                break;
            case Key.Subtract:
            case Key.OemMinus:
                _planet.ZoomBy(-120);
                break;
            default:
                return;
        }
        SyncAnimation();
        e.Handled = true;
    }

    private void UpdatePlanetHover(Point point) => SetPlanetHover(_planet.Hit(point)?.Title);

    private void SetPlanetHover(string? title) => _surface.Cursor = title is null ? Cursors.SizeAll : Cursors.Hand;

    private void UpdatePlanetSound() =>
        _planetSound.Follow(_host?.IsActive == true && !IsManuallyPaused ? _planetOrbit.ThrowSpeed : 0);
}
