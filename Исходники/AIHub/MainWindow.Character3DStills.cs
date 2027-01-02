using AIHub.Services;
using AIHub.Services.Character3D;
using AIHub.Services.CharacterCards;

namespace AIHub;

public partial class MainWindow
{
    internal void PickCharacter3DPose()
    {
        if (GenerationPage.IsVisible && GenerationPage.CanTakeShapePose) OpenCharacter3D();
    }

    internal ShapeDestination PlanStill(string target, string title)
    {
        var navigation = ScenarioNavigationPage;
        var busy = new ShapeDestination(title, [], 0, "Character3D.Busy");
        if (_backgroundOperations?.BlocksNewWork == true || ImageLayersExitPending) return busy;
        if (target == "simple") return GenerationPage.PlanShapePose(title);
        if (!navigation.IsVisible || navigation.IsCollage || navigation.IsProfessionalImagePreparation ||
            navigation.IsAnimatedAssetsPreparation) return busy;

        // Only take over navigation from the catalogue or the same workspace.
        if (target == "editor" && (navigation.RecoveryScenarioId is null || navigation.IsProfessionalImage) &&
            navigation.ProfessionalImageWorkspace?.CanOpenShapeCopy != false) return new(title, [], 1);
        if (target == "assets" && (navigation.RecoveryScenarioId is null || navigation.IsAnimatedAssets) &&
            _animationWorkshop?.CanOpenShapeCopy != false) return new(title, [], 1);
        return busy;
    }

    internal async Task<bool> OpenStillAsync(string target, string title, string pngPath, byte[] png,
        CardShapeOrigin origin, ShapeDestination accepted)
    {
        if (!PlanStill(target, title).SameTarget(accepted)) return false;
        if (target == "simple")
            return await GenerationPage.AttachShapePoseAsync(pngPath, title, origin, accepted);
        var navigation = ScenarioNavigationPage;
        if (target == "editor")
        {
            if (!navigation.IsProfessionalImage)
                navigation.OpenScenario(ScenarioNavigationCatalog.ProfessionalImage, prepareShorts: false,
                    openProfessionalImageResult: () => navigation.ShowProfessionalImage(
                        () => _userProfile.DisplayName, ProfessionalImageComponents));
            return navigation.IsProfessionalImage &&
                navigation.ProfessionalImageWorkspace?.OpenShapeCopy(title, png, origin) == true;
        }
        if (target != "assets") return false;
        var workshop = ShowAnimatedAssets();
        return navigation.IsAnimatedAssets && await workshop.OpenShapeCopyAsync(png, origin);
    }
}
