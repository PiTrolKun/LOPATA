using System.IO;
using AIHub.Services.Characters;

namespace AIHub.Services.ExternalAgents;

internal static partial class AgentProjects
{
    private sealed record CharacterDraft(string CharacterId, string[]? AdditionalImageIds = null)
    {
        internal CharacterSelection Resolve()
        {
            var card = CharacterLibrary.Default.Load(CharacterId);
            var requested = AdditionalImageIds ?? [];
            var images = card.Additional.Where(image => requested.Contains(image.Id, StringComparer.Ordinal)).ToArray();
            if (images.Length != requested.Length)
                throw new InvalidDataException("Each additionalImageIds entry must identify a distinct additional image in the selected character.");
            return new(card, [card.Main, .. images]);
        }
    }

    private static Func<string, string> CharacterLocale() => LocalizationService.ForCurrentInterface().T;

    private static CharacterSelection ResolveCharacter(CharacterDraft? draft) =>
        (draft ?? throw new InvalidDataException("characters must contain objects.")).Resolve();
}
