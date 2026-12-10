namespace AIHub.Controls;

public sealed partial class LivingArcadeControl
{
    private DateTime _lastExperienceSave;
    private long _lastSavedKills;
    private string _lastSavedCombatState = "";
    private bool _experienceSaveErrorReported;

    private void SaveExperience(bool force = true)
    {
        if (!_playing || _runId is not { } id || _simulation is not { } simulation) return;
        var now = DateTime.UtcNow;
        if (!force && (now - _lastExperienceSave).TotalSeconds < 1) return;
        var hero = simulation.ResultHero;
        var kills = hero.TotalKills;
        var combatState = simulation.IsInExtension ? System.Text.Json.JsonSerializer.Serialize(hero) : CombatStateKey(hero);
        if (kills <= _lastSavedKills && combatState == _lastSavedCombatState) return;
        _lastExperienceSave = now;
        try
        {
            if (_store.IsDeleted(id)) return;
            if (simulation.IsInExtension) _store.RecordExtensionHero(id, simulation.LevelDefinition.Number, hero);
            else _store.RecordCombatProgress(id, hero);
            _lastSavedKills = kills;
            _lastSavedCombatState = combatState;
            _experienceSaveErrorReported = false;
        }
        catch (Exception error)
        {
            if (_experienceSaveErrorReported) return;
            _experienceSaveErrorReported = true;
            ShowError(new InvalidOperationException("Arcade.ExperienceSaveFailed", error));
        }
    }

    private static string CombatStateKey(AIHub.Models.LivingArcadeHeroState hero) =>
        System.Text.Json.JsonSerializer.Serialize(new { hero.WeaponKind, hero.GeneratedWeapon, hero.Companions });
}
