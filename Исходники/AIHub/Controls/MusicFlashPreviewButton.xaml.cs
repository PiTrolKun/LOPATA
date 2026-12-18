using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using AIHub.Services;

namespace AIHub.Controls;

internal partial class MusicFlashPreviewButton : ToggleButton
{
    internal MusicFlashPreviewButton() => InitializeComponent();

    internal event Action<bool>? ToggledByUser;

    internal void Localize(Func<string, string> localize)
    {
        var title = localize("Music.Flash.preview");
        var hint = localize("Music.Flash.preview.Hint");
        AutomationProperties.SetName(this, title);
        AutomationProperties.SetHelpText(this, hint);
        ToolTip = title + "\n" + hint;
    }

    internal static bool SupportsPreview(MusicExpertSettings settings) =>
        MusicFlashCatalog.IsFlash(settings.Variation) ||
        MusicHybridCatalog.IsHybrid(settings.Variation) && settings.Hybrid is { SoundFtw: false };

    internal void Refresh(MusicExpertSettings settings)
    {
        var supported = SupportsPreview(settings);
        Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
        IsChecked = supported && settings.Integer("preview") == 1;
    }

    // Restoring a project updates IsChecked without writing back to the preset.
    protected override void OnToggle()
    {
        base.OnToggle();
        ToggledByUser?.Invoke(IsChecked == true);
    }
}
