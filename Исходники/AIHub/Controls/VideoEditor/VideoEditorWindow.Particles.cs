using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services.VideoEditor;
using Button = System.Windows.Controls.Button;

namespace AIHub.Controls.VideoEditor;

internal sealed partial class VideoEditorWindow
{
    private readonly TextBlock _particleStatus = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 6, 4) };
    private readonly TextBlock _particlePrompt = new() { TextWrapping = TextWrapping.Wrap };
    private Button? _particleDraftButton;
    private Button? _particleInstallButton;

    private FrameworkElement BuildParticleStatus()
    {
        var panel = new StackPanel();
        var setup = new WrapPanel();
        setup.Children.Add(_particleStatus);
        AutomationProperties.SetAutomationId(_particleStatus, "VideoEditor.ParticleStatus");
        _particleInstallButton = B("InstallParticles", () => Safe(InstallParticlesAsync));
        setup.Children.Add(_particleInstallButton);
        panel.Children.Add(setup);
        panel.Children.Add(_particlePrompt);
        _particleDraftButton = B("RenderParticleDraft", () => Safe(RenderParticleDraftAsync));
        _particleDraftButton.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        panel.Children.Add(_particleDraftButton);
        ShowParticleStatus();
        UpdateParticleDraft();
        return panel;
    }

    private void ShowParticleStatus()
    {
        var ready = VideoParticleComponents.IsInstalled;
        _particleStatus.Text = T(ready ? "ParticleRuntimeReady" : "ParticleRuntimeMissing");
        if (_particleInstallButton is not null) _particleInstallButton.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateParticleDraft()
    {
        if (_particleDraftButton is null) return;
        _particlePrompt.Text = Project.ParticleDraft?.Prompt ?? "";
        _particlePrompt.Visibility = _particleDraftButton.Visibility = Project.ParticleDraft is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task InstallParticlesAsync()
    {
        if (_busy) { _status.Text = T("Busy"); return; }
        _busy = true;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _localOperationCancel = cancel;
        try
        {
            _particleStatus.Text = T("ParticleDownloading");
            var progress = new Progress<ComponentDownloadProgress>(value =>
            {
                if (!_busy || _closed || _localOperationCancel != cancel) return;
                _particleStatus.Text = value.TotalBytes > 0
                    ? T("ParticleDownloading") + " " + Math.Min(100, 100 * value.DownloadedBytes / (double)value.TotalBytes).ToString("0") + "%"
                    : T("ParticleDownloading");
            });
            await VideoParticleComponents.InstallAsync(progress, cancel.Token);
        }
        finally
        {
            _localOperationCancel = null;
            _busy = false;
            if (!_closed) ShowParticleStatus();
        }
    }

    private async Task CreateParticlesAsync()
    {
        if (_busy) { _status.Text = T("Busy"); return; }
        if (!VideoParticleComponents.IsInstalled) { await InstallParticlesAsync(); if (_closed) return; }
        var at = _position;
        var values = Ask("CreateParticles", [("Prompt", "")], ["ParticleAlignPeak"]);
        if (values is null || string.IsNullOrWhiteSpace(values["Prompt"])) return;
        var draft = new VideoParticleDraft(values["Prompt"].Trim(), at, values["ParticleAlignPeak"] == "true");
        await RunWorkAsync("particles", particle: new(draft, T("ParticleTrack")));
    }

    private async Task RenderParticleDraftAsync()
    {
        if (_busy) { _status.Text = T("Busy"); return; }
        if (Project.ParticleDraft is not { } draft) return;
        if (!VideoParticleComponents.IsInstalled) { await InstallParticlesAsync(); if (_closed) return; }
        await RunWorkAsync("particles", particle: new(draft, T("ParticleTrack")));
    }

    private async Task EditParticlesAsync()
    {
        var clip = Selected(Project);
        if (_busy || clip?.AssetId is null || Project.Asset(clip.AssetId).Particle is not { } particle
            || Project.Tracks.Any(track => track.Locked && track.Clips.Contains(clip))) return;
        var recipe = particle.Recipe;
        var values = Ask("EditParticles", [("ParticleColor", recipe.Color), ("Speed", VideoExport.N(recipe.Speed)),
            ("Duration", VideoExport.N(recipe.Duration))]);
        if (values is null) return;
        var changed = recipe with { Color = values["ParticleColor"].Trim(), Speed = Number(values["Speed"]), Duration = Number(values["Duration"]) };
        changed.Validate();
        if (!VideoParticleComponents.IsInstalled) { await InstallParticlesAsync(); if (_closed) return; }
        await RunWorkAsync("particles", particle: new(null, T("ParticleTrack"), clip.Id, changed));
    }
}
