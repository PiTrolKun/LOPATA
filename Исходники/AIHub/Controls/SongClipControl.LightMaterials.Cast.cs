using System.Windows;
using AIHub.Services.SongClip;
using W = System.Windows.Controls;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private UIElement MaterialCastPage()
    {
        void Add()
        {
            _lightPerson = new();
            Mat.Cards.Insert(People.Count(), _lightPerson);
            LightChanged(); LightRefresh();
        }
        var cast = MS(MH(MT("CastTitle")), LightText(MT("CastHint"), 15),
            MW(MB("AddPerson", Add, true), MB("BackToVoices", () => LightGo(2))));
        var cards = People.ToArray();
        UIElement Tile(LightCard card)
        {
            var badges = string.Join(" + ", card.Parts);
            var listen = MB("Listen", () => _materialListen?.Invoke(Mat.Spans.Where(x => x.Parts.Intersect(card.Parts).Any()).ToArray(), true));
            listen.IsEnabled = Mat.Spans.Any(x => x.Parts.Intersect(card.Parts).Any());
            return Panel(MS(MG((1, MaterialPhoto(card.Files.FirstOrDefault(), 125)), (2, MS(
                MH(CardName(card)), LightText(badges.Length == 0 ? MT("NoVoice") : badges, 16, true), LightText(card.Role, 15), listen))),
                LightText(card.Keep, 14), MW(MB("ChangeLink", () => { _lightPerson = card; LightRefresh(); }),
                    MB("AddPhoto", () => _ = AttachLightPhotosAsync(card)), MB("Remove", () => RemoveCard(card)))));
        }
        for (var i = 0; i < cards.Length; i += 2)
            cast.Children.Add(MG((1, Tile(cards[i])), (1, i + 1 < cards.Length ? Tile(cards[i + 1]) : new W.Border())));
        if (cards.Length == 0) cast.Children.Add(Panel(LightText(MT("CharacterHint"))));
        return MG((5, cast), (2, Panel(MS(MaterialSongCard(), MaterialPlayer(), VoicePreview(null)))));
    }

    private UIElement VoicePreview(LightCard? card)
    {
        var related = MS(MH(MT("SongParts")));
        if (Mat.Instrumental) { related.Children.Add(LightText(MT("Instrumental"))); return related; }
        var lines = Mat.Lines(_project.Timings);
        foreach (var part in Mat.Parts)
        {
            var linked = People.FirstOrDefault(x => x.Parts.Contains(part.Id));
            var pieces = Mat.Spans.Where(x => x.Parts.Contains(part.Id)).ToArray();
            if (card != null && !card.SelectedParts.Contains(part.Id)) continue;
            related.Children.Add(LightText(part.Id + " · " + (card != null ? CardName(card) :
                linked == null ? MT("VoiceOnly") : CardName(linked)), 16, true));
            if (pieces.Length == 0) related.Children.Add(LightText(MT("NoVoiceLines"), 14));
            if (card == null) continue;
            var fragments = MS();
            foreach (var piece in pieces)
            {
                var words = string.Join(" ", lines.Where(x => x.Interval.Overlaps(piece)).Select(x => x.Text));
                fragments.Children.Add(MS(LightButton("▷ " + VoiceTime(piece), () => LightListen(piece.Start, piece.End),
                    "Materials.Listen." + part.Id), LightText(words, 14)));
            }
            var clips = ScrollMaterial(fragments);
            clips.MaxHeight = 178;
            related.Children.Add(clips);
        }
        return related;
    }

    private UIElement PartyPicker(LightCard card)
    {
        // A checkbox edits only the proposal. AdvanceMaterials commits the binding after confirmation.
        void Propose(string[] ids)
        {
            LightProRevisit.Propose(card, ids);
            LightSaveLater();
            LightRefresh();
        }
        var choices = MS(MH(MT("SongParts")));
        foreach (var part in Mat.Parts)
        {
            var linked = People.FirstOrDefault(x => x != card && x.Parts.Contains(part.Id));
            var pieces = Mat.Spans.Where(x => x.Parts.Contains(part.Id)).ToArray();
            var listen = MB("Listen", () => _materialListen?.Invoke(pieces, true), suffix: part.Id);
            listen.IsEnabled = pieces.Length > 0;
            var check = MaterialChoice(part.Id + "  " + part.Name, card.SelectedParts.Contains(part.Id), active =>
            {
                Propose(active ? [.. card.SelectedParts, part.Id] : card.SelectedParts.Where(id => id != part.Id).ToArray());
            });
            var row = MS(MG((1, check), (0, listen)));
            if (linked != null) row.Children.Add(LightText(MT("Already", CardName(linked)), 14));
            choices.Children.Add(row);
        }
        choices.Children.Add(MaterialChoice(MT("NoVoice"), card.SelectedParts.Length == 0, active =>
        {
            if (active) Propose([]);
            else LightRefresh();
        }));
        choices.Children.Add(MB("BackToVoices", () => LightGo(2)));
        return choices;
    }

    private UIElement RoleChecks(string[] keys, string value, Action<string> write, W.TextBox target)
    {
        var checkboxes = MW();
        foreach (var key in keys)
        {
            var label = MT(key);
            var check = MaterialChoice(label, value.Split(" · ").Contains(label), active =>
            {
                var set = target.Text.Split(" · ", StringSplitOptions.RemoveEmptyEntries).ToList();
                if (active && !set.Contains(label)) set.Add(label);
                if (!active) set.Remove(label);
                var text = string.Join(" · ", set);
                write(text); target.Text = text;
            });
            target.TextChanged += (_, _) => check.IsChecked = target.Text.Split(" · ").Contains(label);
            checkboxes.Children.Add(check);
        }
        return checkboxes;
    }

    private UIElement MaterialPersonEditor(LightCard card)
    {
        var role = MaterialInput("CustomRole", card.Role, x => card.Role = x, 2);
        var keep = MaterialInput("Keep", card.Keep, x => card.Keep = x, 2);
        var details = MS(MH(MT("Character")), PhotoEditor(card), LightText(MT("PersonName")),
            MaterialInput("PersonName", card.Name, x => card.Name = x), LightText(MT("InFrame"), 16, true),
            RoleChecks(["Performer", "Narrator", "Hero", "Supporting", "Look"], card.Role, x => card.Role = x, role), role,
            LightText(MT("Written"), 16, true), MaterialInput("Written", card.Target, x => card.Target = x, 2),
            MB("Delegate", () =>
            {
                if (string.IsNullOrWhiteSpace(card.Target)) card.Target = MT("NoInfo");
                if (string.IsNullOrWhiteSpace(card.Name)) card.Name = MT("Character") + " " + (Mat.Cards.IndexOf(card) + 1);
                LightChanged(); LightRefresh();
            }));
        var center = MS(Panel(PartyPicker(card)), Panel(MS(LightText(MT("Keep"), 16, true),
            RoleChecks(["Face", "Hair", "Body", "Clothing", "Accessories"], card.Keep, x => card.Keep = x, keep), keep)),
            LightLayerEditor(card), Panel(EventEditor(card)));
        var side = Panel(MS(MaterialSongCard(), MaterialPlayer(), VoicePreview(card), MB("Remove", () => RemoveCard(card))));
        return MS(MH(MT("CastCard")), MG((4, Panel(details)), (4, center), (3, side)));
    }
}
