using System.IO;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    private IEnumerable<int> LayerPhotos()
    {
        var files = Materials.Cards.SelectMany(c => c.Wardrobe)
            .Select(g => g.File).Where(file => file.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Pictures.Select((p, i) => (p.File, number: i + 1)).Where(p => files.Contains(p.File)).Select(p => p.number);
    }

    private static bool SameWearers(LightBeat a, LightBeat b, LightProduction state) =>
        (state.Wardrobe ?? []).All(w => (a.VisibleOwners?.Contains(w.Card) == true)
            == (b.VisibleOwners?.Contains(w.Card) == true));

    private Frame WithWardrobe(LightProduction state, Frame frame)
    {
        if (state.Wardrobe is not { Length: > 0 }) return frame;
        var pictures = Pictures;
        var photos = frame.Photos.Except(LayerPhotos()).ToHashSet();
        var garments = new List<string>();
        var slot = frame.Slot;
        foreach (var group in LightWardrobe.In(state, slot.StartSeconds, slot.EndSeconds).GroupBy(v => v.Card))
        {
            if (group.Key < 1 || group.Key > Materials.Cards.Count) throw Mismatch();
            var card = Materials.Cards[group.Key - 1];
            var source = photos.FirstOrDefault(i => card.Files.Contains(pictures[i - 1].File, StringComparer.OrdinalIgnoreCase));
            var actor = frame.Actors.FirstOrDefault(a => a.Card == group.Key);
            if (source == 0 && actor == null && (card.Files.Length != 0 ||
                !frame.Beats.Any(b => b.VisibleOwners?.Contains(group.Key) == true))) continue;
            var subject = source != 0 ? Subject(source) : actor?.Description
                ?? (EnglishText(card.Name) && card.Name.Length > 0 ? card.Name : "The wearer");
            foreach (var v in group)
            {
                if (v.Reference != 0)
                {
                    if (v.Reference < 1 || v.Reference > pictures.Length ||
                        !card.Wardrobe.Any(w => w.File == pictures[v.Reference - 1].File)) throw Mismatch();
                    photos.Add(v.Reference);
                }
                var instruction = v.Instruction(subject, Board.Snap(slot.StartSeconds));
                if (v.Reference != 0)
                    instruction += $". Use {Subject(v.Reference)} for the {v.Item} worn by {subject} only. Ignore any other person or setting in that reference";
                garments.Add(instruction);
            }
        }
        if (photos.Count > SongClipReferences.MaximumCount) throw new InvalidDataException("LightPro.Detail.NoRoom");
        return frame with
        {
            Photos = photos.Order().ToArray(),
            Clothing = garments.ToArray(),
            Context = frame.Context with { State = frame.Context.State.Where(f =>
                !LightWardrobe.Owns(state, Materials, pictures, f.Entity, f.Property)).ToArray() }
        };
    }
}
