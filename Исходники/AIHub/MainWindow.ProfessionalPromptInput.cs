using AIHub.Controls.ProfessionalImages;
using AIHub.Models;
using AIHub.Services;
using System.Windows.Automation;

namespace AIHub;

public partial class MainWindow
{
    private ProfessionalImageView? _professionalPromptWorkspace;

    private void RefreshProfessionalPromptInput()
    {
        var active = ScenarioNavigationPage is { IsProfessionalImage: true, IsVisible: true }
            ? ScenarioNavigationPage.ProfessionalImageWorkspace : null;
        if (!ReferenceEquals(active, _professionalPromptWorkspace))
        {
            if (_professionalPromptWorkspace is not null)
                _professionalPromptWorkspace.PromptInputChanged -= RefreshUniversalMemoryIndicator;
            _professionalPromptWorkspace = active;
            if (active is not null)
                active.PromptInputChanged += RefreshUniversalMemoryIndicator;
        }
        RefreshUniversalMemoryIndicator();
    }

    private bool ShowProfessionalPromptInput()
    {
        if (_professionalPromptWorkspace?.PromptInput is not { } input) return false;
        var limit = ImageGenerationCatalog.PromptLengthLimit;
        UpdateCoreMemoryIndicator(new CoreMemoryStatus { IsActive = true, UsedUnits = input.Characters, LimitUnits = limit });
        CoreMemoryTrimButton.IsEnabled = false;

        var label = L("CoreMemory.QwenPromptInputName");
        var tooltip = string.Format(L(input.IsSubmitted ? "CoreMemory.QwenPromptInputSent" : "CoreMemory.QwenPromptInputDraft"),
            input.ModelName, input.Characters, limit);
        tooltip += "\n" + L("CoreMemory.QwenPromptInputLimit");
        CoreMemoryIndicatorPanel.ToolTip = tooltip;
        AutomationProperties.SetName(CoreMemoryTrimButton, label);
        AutomationProperties.SetHelpText(CoreMemoryTrimButton, tooltip);
        AutomationProperties.SetName(CoreMemoryProgressBar, tooltip);
        return true;
    }
}
