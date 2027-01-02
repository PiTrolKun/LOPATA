using System.Windows;
using AIHub.Controls.ProfessionalImages;
using AIHub.Services;
using AIHub.Services.Character3D;
using AIHub.Services.CharacterCards;
using AIHub.Services.Shorts;
using AIHub.Services.SongClip;

namespace AIHub;

public partial class MainWindow
{
    private void OpenCharacter3D()
    {
        if (OwnedWindows.OfType<Character3DWindow>().FirstOrDefault() is { } editor)
        {
            if (!editor.IsVisible) editor.Show();
            if (editor.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(editor);
            editor.Activate();
            return;
        }
        new Character3DWindow { Owner = this, Resources = Resources, Icon = Icon, FontFamily = FontFamily }.Show();
    }

    internal string Character3DText(string key) => L(key);

    internal ShapeDestination ShapeDestination(string target, string title)
    {
        var navigation = ScenarioNavigationPage;
        var professional = target == "professional";
        var clip = target is "song_clip" or "lightpro";
        if (_backgroundOperations?.BlocksNewWork == true || !navigation.IsVisible ||
            navigation.IsCollage || navigation.IsProfessionalImagePreparation ||
            navigation.RecoveryScenarioId is not null && !(clip ? navigation.IsSongClip : professional ? navigation.IsProfessionalImage : navigation.IsShorts))
            return new(title, [], 0, "Character3D.Busy");
        if (clip) return new(title, [], SongClipReferences.MaximumCount - 1,
            navigation.SongClip?.ShapeBusy == true ? "Character3D.ClipBusy" : null);
        if (!professional)
            return new(title, [], ShortsJob.DescriptionImageLimit, navigation.Shorts?.ShapeBusy == true ? "Character3D.Busy" : null);
        var workspace = navigation.ProfessionalImageWorkspace;
        if (workspace is not null) return workspace.PlanShape(title);
        var store = ProfessionalImageView.CreateStore();
        return ProfessionalImageView.PlanUnopened(store, store.Current(), title, L);
    }

    internal bool ShowShapeReference(string target, string title, string pngPath, byte[] png,
        CardShapeOrigin origin, ShapeDestination accepted)
    {
        // A modal confirmation can yield to another operation. Recheck the destination and inputs.
        if (!ShapeDestination(target, title).SameTarget(accepted)) return false;
        var navigation = ScenarioNavigationPage;
        if (target is "song_clip" or "lightpro")
        {
            if (!navigation.IsSongClip) navigation.OpenScenario(ScenarioNavigationCatalog.SongClip, prepareShorts: false);
            return navigation.IsSongClip && navigation.SongClip is { ShapeBusy: false } clip &&
                clip.AcceptShape(png, title, origin, target == "lightpro");
        }
        if (target == "shorts")
        {
            if (!navigation.IsShorts) navigation.OpenScenario(ScenarioNavigationCatalog.Shorts, prepareShorts: false);
            if (!navigation.IsShorts || navigation.Shorts is not { ShapeBusy: false } shorts) return false;
            ConfigureShorts(shorts);
            shorts.AcceptShape(png, title, origin);
            return true;
        }
        if (!navigation.IsProfessionalImage)
            navigation.OpenScenario(ScenarioNavigationCatalog.ProfessionalImage, prepareShorts: false,
                openProfessionalImageResult: () => navigation.ShowProfessionalImage(() => _userProfile.DisplayName, ProfessionalImageComponents));
        return navigation.IsProfessionalImage &&
            navigation.ProfessionalImageWorkspace!.AcceptShape(pngPath, title, origin, accepted);
    }

    internal bool TryShowShapeWardrobe(string id)
    {
        var navigation = ScenarioNavigationPage;
        if (_backgroundOperations?.BlocksNewWork == true || navigation.CardsWorkspace?.UsingModels == true ||
            !navigation.IsVisible || navigation.IsCollage || navigation.IsProfessionalImagePreparation ||
            navigation.RecoveryScenarioId is not null && !navigation.IsCharacterCards)
            return false;
        try
        {
            return RevealCharacterCards().ShowShapeWardrobe(id);
        }
        catch (InvalidOperationException ex) when (ex.Message == "Cards.CannotOpen") { return false; }
    }
}
