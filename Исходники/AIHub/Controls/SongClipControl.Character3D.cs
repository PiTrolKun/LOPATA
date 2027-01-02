using System.IO;
using System.Security.Cryptography;
using AIHub.Services.CharacterCards;
using AIHub.Services.SongClip;
using Lopata.Updates;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    internal static bool CanOpenLightDraft(SongClipProject project) => project.LightPro != null &&
        (project.Song.Length > 0 || project.LightPro.Materials.Cards.Any(card => card.Files.Length > 0));

    // lightPRO can hold unsaved work before a song is attached. Never displace it.
    internal bool ShapeBusy => _busy || _loading || _openingScreenwriter || _screenwriter != null ||
        _ultraChecking != null || _generationAttempt != null || _lightHost != null ||
        _lightWorking || _materialImport || _lightLaunching || OwnOperation || _project.PendingAttemptId.Length > 0;

    internal bool AcceptShape(byte[] png, string title, CardShapeOrigin origin, bool light)
    {
        if (ShapeBusy || !origin.IsValid || origin.ImageSha256 != Convert.ToHexString(SHA256.HashData(png)) ||
            !Checkpoint()) return false;
        var draft = SongClipProject.CreateDraft();
        draft.Name = title;
        var file = $"attachments/3d-{origin.ProjectId}-{origin.VersionId}.png";
        var card = new LightCard { Category = "composition", Name = "3D", Role = _l("Character3D.ShortRole"), Files = [file] };
        var reference = SongClipDirectionReference.Create(file, $"{card.Name} · {card.Role}",
            new SongClipDirectionCard { EntityId = card.Id, Name = card.Name, Category = "staging", Role = "none" });
        draft.Reference = file;
        draft.References = [reference];
        if (SongClipReferences.For(draft).Length + 1 > SongClipReferences.MaximumCount) return false;
        if (light)
        {
            draft.LightPro = new();
            draft.LightPro.Materials.Cards.Add(card);
        }
        var path = _store.Resolve(draft.Id, file);
        SafeUpdatePath.RejectLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) output.Write(png);
        _store.Save(draft);
        if (light)
        {
            OpenLightProDraft(draft);
            if (_lightHost == null || _project != draft) return false;
            _store.Save(draft);
        }
        else
        {
            ReleaseWorkspacePreview();
            _project = draft;
            LoadFields();
        }
        return true;
    }
}
