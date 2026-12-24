using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Controls.ProfessionalImages;

internal sealed record ProfessionalImagePromptInput(string ModelName, int Characters, bool IsSubmitted)
{
    internal static ProfessionalImagePromptInput? ForJob(BackgroundOperationState? operation)
    {
        if (operation is not { Kind: ProfessionalImageExecutor.BackgroundKind } ||
            operation.Input.ValueKind != JsonValueKind.Object ||
            !operation.Input.TryGetProperty(nameof(ProfessionalImageJob.ModelId), out var model) ||
            model.ValueKind != JsonValueKind.String || model.GetString() is not { } modelId ||
            !ProfessionalImageExecutor.Profiles.Contains(modelId) ||
            !operation.Input.TryGetProperty(nameof(ProfessionalImageJob.Prompt), out var prompt) ||
            prompt.ValueKind != JsonValueKind.String || prompt.GetString() is not { } text)
            return null;

        return new(ImageGenerationCatalog.DisplayName(modelId), text.Length, true);
    }
}

internal sealed partial class ProfessionalImageView
{
    internal event Action? PromptInputChanged;
    internal ProfessionalImagePromptInput? PromptInput { get; private set; }

    private void RefreshPromptInput()
    {
        var next = ProfessionalImagePromptInput.ForJob(Pending);
        if (next is null && _project is { } project)
        {
            var model = ObjectPlacementIsDraft ? EffectiveModel(project, MoveObjectModelKey) : EffectiveModel(project, ToolOperation);
            if (ProfessionalImageExecutor.Profiles.Contains(model))
                next = new(ImageGenerationCatalog.DisplayName(model), _prompt.Text.Trim().Length, false);
        }
        if (next == PromptInput) return;
        PromptInput = next;
        PromptInputChanged?.Invoke();
    }
}
