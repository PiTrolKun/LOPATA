using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private SongClipAttempt? _generationAttempt;
    private Button? _generationSettingsButton;
    private Window? _generationSettingsWindow;

    private Button BuildGenerationSettingsButton()
    {
        var button = Button("GenerationSettings", OpenGenerationSettings, "GenerationSettings");
        button.ToolTip = button.Content;
        AutomationProperties.SetHelpText(button, _l("SongClip.GenerationSettings"));
        button.Content = "?";
        button.MinWidth = 36;
        button.Margin = new(3, 6, 5, 0);
        button.Visibility = Visibility.Collapsed;
        return _generationSettingsButton = button;
    }

    private void ShowGenerationInputs(SongClipAttempt attempt)
    {
        _generationAttempt = attempt;
        _inspection = SongClipInspection.Initial(attempt);
        SetInputs(false);
        _lyrics.Text = attempt.Lyrics;
        _timings.Text = attempt.Timings;
        RefreshReference();
        RefreshGenerationInspection(OwnOperationState);
    }

    private bool CanInspectGeneration(BackgroundOperationState? own) => _generationAttempt is not null && !_stopRequested
        && (own?.Phase == BackgroundOperationPhase.Running || ApplicationBackgroundOperations.Current is null);

    private void RefreshGenerationInspection(BackgroundOperationState? own)
    {
        var running = CanInspectGeneration(own);
        if (_generationSettingsButton is not null)
            _generationSettingsButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        _inspectionButtons.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (_generationAttempt == null) _inspection = null;
        if (!running) CloseGenerationSettings();
    }

    private void CloseGenerationSettings()
    {
        _generationSettingsWindow?.Close();
        _inspectionWindow?.Close();
    }

    private void OpenGenerationSettings()
    {
        if (_generationAttempt is not { } attempt || !CanInspectGeneration(OwnOperationState)
            || Window.GetWindow(this) is not { } owner) return;
        if (_generationSettingsWindow is { } open)
        {
            open.Activate();
            return;
        }

        var title = _l("SongClip.GenerationSettings");
        var window = new Window { Owner = owner, ShowInTaskbar = false };
        MusicWishUi.PrepareWindow(window, title, "SongClip.GenerationSettings.Window", 560);
        window.Height = 520;
        var content = new TextBox
        {
            Text = GenerationSettingsText(attempt), IsReadOnly = true, IsUndoEnabled = false,
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new(12)
        };
        content.SetResourceReference(FontSizeProperty, "UiBodyFontSize");
        AutomationProperties.SetName(content, title);
        AutomationProperties.SetAutomationId(content, "SongClip.GenerationSettings.Summary");
        window.Content = content;
        window.Closed += (_, _) => _generationSettingsWindow = null;
        _generationSettingsWindow = window;
        window.Show();
    }

    private string GenerationSettingsText(SongClipAttempt attempt)
    {
        string State(bool on) => _l(on ? "SongClip.GenerationSettings.On" : "SongClip.GenerationSettings.Off");
        var lines = new List<string>();
        void Add(string label, string value) => lines.Add($"{_l(label)} · {value}");

        var settings = attempt.Settings;
        var variant = SongClipVariantCatalog.Current(attempt.Model, settings.Motion.Mode);
        Add("SongClip.Model", settings.Deno?.UltraProfile is { } profile
            ? $"{SongClipUltra.Title} · {_l(SongClipUltra.NameKey(profile))} ({profile})"
            : $"{variant.Family} → {variant.Title}");
        if (!SongClipModes.IsDeno(attempt)) return string.Join(Environment.NewLine, lines);

        var output = SongClipDeno.Output(settings);
        Add("SongClip.Size", $"{output.Width} × {output.Height}");
        Add("SongClip.Screenwriter.Title", State(attempt.ApprovedScript is not null));
        if (output.UltraProfile is { } ultra)
        {
            Add("SongClip.LipSyncToggle", _l("SongClip.LipSync." + SongClipDeno.LipSyncId(output.LipSync ?? SongClipLipSync.Gentle)));
            lines.Add(_l(SongClipUltra.NameKey(ultra) + ".Help"));
            lines.Add(_l("SongClip.Ultra.Finish"));
            return string.Join(Environment.NewLine, lines);
        }
        var situational = SongClipDeno.IsSituational(attempt);
        Add("SongClip.DenoAccelerate", State(SongClipDeno.Accelerated(attempt)));
        Add("SongClip.DenoTurbo", SongClipDeno.IsTurbo(attempt)
            ? _l(situational ? "SongClip.DenoTurboSituational" : "SongClip.DenoTurboFull") : State(false));
        Add("SongClip.LipSyncToggle", _l(output.LipSync is { } mode
            ? "SongClip.LipSync." + SongClipDeno.LipSyncId(mode) : "SongClip.GenerationSettings.LegacyLipSync"));

        lines.Add("");
        Add("DenoQuality.Title", State(output.Quality != DenoQuality.None));
        foreach (var flag in Enum.GetValues<DenoQuality>().Where(flag => flag != DenoQuality.None))
            Add("DenoQuality." + flag, State(output.Quality.HasFlag(flag)));

        if (situational && attempt.ApprovedScript is { } script)
        {
            var overrides = script.Plan.Shots.Where(shot => shot.SceneAcceleration?.Reason == "manual")
                .GroupBy(shot => shot.SceneAcceleration!.Turbo).ToArray();
            if (overrides.Length > 0)
            {
                lines.Add("");
                lines.Add(_l("SongClip.GenerationSettings.SceneOverrides"));
                foreach (var group in overrides)
                    Add(group.Key ? "SongClip.SceneTurbo" : "SongClip.DenoSceneAccelerated",
                        string.Join(", ", group.Select(shot => shot.Index)));
            }
        }
        return string.Join(Environment.NewLine, lines);
    }
}
