using System.IO;
using AIHub.Services.CharacterCards;
using AIHub.Services.Characters;

namespace AIHub.Services.ExternalAgents;

internal static partial class AgentProjects
{
    private sealed class CharacterCardDraft : Draft
    {
        public required int Age { get; init; }
        public string Gender { get; init; } = "female";
        private bool? _beige;
        public bool Beige { get => _beige ?? Gender == "male"; init => _beige = value; }

        internal override object Create(Scenario scenario) =>
            InLibrary(scenario, CardDrafts.Create(Title, Age, Beige, DestinationDirectory, Gender switch
            {
                "female" => CardGender.Female,
                "male" => CardGender.Male,
                _ => throw new InvalidDataException("gender must be female or male.")
            }).Id);
    }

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
