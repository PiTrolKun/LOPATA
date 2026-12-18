using AIHub.Services;
using System.IO;

namespace AIHub.Controls;

public sealed partial class MusicGenerationSession
{
    private void ConfigureHybrid()
    {
        EnableExternalStart();
        var studio = MusicComponentCatalog.CreateCards(_modelsRoot)
            .Single(card => card.ModelArtifactId == MusicComponentCatalog.DecoderId);
        _view.Generation.SetHybridStudioAvailable(_ready && studio.Files.All(file =>
            new FileInfo(Path.Combine(studio.InstallDirectory, file.RelativePath)) is { Exists: true } info &&
            info.Length == file.SizeBytes));
    }

    private void ConnectHybrid(MusicHybridWorker worker, MusicGenerationRunner runner, MusicGenerationJob job)
    {
        _view.Generation.SetHybridStep(0, "reset");
        if (job.Variants.All(take => take.AudioHash is not null))
            for (var step = 1; step <= 3; step++) _view.Generation.SetHybridStep(step, "done");
        runner.Synthesizing += _ => HybridStep(0, "reset");
        worker.Step += HybridStep;
    }

    private void DisconnectHybrid(MusicHybridWorker worker)
    {
        worker.Step -= HybridStep;
        HybridStep(0, "pause");
    }

    private void HybridStep(int step, string state)
    {
        if (_disposed || _view.Dispatcher.HasShutdownStarted) return;
        if (state == "running")
            _view.Status.Telemetry.Report(_telemetry, step switch {
                1 => MusicGenerationStage.Planning, 2 => MusicGenerationStage.Sequence,
                _ => MusicGenerationStage.Sound });
        // Marshal even the reset through the same queue so it cannot overtake the previous take.
        var owner = _worker;
        _view.Dispatcher.BeginInvoke(() => {
            if (!_disposed && ReferenceEquals(owner, _worker))
                _view.Generation.SetHybridStep(step, state);
        });
    }
}
