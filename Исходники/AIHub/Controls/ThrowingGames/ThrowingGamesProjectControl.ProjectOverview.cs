using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.ThrowingGames;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private void ShowProjectOverview()
    {
        if (_restoringStep || IsStageBusy) return;
        ShowHubStatus(null);
        _projectOverview!.Content = CreateProjectOverview();
        _worldStage!.Visibility = _nextStage!.Visibility = Visibility.Collapsed;
        _projectOverview.Visibility = Visibility.Visible;
        RefreshProjectHub();
    }

    private bool HideProjectOverview()
    {
        if (_projectOverview?.Visibility != Visibility.Visible) return false;
        _projectOverview.Visibility = Visibility.Collapsed;
        _projectOverview.Content = null;
        _worldStage!.Visibility = _stageIndex < 0 ? Visibility.Visible : Visibility.Collapsed;
        _nextStage!.Visibility = _stageIndex < 0 ? Visibility.Collapsed : Visibility.Visible;
        RefreshProjectHub();
        return true;
    }

    private FrameworkElement CreateProjectOverview()
    {
        var overview = new DockPanel { Margin = new Thickness(12) };
        var title = HubText(heading: true);
        title.Text = _localize(ProjectHubPrefix + "Overview");
        title.Margin = new Thickness(0, 0, 0, 12);
        DockPanel.SetDock(title, Dock.Top);
        overview.Children.Add(title);

        var sections = new StackPanel();
        for (var index = -1; index < _stages.Length; index++)
        {
            var destination = index;
            var edit = CreateHubButton("Edit." + (index < 0 ? "World" : _stages[index].ToString()), compact: true);
            SetHubLabel(edit, _localize(ProjectHubPrefix + "Edit"));
            var sectionTitle = _localize(StageTitle(index));
            AutomationProperties.SetName(edit, string.Format(CultureInfo.CurrentCulture, _localize(ProjectHubPrefix + "EditNamed"), sectionTitle));
            edit.Click += async (_, _) => await NavigateFromProjectHubAsync(destination);
            edit.HorizontalAlignment = HorizontalAlignment.Right;
            edit.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(edit, Dock.Right);

            var contents = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            var name = HubText(heading: true);
            name.Text = sectionTitle;
            contents.Children.Add(name);
            string? detail;
            try { detail = DescribeProjectSettings(index); }
            catch (Exception error) when (IsTerrainReadError(error)) { detail = _localize(ProjectHubPrefix + "Unavailable"); }
            if (!string.IsNullOrEmpty(detail))
            {
                var description = HubText();
                description.Text = detail;
                contents.Children.Add(description);
            }

            var section = new DockPanel();
            section.Children.Add(edit);
            section.Children.Add(contents);
            var card = new Border
            {
                Child = section,
                Padding = new Thickness(12, 8, 8, 8),
                Margin = new Thickness(0, 0, 8, 6),
                CornerRadius = new CornerRadius(8)
            };
            card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
            sections.Children.Add(card);
        }
        overview.Children.Add(new ScrollViewer { Content = sections, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var host = new UserControl
        {
            Content = overview,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };
        AutomationProperties.SetAutomationId(host, ProjectHubPrefix + "OverviewWorkspace");
        AutomationProperties.SetLabeledBy(host, title);
        return host;
    }

    private string? DescribeProjectSettings(int index)
    {
        var world = _world!.Settings;
        var side = world.Perspective == ThrowingGamePerspective.Side;
        var project = _project!;
        if (index < 0)
        {
            var view = world.Perspective switch
            {
                ThrowingGamePerspective.Side => _localize("ThrowingGames.World.Side"),
                ThrowingGamePerspective.Top => _localize("ThrowingGames.World.Top"),
                _ => _localize(ProjectHubPrefix + "Unset")
            };
            var sourceName = _world.PendingImagePath is { } pending ? Path.GetFileName(pending) : project.WorldImageName;
            return string.Join(" · ", new[]
            {
                view, sourceName,
                world.ExpandWorld ? _localize("ThrowingGames.World.ExpandWorld") : null,
                world.CorrectPerspective ? _localize("ThrowingGames.World.CorrectPerspective") : null,
                world.RefineWithAi ? _localize("ThrowingGames.World.RefineWithAi") : null
            }.Where(value => !string.IsNullOrWhiteSpace(value)));
        }

        switch (_stages[index])
        {
            case WorldStage.Layout:
                var layout = _gameLayout?.Layout ?? project.WorldLayout;
                return Format("LayoutSummary", layout.ViewWidth, layout.ViewHeight);
            case WorldStage.Terrain when _reviewedTerrain is not null:
                return _localize(ProjectHubPrefix + "TerrainReady");
            case WorldStage.ObjectZones when _calibrationCollision is { } collision
                && _objectZonesDrafts.TryGetValue(collision.Scene, out var zones):
                return _localize(ProjectHubPrefix + (zones.Editor.Zones.IsComplete ? "ZonesReady" : "Unset"));
            case WorldStage.Projectile:
                var projectile = _projectileEditor?.Settings ?? ThrowingGameProjects.ReadProjectile(project);
                return Format("ProjectileSummary", projectile.MassKg, projectile.BladeDurability, projectile.HandleDurability, projectile.ContactDamage);
            case WorldStage.Launcher:
                var launcher = _launcherEditor?.Settings ?? ThrowingGameProjects.ReadLauncher(project);
                return Format("LauncherSummary", launcher.ForceKgf, launcher.RunBoostPercent);
            case WorldStage.Cannon:
                var cannon = _cannonEditor?.Settings ?? ThrowingGameProjects.ReadCannon(project);
                return cannon is null ? _localize(ProjectHubPrefix + "Unset")
                    : Format("CannonSummary", _localize(ThrowingGameCannonControl.Prefix + cannon.Style), cannon.Angle, cannon.Power);
            case WorldStage.RoundTarget:
                var target = _roundTargetEditor?.Settings ?? ThrowingGameProjects.ReadRoundTarget(project);
                return Format("TargetSummary", target.DiameterInShovels, target.CenterSoftness, target.Points);
            case WorldStage.Parts:
                var parts = _partsEditor?.Parts ?? ThrowingGameProjects.ReadParts(project);
                return Format("PartsSummary", parts.Length, parts.Sum(part => part.Primitives.Length));
            case WorldStage.IntegratedStand:
                var placements = ActiveStand?.Placements ?? ThrowingGameProjects.ReadStandPlacements(project, side);
                return Format("StandSummary", placements.Length);
            case WorldStage.Camera:
                var camera = ActiveCamera?.Settings ?? ThrowingGameProjects.ReadCamera(project, side);
                if (camera is null) return _localize(ProjectHubPrefix + "Unset");
                var poses = (camera.Release is null ? 0 : 1) + (camera.Flight is null ? 0 : 1) + (camera.Landing is null ? 0 : 1);
                return Format("CameraSummary", poses, camera.SpeedPercent);
            case WorldStage.Audio:
                var music = _store!.LoadMusic(project.Id);
                return Format("AudioSummary", music.Tracks.Length, music.Tracks.Count(track => track.Enabled), music.Volume);
            default:
                return null;
        }

        string Format(string key, params object[] args) =>
            string.Format(CultureInfo.CurrentCulture, _localize(ProjectHubPrefix + key), args);
    }
}
