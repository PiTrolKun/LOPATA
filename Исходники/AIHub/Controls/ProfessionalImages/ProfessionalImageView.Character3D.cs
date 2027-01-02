using AIHub.Services.Character3D;
using AIHub.Services.CharacterCards;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.VisualScenario;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    internal static ShapeDestination PlanUnopened(ProfessionalImageStore store, ProfessionalImageProject? project,
        string title, Func<string, string> l)
    {
        var operation = project?.CurrentVersion is null ? ProfessionalImageOperation.Generate : ProfessionalImageOperation.Edit;
        var model = project is null ? ProfessionalImageExecutor.Profiles[0] : EffectiveModel(project, operation.ToString());
        return ShapePlan(store, project, operation, title, model, l);
    }

    private static ShapeDestination ShapePlan(ProfessionalImageStore store, ProfessionalImageProject? project,
        ProfessionalImageOperation operation, string title, string model, Func<string, string> l)
    {
        var inputs = new List<string>();
        if (operation == ProfessionalImageOperation.Edit && project?.CurrentVersion is { } version)
        {
            inputs.Add(l("Character3D.BasisSlot"));
            if (project.Appearance is { } anchor && store.GetLineage(project, version).Any(step => step.Id == anchor.VersionId))
                inputs.Add(l("Character3D.IdentitySlot"));
        }
        if (project is not null) inputs.AddRange(project.References.Select(reference => reference.Name));
        return new(project?.Name ?? title, [.. inputs], VisualComponents.ImageLimit(model),
            project?.References.Any(r => r.Role == "staging") == true ? "Character3D.ExistingPose" : null,
            project?.Id, project?.Document.Revision ?? 0);
    }

    internal ShapeDestination PlanShape(string title)
    {
        if (!CanLeave() || Pending is not null || _sceneRefinement || !ToolUsesModel)
            return new(title, [], 0, "Character3D.Busy");
        return _project is null ? PlanUnopened(_store, null, title, _localize) :
            ShapePlan(_store, _project, ToolOperation, title, EffectiveModel(_project, ToolOperation), _localize);
    }

    internal bool AcceptShape(string pngPath, string name, CardShapeOrigin origin, ShapeDestination accepted)
    {
        if (!PlanShape(name).SameTarget(accepted)) return false;
        var project = _project ?? _store.Create(name, ProfessionalImageExecutor.Profiles[0]);
        Character3DTransfer.AddStaging(_store, project, pngPath, _localize("Character3D.Pose"), origin);
        if (_project is null) SetProject(project);
        _status.Text = _localize("Character3D.ReferenceAdded");
        UpdateCommands();
        return true;
    }
}
