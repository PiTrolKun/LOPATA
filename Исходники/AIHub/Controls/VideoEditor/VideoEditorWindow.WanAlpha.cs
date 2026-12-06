using System.Windows;
using Button = System.Windows.Controls.Button;
using AIHub.Services.VideoEditor;

namespace AIHub.Controls.VideoEditor;

internal sealed partial class VideoEditorWindow
{
    private Button? _wanAlphaDraftButton;

    private FrameworkElement BuildWanAlphaDraft()
    {
        _wanAlphaDraftButton = B("RenderWanDraft", () => Safe(async () =>
        {
            if (Project.WanAlphaDraft is { } draft) await RenderWanAlphaAsync(draft);
        }));
        _wanAlphaDraftButton.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        UpdateWanAlphaDraft();
        return _wanAlphaDraftButton;
    }

    private void UpdateWanAlphaDraft()
    {
        if (_wanAlphaDraftButton is not null)
            _wanAlphaDraftButton.Visibility = Project.WanAlphaDraft is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task CreateWanAlphaAsync()
    {
        if (_busy) { _status.Text = T("Busy"); return; }
        var at = _position;
        bool portrait = Project.Width < Project.Height;
        var width = portrait ? "480" : "832";
        var height = portrait ? "832" : "480";
        var values = Ask("WanAlpha", [("Prompt", ""), ("Duration", "2"), ("Width", width), ("Height", height)]);
        if (values is null || string.IsNullOrWhiteSpace(values["Prompt"])) return;
        await RenderWanAlphaAsync(new(values["Prompt"].Trim(), at, Number(values["Duration"]),
            checked((int)Number(values["Width"])), checked((int)Number(values["Height"])), Random.Shared.NextInt64(0, 1L << 52)));
    }

    private Task RenderWanAlphaAsync(VideoWanAlphaDraft draft) => RunWorkAsync("wan-alpha", wanAlpha: new(draft, T("OverlayTrack")));
}
