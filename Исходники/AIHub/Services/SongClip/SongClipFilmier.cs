using System.IO;
using AIHub.Models;

namespace AIHub.Services.SongClip;

/// <summary>Filmier is a loop adapter, not a second copy of the base model.
/// Earlier NInfer engines cannot load the loop. Never fall back to a plain writer.</summary>
internal static class SongClipFilmier
{
    internal const string Id = "songclip-filmier-director";
    internal const string Revision = "73ca54474e7c03db19aec9007f5495332dff1f15";
    internal const string Incomplete = "SongClip.FilmierIncomplete";
    internal const string StartupFailed = "SongClip.FilmierStartupFailed";
    internal const string Passes = "2";
    internal const string Name = "Filmier Director · Qwen4‑35B‑A3B WaveCut";
    private const string Repo = "ModelsLab/Filmier-Qwen4-35B-A3B-Director";
    private const string Source = "https://huggingface.co/" + Repo;
    private const string Checkpoint = "ckpt_best_alesha_v3.safetensors";

    internal static readonly OutputModelUse Model = new(Id, Name,
        $"{Revision}/{SongClipWaveCutPackage.Current}/{SongClipWaveCutPackage.Ple}/{SongClipWaveCutPackage.Latest.Revision}/T{Passes}",
        "song-to-clip story");

    internal static ManagedModelArtifactCard[] Cards(string root, ModelStorageAddresses? storage = null)
    {
        storage ??= ModelStorageAddresses.Current;
        var adapter = storage.Resolve(new()
        {
            ModelArtifactId = Id, Revision = Revision, Family = Name, DisplayName = "Filmier Director · T2",
            License = "Apache-2.0", Role = ManagedModelRoles.Tool,
            Provider = "Hugging Face", RepositoryId = Repo, SourcePage = Source + "/tree/" + Revision,
            Format = "SafeTensors", RuntimeBackend = "NInfer / CUDA",
            Origin = ManagedModelOrigins.PredefinedScenario, IsManaged = true, CanRemoveFiles = true,
            ModelsRoot = root, InstallDirectory = Path.Combine(root, "SongClip", "Filmier-Director"),
            Files = [new()
            {
                RelativePath = Checkpoint, SourceUrl = Source + "/resolve/" + Revision + "/" + Checkpoint,
                SizeBytes = 114653712, Sha256 = "f0c97f1c884e3bcb677495519c8e9f165d148a2a6c26acf550697d1aef01f438",
                Purpose = "screenwriter"
            }]
        });
        return [.. SongClipWaveCutPackage.NewCards(root, storage), adapter];
    }

    internal static Task<bool> ReadyAsync(string root, CancellationToken token) =>
        ReadyAsync(Cards(root), token);

    internal static async Task<bool> ReadyAsync(ManagedModelArtifactCard[] cards, CancellationToken token)
    {
        using var operation = ComponentAudit.CaptureOperation();
        foreach (var card in cards)
            for (var index = 0; index < card.Files.Count; index++)
                if (!await SongClipWaveCutPackage.ValidAsync(card, index, token)) return false;
        return true;
    }

    internal static async Task<SongClipWaveCut> OpenAsync(string root, CancellationToken token)
    {
        using var operation = ComponentAudit.CaptureOperation();
        var cards = Cards(root);
        await ComponentLicenseGate.EnsureAsync(cards.Select(card => card.ModelArtifactId).ToArray(), token);
        if (!await ReadyAsync(cards, token)) throw new InvalidDataException(Incomplete);
        token.ThrowIfCancellationRequested();
        await ApplicationBackgroundOperations.RetireModelsAsync();
        var overlay = await Task.Run(() => SongClipFilmierOverlay.Create(cards[2], token), token);
        try
        {
            return await SongClipWaveCut.StartAsync(new(cards[0], cards[1], 0), overlay, token);
        }
        catch
        {
            overlay.Dispose();
            throw;
        }
    }
}
