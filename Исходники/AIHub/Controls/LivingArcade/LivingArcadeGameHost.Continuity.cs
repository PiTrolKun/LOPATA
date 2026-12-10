using AIHub.Services.LivingArcade;

namespace AIHub.Controls.LivingArcade;

public sealed partial class LivingArcadeGameHost
{
    private double _roadScrollOffset;

    internal void RefreshContinuationSprites()
    {
        if (_simulation is not { } simulation) return;
        PrepareSprites(simulation);
        InvalidateVisual();
    }

    internal void ContinueWithSimulation(LivingArcadeSimulation next, int runSeed)
    {
        var previous = _simulation ?? throw new InvalidOperationException("LivingArcade.LevelNotComplete");
        var level = next.LevelDefinition;
        PrepareSprites(next);
        _roadScrollOffset += previous.Snapshot.Progress;
        previous.Sound -= Audio.Play;
        previous.WeaponSound -= Audio.PlayWeaponVoice;
        _simulation = next;
        next.Sound += Audio.Play;
        next.WeaponSound += Audio.PlayWeaponVoice;
        _lastHealth = next.Snapshot.Health;
        SetBackgroundScene(runSeed, level.Number, level.Scenery, preserveViewMode: true);
        _colors.Clear();
        _graphicsReleased = false;
        Audio.StartMusic(level.Seed, level.MusicNotes);
    }
}
