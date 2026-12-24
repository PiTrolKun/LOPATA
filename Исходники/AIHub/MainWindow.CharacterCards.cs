using System.Windows;
using System.Windows.Automation;
using AIHub.Controls;
using AIHub.Controls.CharacterCards;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.VisualScenario;

namespace AIHub;

public partial class MainWindow
{
    private CharacterCardsControl ConfigureCharacterCards()
    {
        if (ScenarioNavigationPage.CardsWorkspace is { } current) return current;
        var cards = new CharacterCardsControl(L,
            () => new VisualComponents(_storageSettings, _appSettings.ModelDownloads.MaximumParallelConnections,
                new DelegateModelUsageGuard(IsManagedModelActive)),
            () => _userProfile.DisplayName)
        {
            LanguageCode = () => _localizationService.CurrentLanguageCode
        };
        cards.ContextChanged += RefreshUniversalMemoryIndicator;
        return cards;
    }

    private CharacterCardsControl RevealCharacterCards()
    {
        ShowBackgroundScenarioPage(WorkStartPage);
        foreach (var page in new FrameworkElement[] { FinancialPage, CapturePage, GenerationPage,
            ImageUtilityPage, MusicPage, VectorPage, RagBooksPageHost }) page.Visibility = Visibility.Collapsed;
        ScenarioNavigationPage.Visibility = Visibility.Visible;
        if (!ScenarioNavigationPage.IsCharacterCards)
            ScenarioNavigationPage.OpenScenario(ScenarioNavigationCatalog.CharacterCards, prepareShorts: false);
        if (!ScenarioNavigationPage.IsCharacterCards || ScenarioNavigationPage.CardsWorkspace is not { } cards)
            throw new InvalidOperationException("Cards.CannotOpen");
        return cards;
    }

    private bool ShowCardsContext()
    {
        if (ScenarioNavigationPage.CardsWorkspace is not { IsVisible: true, InWardrobe: true } cards) return false;
        var meter = cards.Meter;
        var label = L("Cards.Memory");
        var description = label + " · " + LiteraryContextWindowParts.Meter(meter, L);
        UpdateCoreMemoryIndicator(meter is null ? CoreMemoryStatus.Inactive() : new()
        {
            IsActive = true, UsedUnits = meter.Input, LimitUnits = meter.Available, HasCompressedSummary = cards.HasSummary
        });
        CoreMemoryTrimButton.IsEnabled = cards.CanManageContext;
        CoreMemoryIndicatorPanel.ToolTip = description;
        AutomationProperties.SetName(CoreMemoryTrimButton, label);
        AutomationProperties.SetHelpText(CoreMemoryTrimButton, description);
        AutomationProperties.SetName(CoreMemoryProgressBar, description);
        return true;
    }
}
