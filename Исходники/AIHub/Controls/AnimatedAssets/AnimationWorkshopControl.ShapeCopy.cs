using System.Security.Cryptography;
using AIHub.Services.CharacterCards;

namespace AIHub.Controls.AnimatedAssets;

internal sealed partial class AnimationWorkshopControl
{
    internal bool CanOpenShapeCopy => !_running && Pending is null;

    internal async Task<bool> OpenShapeCopyAsync(byte[] png, CardShapeOrigin origin)
    {
        if (!CanOpenShapeCopy || !origin.IsValid ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(png)), origin.ImageSha256, StringComparison.OrdinalIgnoreCase))
            return false;
        _running = true;
        _saveTimer.Stop();
        BuildPage();
        try
        {
            // Checkpoint the old draft first, exactly as with the workshop's New project command.
            await StartNewProjectAsync();
            _project.Purpose = "decoration";
            SetReference(png, null);
            _project.ShapeOrigin = origin;
            _project.ReferenceIsEmoji = false;
            Start(quick: false);
            await CheckpointAsync();
            _status = string.Format(_localize("Character3D.Link"), origin.ProjectId, origin.VersionId);
            return true;
        }
        finally
        {
            _running = false;
            BuildPage();
        }
    }
}
