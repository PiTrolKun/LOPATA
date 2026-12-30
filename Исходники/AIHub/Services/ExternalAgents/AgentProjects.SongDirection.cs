using System.IO;
using AIHub.Services.SongClip;

namespace AIHub.Services.ExternalAgents;

internal static partial class AgentProjects
{
    // Agent input cannot supply a model observation, its provenance or an identity from another project.
    internal sealed class SongCharacterDirection
    {
        // Match the reference editor when the agent omits characterDirections.
        internal static SongCharacterDirection Default { get; } = new() { Role = "leadVocal", CanSing = true };

        public string Category { get; init; } = "performer";
        public string Layout { get; init; } = "single";
        public string Fidelity { get; init; } = "recognizable";
        public string Role { get; init; } = "none";
        public string Gender { get; init; } = "unspecified";
        public string? GroupPart { get; init; }
        public int? PortraitCharacter { get; init; }
        public string? PortraitPart { get; init; }
        public Dictionary<string, string>? Traits { get; init; }
        public int? Views { get; init; }
        public int? Subjects { get; init; }
        public string Name { get; init; } = "";
        public string Age { get; init; } = "";
        public string Description { get; init; } = "";
        public string CountInFrame { get; init; } = "";
        public string Appearances { get; init; } = "";
        public string Rules { get; init; } = "";
        public string Notes { get; init; } = "";
        public bool Lead { get; init; }
        public bool CanSing { get; init; }
        public bool CanSpeak { get; init; }
        public bool CanPlay { get; init; }
        public bool CanDance { get; init; }
        public bool CanDuplicate { get; init; }

        internal static void LinkPortraits(SongCharacterDirection[] cards, SongClipReference[] images,
            IReadOnlyList<int> starts, Func<int, string> hash)
        {
            for (var i = 0; i < cards.Length; ++i)
            {
                var card = cards[i];
                if (card.PortraitCharacter is null && card.PortraitPart is null) continue;
                if (card.PortraitCharacter is not int peer || peer < 1 || peer > cards.Length || peer == i + 1
                    || card.Layout != "group" || card.PortraitPart is null || card.GroupPart is null
                    || card.PortraitPart == card.GroupPart || card.CanDuplicate
                    || card.CountInFrame?.Trim() is not ("" or "1") || cards[peer - 1].Layout == "group"
                    || (i + 1 < starts.Count ? starts[i + 1] : images.Length) != starts[i] + 1)
                    throw new InvalidDataException("A linked group photo needs one selected groupPart and a different portraitPart with its own portraitCharacter.");
                var group = starts[i];
                var portrait = starts[peer - 1];
                images[group] = SongClipCast.Link(images[group], images[portrait], card.PortraitPart,
                    card.GroupPart, card.Name, true, hash(group), hash(portrait));
            }
        }

        internal void Apply(SongClipReference[] images, int first)
        {
            if (first >= images.Length) throw new InvalidDataException("Duplicate character images.");
            var id = Guid.NewGuid().ToString("N");
            for (var i = first; i < images.Length; i++)
            {
                var source = images[i];
                var description = string.IsNullOrWhiteSpace(Description) ? source.Description : Description;
                images[i] = SongClipDirectionReference.Create(source.File, description, new()
                {
                    EntityId = id, Category = Category, Layout = Layout, Fidelity = Fidelity, Role = Role, Gender = Gender,
                    GroupPart = GroupPart, Traits = SongClipDirectionTraits.From(Traits),
                    Views = Views, Subjects = Subjects, Name = Name, Age = Age, CountInFrame = CountInFrame,
                    Appearances = Appearances, Rules = Rules, Notes = Notes, Lead = Lead, CanSing = CanSing,
                    CanSpeak = CanSpeak, CanPlay = CanPlay, CanDance = CanDance, CanDuplicate = CanDuplicate
                }) with { CharacterId = source.CharacterId, CharacterImageId = source.CharacterImageId };
            }
        }
    }
}
