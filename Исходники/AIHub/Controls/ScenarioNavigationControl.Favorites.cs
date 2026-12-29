using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AIHub.Services;
using ToolTip = System.Windows.Controls.ToolTip;

namespace AIHub.Controls;

public sealed partial class ScenarioNavigationControl
{
    private ScenarioFavoritesStore? _favoritesStore;
    internal event Action<bool>? FavoritesSaveCompleted;

    internal void ConfigureFavorites(ScenarioFavoritesStore store) => _favoritesStore = store;

    private void RenderDirectionCards(StackPanel body, string directionId)
    {
        var store = _favoritesStore;
        var favorites = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetAutomationId(favorites, "Navigation.Favorites");
        body.Children.Add(favorites);

        string[] favoriteIds = [];
        bool loadFailed = false;
        try { favoriteIds = store?.Load() ?? []; }
        catch (Exception error) when (IsFavoritesStorageError(error))
        {
            loadFailed = true;
            OwnedProcessRegistry.Log("scenario_favorites_load_failed", "settings", detail: error.Message);
        }

        var entries = new Dictionary<string, (ScenarioNavigationNode Scenario, ToggleButton Star)>(StringComparer.Ordinal);
        bool refreshing = false;
        foreach (var group in ScenarioNavigationCatalog.Children(directionId))
        {
            body.Children.Add(Text(_localize(group.TitleKey), "UiSectionFontSize", title: true));
            foreach (var scenario in ScenarioNavigationCatalog.ScenarioCards(group.Id))
            {
                if (store is not null && scenario.IsAvailable && !scenario.IsPlaceholder)
                {
                    var card = FavoriteCapableCard(scenario, shortcut: false, ChangeFavorite, out var star);
                    entries.Add(scenario.Id, (scenario, star));
                    body.Children.Add(card);
                }
                else if (scenario.Id == ScenarioNavigationCatalog.SongClip)
                    body.Children.Add(FavoriteCapableCard(scenario, false, ChangeFavorite, out _));
                else body.Children.Add(Card(scenario, () => OpenScenario(scenario.Id), direction: false));
            }
        }
        RefreshFavorites();

        void ChangeFavorite(ScenarioNavigationNode scenario, ToggleButton star, bool shortcut)
        {
            if (refreshing || store is null) return;
            try { favoriteIds = store.SetFavorite(scenario.Id, star.IsChecked == true); }
            catch (Exception error) when (IsFavoritesStorageError(error))
            {
                refreshing = true;
                SetFavoriteStar(star, scenario, favoriteIds.Contains(scenario.Id, StringComparer.Ordinal));
                refreshing = false;
                OwnedProcessRegistry.Log("scenario_favorites_save_failed", "settings", detail: error.Message);
                FavoritesSaveCompleted?.Invoke(false);
                return;
            }

            loadFailed = false;
            // A change above the viewport should not displace the card the user is working with.
            var scroll = _scenarioScroll;
            var offset = scroll?.VerticalOffset ?? 0;
            var oldHeight = favorites.ActualHeight;
            RefreshFavorites();
            if (!shortcut && scroll is not null && offset > 0)
            {
                scroll.UpdateLayout();
                scroll.ScrollToVerticalOffset(offset + favorites.ActualHeight - oldHeight);
            }
            FavoritesSaveCompleted?.Invoke(true);
        }

        void RefreshFavorites()
        {
            refreshing = true;
            var selected = favoriteIds.ToHashSet(StringComparer.Ordinal);
            foreach (var (scenario, star) in entries.Values)
                SetFavoriteStar(star, scenario, selected.Contains(scenario.Id));

            favorites.Children.Clear();
            favorites.Children.Add(Text(_localize("Navigation.Favorites"), "UiSectionFontSize", title: true));
            foreach (var id in favoriteIds)
            {
                if (!entries.TryGetValue(id, out var entry)) continue;
                favorites.Children.Add(FavoriteCapableCard(entry.Scenario, shortcut: true, ChangeFavorite, out var star));
                SetFavoriteStar(star, entry.Scenario, true);
            }
            if (favorites.Children.Count == 1)
            {
                var hint = loadFailed ? "Navigation.FavoritesLoadError" : "Navigation.FavoritesEmpty";
                favorites.Children.Add(Text(_localize(hint), "UiSmallFontSize", secondary: true));
            }
            refreshing = false;
        }
    }

    private Grid FavoriteCapableCard(ScenarioNavigationNode scenario, bool shortcut,
        Action<ScenarioNavigationNode, ToggleButton, bool> change, out ToggleButton star)
    {
        var open = Card(scenario, () => OpenScenario(scenario.Id), direction: false);
        var id = shortcut ? "Navigation.Favorites." + scenario.Id : "Navigation." + scenario.Id;
        AutomationProperties.SetAutomationId(open, id);
        ((FrameworkElement)open.Content).Margin = new Thickness(0, 0, 38, 0);

        var hint = new ToolTip { Style = (Style)FindResource("NavigationFavoriteToolTipStyle") };
        var toggle = new ToggleButton { ToolTip = hint };
        toggle.SetResourceReference(StyleProperty, "NavigationFavoriteStyle");
        AutomationProperties.SetAutomationId(toggle, id + ".Favorite");
        toggle.Checked += (_, _) => change(scenario, toggle, shortcut);
        toggle.Unchecked += (_, _) => change(scenario, toggle, shortcut);

        // The star and the launch button are siblings so their input never bubbles into one another.
        var card = new Grid();
        card.Children.Add(open);
        if (_favoritesStore is not null) card.Children.Add(toggle);
        if (scenario.Id == ScenarioNavigationCatalog.SongClip)
        {
            ((FrameworkElement)open.Content).Margin = new Thickness(0, 0, 133, 0);
            open.MinHeight = 110;
            var title = new TextBlock { FontSize = 16 };
            title.Inlines.Add("light");
            title.Inlines.Add(new System.Windows.Documents.Bold(new System.Windows.Documents.Run("PRO")));
            title.Inlines.Add("  →");
            var launch = new System.Windows.Controls.Button
            {
                Content = title, ToolTip = _localize("LightPro.Hint"),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(11, 6, 11, 6), Margin = new Thickness(0, 46, 15, 17),
                BorderBrush = System.Windows.Media.Brushes.CornflowerBlue
            };
            AutomationProperties.SetAutomationId(launch, id + ".LightPro");
            AutomationProperties.SetName(launch, "lightPRO · " + _localize("LightPro.Hint"));
            launch.Click += (_, _) => { OpenScenario(scenario.Id); if (IsSongClip) SongClip?.OpenLightPro(); };
            card.Children.Add(launch);
        }
        star = toggle;
        return card;
    }

    private void SetFavoriteStar(ToggleButton star, ScenarioNavigationNode scenario, bool favorite)
    {
        star.IsChecked = favorite;
        var action = _localize(favorite ? "Navigation.FavoriteRemove" : "Navigation.FavoriteAdd");
        ((ToolTip)star.ToolTip).Content = action;
        AutomationProperties.SetName(star, action + " · " + _localize(scenario.TitleKey));
    }

    private static bool IsFavoritesStorageError(Exception error) =>
        error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException;
}
