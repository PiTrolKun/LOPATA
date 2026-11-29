using System.Windows;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private void ApplyCutout()
    {
        if (!AllowsCanvasExpansion || !CanMarkPixels || _region is not { } region ||
            _project is not { CurrentVersion: { } source } project) return;
        _store.KeepSelectionWithoutBackground(project, source, region, T("ToolCutoutLayer"));
        ShowAccepted();
        _status.Text = T("ToolCutoutReady");
    }
}
