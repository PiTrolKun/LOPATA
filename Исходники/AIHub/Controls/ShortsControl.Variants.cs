using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using CheckBox = System.Windows.Controls.CheckBox;
using RadioButton = System.Windows.Controls.RadioButton;

namespace AIHub.Controls;

internal sealed partial class ShortsControl
{
    private readonly RadioButton _standardVariant = new() { GroupName = "ShortsVariations" };
    private readonly RadioButton _denoVariant = new() { GroupName = "ShortsVariations" };
    private readonly CheckBox _denoAcceleration = new();
    private readonly CheckBox _denoTurbo = new();

    private void AddDescriptionVariants(WrapPanel row)
    {
        Add(_standardVariant, "Shorts.StandardVariant", "Shorts.Variant.Standard");
        Add(_denoVariant, "Shorts.DenoVariant", "Shorts.Variant.Deno");
        Add(_denoAcceleration, "SongClip.DenoAccelerate", "Shorts.Variant.Accelerate");
        Add(_denoTurbo, "SongClip.DenoTurbo", "Shorts.Variant.Turbo");
        _standardVariant.Checked += (_, _) => ChangeDescriptionVariant(false);
        _denoVariant.Checked += (_, _) => ChangeDescriptionVariant(true);
        _denoAcceleration.Checked += (_, _) => ChangeAcceleration(true);
        _denoAcceleration.Unchecked += (_, _) => ChangeAcceleration(false);
        _denoTurbo.Checked += (_, _) => ChangeTurbo(true);
        _denoTurbo.Unchecked += (_, _) => ChangeTurbo(false);
        ToolTipService.SetShowOnDisabled(_denoAcceleration, true);
        ToolTipService.SetShowOnDisabled(_denoTurbo, true);

        void Add(ContentControl control, string label, string id)
        {
            control.Margin = new(12, 0, 0, 0);
            control.VerticalAlignment = VerticalAlignment.Center;
            control.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
            AutomationProperties.SetAutomationId(control, id);
            _localized.Add((control, label));
            row.Children.Add(control);
        }
    }

    private void BindDescriptionVariants()
    {
        _denoVariant.IsChecked = _draft.UseDeno;
        _standardVariant.IsChecked = !_draft.UseDeno;
        _denoTurbo.IsChecked = _draft.TurboDeno;
        UpdateAccelerationControls();
    }

    private void ShowDescriptionVariants()
    {
        _standardVariant.Visibility = _denoVariant.Visibility = _draft.FromSong ? Visibility.Collapsed : Visibility.Visible;
        _denoAcceleration.Visibility = !_draft.FromSong && _draft.UseDeno ? Visibility.Visible : Visibility.Collapsed;
        _denoTurbo.Visibility = _draft.FromSong || _draft.UseDeno ? Visibility.Visible : Visibility.Collapsed;
        _denoQuality.Visibility = _denoTurbo.Visibility;
        _denoQuality.Refresh(_draft.DenoQuality, supportsPerformer: _draft.FromSong);
        UpdateAccelerationControls();
    }

    private void ChangeDescriptionVariant(bool deno)
    {
        if (_binding || _draft.FromSong) return;
        Edit(_draft with { UseDeno = deno });
        ShowDescriptionVariants();
    }

    private void ChangeAcceleration(bool enabled)
    {
        if (!_binding && !_draft.FromSong && _draft.UseDeno && !_draft.TurboDeno)
            Edit(_draft with { AccelerateDeno = enabled });
    }

    private void ChangeTurbo(bool enabled)
    {
        if (_binding || (!_draft.FromSong && !_draft.UseDeno)) return;
        Edit(_draft with { TurboDeno = enabled });
        UpdateAccelerationControls();
    }

    private void UpdateAccelerationControls()
    {
        _denoAcceleration.IsChecked = _draft.AccelerateDeno || _draft.TurboDeno;
        _denoAcceleration.IsEnabled = !_draft.TurboDeno;
        SetHint(_denoAcceleration, _draft.TurboDeno ? "SongClip.DenoAccelerateWithTurbo" : "SongClip.DenoAccelerateHint");
        SetHint(_denoTurbo, _draft.FromSong ? "SongClip.DenoTurboHint" : "VideoPrep.H3DenoTurboHint");
    }

    private void SetHint(CheckBox control, string key)
    {
        var hint = _localize(key);
        control.ToolTip = hint;
        AutomationProperties.SetHelpText(control, hint);
    }
}
