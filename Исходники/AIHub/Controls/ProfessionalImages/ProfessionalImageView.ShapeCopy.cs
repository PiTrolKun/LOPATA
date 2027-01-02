using AIHub.Services.CharacterCards;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    internal bool CanOpenShapeCopy => CanLeave() && Pending is null && !_sceneRefinement;

    internal bool OpenShapeCopy(string name, byte[] png, CardShapeOrigin origin)
    {
        if (!CanOpenShapeCopy) return false;
        var copy = _store.CreateShapeCopy(name, _project?.ModelId ?? ProfessionalImageExecutor.Profiles[0], png, origin);
        SetProject(copy);
        _status.Text = string.Format(_localize("Character3D.Link"), origin.ProjectId, origin.VersionId);
        return true;
    }
}
