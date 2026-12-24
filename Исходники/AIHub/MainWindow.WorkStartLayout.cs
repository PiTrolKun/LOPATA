using System.Windows;

namespace AIHub;

public partial class MainWindow
{
    private void RefreshWorkStartWorkspaceLayout()
    {
        // Local visibility preserves the selected workspace layout while the window is hidden.
        var useWorkspaceLayout = _soundWorkshop is not null || ImageUtilityPage.Visibility == Visibility.Visible ||
            (ScenarioNavigationPage.Visibility == Visibility.Visible && (ScenarioNavigationPage.IsSongClip ||
                ScenarioNavigationPage.IsLivingArcade || ScenarioNavigationPage.IsOneC || ScenarioNavigationPage.IsGameSounds
                || ScenarioNavigationPage.IsCharacterCards || ScenarioNavigationPage.IsVisualScenario || ScenarioNavigationPage.IsVisualConstructor || ScenarioNavigationPage.IsAnimatedAssets
                || ScenarioNavigationPage.IsImageLayers || ScenarioNavigationPage.IsProfessionalImage
                || ScenarioNavigationPage.IsCharacterKnowledge || ScenarioNavigationPage.IsCollage || ScenarioNavigationPage.HasThrowingGamesNavigation));
        if (ScenarioNavigationPage.Visibility == Visibility.Visible && ScenarioNavigationPage.IsLetItOutChat)
        {
            WorkStartPage.MaxWidth = double.PositiveInfinity;
            var pageMargin = (Thickness)FindResource("UiPageMargin");
            WorkStartPage.Margin = new Thickness(pageMargin.Left, pageMargin.Top, pageMargin.Right, 8);
        }
        else if (useWorkspaceLayout)
        {
            WorkStartPage.MaxWidth = double.PositiveInfinity;
            WorkStartPage.Margin = new Thickness(18, 16, 18, 16);
        }
        else
        {
            WorkStartPage.SetResourceReference(MaxWidthProperty, "UiMainContentMaxWidth");
            WorkStartPage.SetResourceReference(MarginProperty, "UiPageMargin");
        }
    }
}
