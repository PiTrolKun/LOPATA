using AIHub.Models;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.VisualScenario;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGamePreparation
{
    internal static IEnumerable<ProfessionalImagePreparationItem> Items(StorageSettings storage, int connections,
        IModelUsageGuard usageGuard, Func<ThrowingGameExpansion> expansion)
    {
        foreach (var item in ProfessionalImagePreparation.Items(storage, connections, usageGuard))
        {
            yield return item.Id switch
            {
                VisualComponents.Turbo => item with
                {
                    UseKey = "ThrowingGames.Preparation.WorldUse",
                    Prepare = async (download, progress, token) =>
                    {
                        var state = await item.Prepare(download, progress, token);
                        if (state != ProfessionalImagePreparationState.Ready) return state;
                        return Ready(await expansion().PrepareAsync(false, progress, token));
                    }
                },
                VisualComponents.Realism => item with { UseKey = "ThrowingGames.Preparation.RealismUse" },
                "SAM" => item with { UseKey = "ThrowingGames.Preparation.SelectionUse" },
                "JoyType" => item with { UseKey = "ThrowingGames.Preparation.TextUse" },
                _ => item with { UseKey = "ThrowingGames.Preparation.RefineUse" }
            };
        }

        yield return new("ThrowingGameTerrain", "MoGe-2 · Sky · SAM 2 · Florence-2",
            "ThrowingGames.Preparation.TerrainUse",
            async (download, progress, token) => Ready(await new ThrowingGameTerrainWork().PrepareAsync(download, progress, token)));
        yield return new("ThrowingGameMusic", "LOPATA Core · YuE2 · Studio · Q8_0",
            "ThrowingGames.Preparation.MusicUse",
            async (download, progress, token) => Ready(await ThrowingGameMusicModels.Resolve().PrepareAsync(download, progress, token)));
    }

    private static ProfessionalImagePreparationState Ready(bool ready) =>
        ready ? ProfessionalImagePreparationState.Ready : ProfessionalImagePreparationState.Missing;
}
