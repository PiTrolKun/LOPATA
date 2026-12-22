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
