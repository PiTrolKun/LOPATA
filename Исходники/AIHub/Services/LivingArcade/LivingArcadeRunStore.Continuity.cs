using System.Globalization;
using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.LivingArcade;

public sealed partial class LivingArcadeRunStore
{
    private const int EarlierWaveSourceLimit = 3;

    internal LivingArcadeLevel[] ReadEarlierReadyLevels(LivingArcadeRun run)
    {
        var archive = Path.Combine(RunDirectory(run.Id), "levels");
        Lopata.Updates.SafeUpdatePath.RejectLinks(archive);
        if (!Directory.Exists(archive)) return [];
        var candidates = Directory.EnumerateFiles(archive, "*.json").Select(path =>
            (Path: path, Valid: int.TryParse(Path.GetFileNameWithoutExtension(path), NumberStyles.None,
                CultureInfo.InvariantCulture, out var number), Number: number))
            .Where(item => item.Valid && item.Number > 0 && item.Number < run.CurrentLevel)
            .OrderBy(item => item.Number).ToArray();
        new Random(unchecked(run.Seed * 397 ^ run.CurrentLevel)).Shuffle(candidates.AsSpan());
        var result = new List<LivingArcadeLevel>(EarlierWaveSourceLimit);
        foreach (var item in candidates.Take(EarlierWaveSourceLimit))
        {
            try
            {
                if (run.Levels.TryGetValue(item.Number, out var ready)) { result.Add(ready); continue; }
                Lopata.Updates.SafeUpdatePath.RejectLinks(item.Path);
                if (new FileInfo(item.Path).Length > 10_000_000) continue;
                var level = LivingArcadeLevelPolicy.Parse(File.ReadAllText(item.Path));
                if (level.Number == item.Number) result.Add(level);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // Older optional wave material can be absent or damaged; the current level is always available.
            }
        }
        return result.ToArray();
    }

    internal void RecordExtensionHero(string id, int expectedLevel, LivingArcadeHeroState hero, bool defeated = false)
    {
        lock (_gate)
        {
            var run = Load(id);
            if (run?.PendingHero is not { } pending || run.CurrentLevel != expectedLevel) return;
            ValidateHero(hero);
            if (hero.TotalKills < pending.TotalKills) return;
            var carried = LivingArcadeHeroBalance.Copy(hero) with { ActiveBossReward = pending.ActiveBossReward };
            if (!defeated && JsonSerializer.SerializeToUtf8Bytes(carried, LivingArcadeLevelPolicy.JsonOptions).AsSpan()
                .SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(pending, LivingArcadeLevelPolicy.JsonOptions))) return;
            run.PendingHero = carried;
            if (defeated)
            {
                run.Attempts++;
                run.Attempt = null;
            }
            run.Revision++;
            Write(run);
        }
    }
}
