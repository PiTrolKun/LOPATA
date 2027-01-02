using AIHub.Services.Character3D;
using AIHub.Services.CharacterCards;

namespace AIHub.Controls;

internal sealed partial class ShortsControl
{
    internal bool ShapeBusy => ProjectsBusy || _previewBusy;

    internal void AcceptShape(byte[] png, string title, CardShapeOrigin origin)
    {
        RequireProjectIdle();
        // Persist temporary work before changing the active draft. Existing jobs and their
        // reference order live in their original projects, never in the new blank prompt.
        SaveProjectDraft(keepTemporary: true);
        var next = Character3DTransfer.NewShort(_projects, png, title, origin, _localize("Character3D.ShortRole"));
        ActivateProject(next, next.Workspace);
        SaveProjectDraft();
    }
}
