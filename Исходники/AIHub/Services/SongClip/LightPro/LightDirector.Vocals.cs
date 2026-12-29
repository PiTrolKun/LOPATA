using System.IO;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    // Staging sometimes repeats "sings" from the brief. Keep the physical
    // performance, but reserve the singing instruction for the exact local cues.
    internal static string UntimedAction(string text) => Regex.Replace(text, @"\bsing(s|ing)?\b",
        match => (char.IsUpper(match.Value[0]) ? "Perform" : "perform") + match.Groups[1].Value,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private int[] RequiredVocalCards(double start, double end)
    {
        if (draft.VocalPolicy == null) return [];
        var parts = Vocals(start, end).Where(v => v.Confirmed).SelectMany(v => v.Parts).Distinct().ToArray();
        if (parts.Length == 0) return [];
        if (parts.Any(id => !Materials.Cards.Any(c => c.Parts.Contains(id))))
            throw new InvalidDataException("LightPro.Vocal.Unlinked");
        return Materials.Cards.Select((c, i) => (c, i)).Where(x => x.c.Parts.Intersect(parts).Any())
            .Select(x => x.i + 1).ToArray();
    }

    private SongClipLyricCue[]? _refrains;
    private Frame WithVocalists(Frame frame)
    {
        var slot = frame.Slot;
        var required = RequiredVocalCards(slot.StartSeconds, slot.EndSeconds);
        if (required.Length == 0) return frame;
        var pictures = Pictures;
        var photos = frame.Photos.ToHashSet();
        var subjects = new List<string>();
        var names = new List<string>();
        foreach (var number in required)
        {
            var card = Materials.Cards[number - 1];
            var images = Enumerable.Range(1, pictures.Length).Where(i => pictures[i - 1].Kind == "performer"
                && card.Files.Contains(pictures[i - 1].File, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (images.Length > 0)
            {
                int image = images.FirstOrDefault(photos.Contains, images[0]);
                photos.Add(image);
                subjects.Add(Subject(image));
            }
            else if (frame.Actors.FirstOrDefault(a => a.Card == number) is { } actor)
                subjects.Add(actor.Description.TrimEnd('.', ' '));
            else throw new InvalidDataException("LightPro.Vocal.Unlinked");
            names.Add(string.IsNullOrWhiteSpace(card.Name) ? string.Join(" + ", card.Parts) : card.Name.Trim());
        }
        if (photos.Count > SongClipReferences.MaximumCount) throw new InvalidDataException("LightPro.Vocal.NoRoom");

        return frame with
        {
            Photos = photos.Order().ToArray(), Vocalists = string.Join(" and ", subjects),
            VocalNames = string.Join(", ", names), VocalView = VocalView(slot.StartSeconds, slot.EndSeconds)
        };
    }

    private string VocalView(double start, double end)
    {
        if (draft.VocalPolicy is not { } policy) return "";
        var closer = policy.Closer && (_refrains ??= LightVocalPolicy.Refrains(SongClipVisualProtocol.Source(attempt)))
            .Any(c => c.StartSeconds < end && (c.StartSeconds >= start || c.EndSeconds > start));
        return closer ? "closer" : policy.Placement;
    }

    // The operator may have proposed an insert even though the approved brief
    // requires an unobstructed view. Reframe the same action, preserving the cut.
    private LightCamera VocalCamera(Frame frame, LightCamera camera)
    {
        if (frame.VocalView == "") return camera;
        var closer = frame.VocalView == "closer";
        var background = frame.VocalView == "background";
        var subject = frame.Vocalists;
        var focus = closer && draft.VocalPolicy?.Placement == "background"
            ? $"Use a long lens through the foreground action to frame {subject} in close-up, lips in sharp focus."
            : closer ? $"Frame {subject} in close-up with clear lips and the story action visible in depth."
            : background ? $"Keep {subject} clearly visible in the background with the face and lips in deep focus."
            : $"Keep the face and lips of {subject} clearly visible throughout the vocal.";
        if (camera.Focus == focus && camera.VocalFace == true) return camera;
        // A tracking shot or a pan can follow the action and keep the singer in view.
        // Pulling away from the face or zooming into a prop cannot do both.
        var incompatible = SongClipScoreRender.HidesMouth(camera.Motion)
            || Regex.IsMatch(camera.Motion,
                @"\b(?:macro|extreme close[- ]?up|zooms?|push(?:es)? in|pulls? (?:out|back)|only|out of frame|silhouette|out of focus)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var summary = l(closer ? "LightPro.Vocal.Near" : background ? "LightPro.Vocal.Behind" : "LightPro.Vocal.Face");
        var preserve = !incompatible && camera.VocalFace == true && FramesFace(camera)
            && (!closer || camera.ShotSize == "close_up") && (!background || camera.ShotSize != "close_up");
        return camera with
        {
            ShotSize = closer ? "close_up" : background && camera.ShotSize == "close_up" ? "medium" : camera.ShotSize,
            CameraAngle = incompatible ? "eye_level" : camera.CameraAngle, VocalFace = true,
            Motion = incompatible ? "Follow the action while keeping the vocalist in view." : camera.Motion,
            Focus = focus,
            Summary = (preserve ? camera.Summary + " " : "") + frame.VocalNames + " · " + summary
        };
    }

    private void CheckVocalCommand(Frame frame, string prompt)
    {
        if (frame.VocalView == "") return;
        var expected = VoiceText(Materials, Pictures, frame.Photos,
            Vocals(frame.Slot.StartSeconds, frame.Slot.EndSeconds), frame.Actors);
        if (VoiceMode(expected) != "directed" || !prompt.Contains(expected, StringComparison.Ordinal)
            || SongClipScoreRender.HidesMouth(prompt) || prompt.Contains("performer-free B-roll", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("LightPro.Vocal.Conflict");
    }
}
