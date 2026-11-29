using AIHub.Controls.ProfessionalImages;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.VisualScenario;

namespace AIHub.Controls;

public sealed partial class ScenarioNavigationControl
{
    private ProfessionalImagePreparationControl? _professionalImagePreparation;
    internal ProfessionalImageView? ProfessionalImageWorkspace { get; private set; }
    internal bool IsProfessionalImage =>
        ProfessionalImageWorkspace is not null && ReferenceEquals(Content, ProfessionalImageWorkspace);
    internal bool IsProfessionalImagePreparation =>
        _professionalImagePreparation is not null && ReferenceEquals(Content, _professionalImagePreparation);

    internal void ShowProfessionalImagePreparation(Func<string?> metadataAuthor, Func<VisualComponents> components,
        IEnumerable<ProfessionalImagePreparationItem> items)
    {
        if (IsProfessionalImagePreparation || IsProfessionalImage) return;
        var page = new ProfessionalImagePreparationControl(_localize, items);
        page.ContinueRequested += () =>
        {
            if (ReferenceEquals(Content, page)) ShowProfessionalImage(metadataAuthor, components);
        };
        _professionalImagePreparation = page;
        Content = page;
        StateChanged?.Invoke();
    }

    internal void ShowProfessionalImage(Func<string?> metadataAuthor, Func<VisualComponents> components)
    {
        LeaveProfessionalImagePreparation();
        if (ProfessionalImageWorkspace is null)
        {
            ProfessionalImageWorkspace = new ProfessionalImageView(_localize, metadataAuthor, components);
            ProfessionalImageWorkspace.BackRequested += () => GoBack();
        }
        SelectedDirectionId = ScenarioNavigationCatalog.Creation;
        Content = ProfessionalImageWorkspace;
        StateChanged?.Invoke();
    }

    private bool LeaveProfessionalImage()
    {
        LeaveProfessionalImagePreparation();
        if (!IsProfessionalImage) return true;
        if (!ProfessionalImageWorkspace!.CanLeave()) return false;
        Content = null;
        return true;
    }

    private void LeaveProfessionalImagePreparation()
    {
        if (_professionalImagePreparation is null) return;
        _professionalImagePreparation.Cancel();
        if (IsProfessionalImagePreparation) Content = null;
        _professionalImagePreparation = null;
    }
}
