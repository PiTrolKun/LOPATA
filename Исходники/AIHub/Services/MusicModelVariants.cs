using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

/// <summary>Stable identities shared by projects, downloads, presets and durable jobs.</summary>
public static class MusicModelVariants
{
    public const string Bf16 = "music-yue2-bf16";
    public const string Bf16Vae = "music-yue2-bf16-vae";
    public const string Bf16Revision = "8f24312f187763b9854adeec87e437e2b03bbff1";
    public const string VaeRevision = "152733a19ad43aa67e367f9b5503ef8075bb5126";
    public const string RuntimeRevision = "yue2-infer-0.1.5-lopata-1";
    public const string RuntimeId = "runtime-music-yue2-bf16";
    public static string Normalize(string id) => id switch { "q8" => MusicComponentCatalog.ModelId, "bf16" => Bf16, "studio-q8" => MusicStudioRuntime.Variation, "hybrid" => MusicHybridCatalog.Variation, "flash" => MusicFlashCatalog.Variation, "xl-turbo" => MusicAceCatalog.Variation, "heart3b" => MusicHeartMuLaCatalog.Variation, "diff2" => MusicDiffRhythmCatalog.Variation, _ => id };
    public static bool Supported(string id) => MusicHybridCatalog.IsHybrid(id) || MusicFlashCatalog.IsFlash(id) || MusicFtwCatalog.IsFtw(id) || id is MusicComponentCatalog.ModelId or Bf16 or MusicStudioRuntime.Variation or MusicAceCatalog.Variation or MusicDiffRhythmCatalog.Variation or MusicHeartMuLaCatalog.Variation;
    public static string Weights(string id) => MusicHybridCatalog.IsHybrid(id) ? MusicFlashCatalog.Variation : id == MusicStudioRuntime.Variation ? MusicComponentCatalog.ModelId : id;
    public static string WorkspaceVariation(string id) => id is MusicComponentCatalog.ModelId or Bf16 ? MusicStudioRuntime.Variation : id;
    public static MusicExpertSettings WorkspaceSettings(MusicExpertSettings source)
    {
        source.Validate(); var next = source.Snapshot(); var variation = WorkspaceVariation(source.Variation);
        if (variation == source.Variation) return next;
        if (source.Variation == Bf16) next = Transfer(source, variation) with { Tuning = source.Tuning?.Snapshot() };
        next = next with { Variation = variation, Tuning = next.Tuning is { } tuning
            ? tuning with { Profile = MusicTuningProfile.ForVariation(variation) } : null };
        next.Validate(); return next;
    }
    public static string Family(string id) => MusicHybridCatalog.IsHybrid(id) ? MusicHybridCatalog.ModelName : MusicFlashCatalog.IsFlash(id) ? MusicFlashCatalog.ModelName : MusicFtwCatalog.IsFtw(id) ? MusicFtwCatalog.Family : MusicHeartMuLaCatalog.IsHeart(id) ? MusicHeartMuLaCatalog.ModelName : MusicDiffRhythmCatalog.IsDiff(id) ? MusicDiffRhythmCatalog.ModelName : MusicAceCatalog.IsAce(id) ? MusicAceCatalog.ModelName : MusicExpertCatalog.Model;
    public static bool ExternalPipeline(string id) => MusicHybridCatalog.IsHybrid(id) || MusicFlashCatalog.IsFlash(id) || MusicHeartMuLaCatalog.IsHeart(id) || MusicAceCatalog.IsAce(id) || MusicDiffRhythmCatalog.IsDiff(id);
    public static string Revision(string id) => MusicHybridCatalog.IsHybrid(id) ? MusicHybridCatalog.Revision : MusicFlashCatalog.IsFlash(id) ? MusicFlashCatalog.ModelRevision : MusicFtwCatalog.IsFtw(id) ? MusicFtwCatalog.Revision : MusicHeartMuLaCatalog.IsHeart(id) ? MusicHeartMuLaCatalog.ModelRevision : MusicDiffRhythmCatalog.IsDiff(id) ? MusicDiffRhythmCatalog.ModelRevision : MusicAceCatalog.IsAce(id) ? MusicAceCatalog.ModelRevision : id == Bf16 ? Bf16Revision : MusicComponentCatalog.Revision;
    public static string Name(string id) => MusicHybridCatalog.IsHybrid(id) ? MusicHybridCatalog.ModelName : MusicFlashCatalog.IsFlash(id) ? MusicFlashCatalog.ModelName : MusicFtwCatalog.IsFtw(id) ? MusicFtwCatalog.Family + " · " + MusicFtwCatalog.Format(id) : MusicHeartMuLaCatalog.IsHeart(id) ? "HeartMuLa · 3B happy-new-year" : MusicDiffRhythmCatalog.IsDiff(id) ? MusicDiffRhythmCatalog.ModelName : MusicAceCatalog.IsAce(id) ? "ACE-Step 1.5 · XL Turbo · 4B" : id == MusicStudioRuntime.Variation ? "YuE2 Studio · Q8_0" : id == Bf16 ? "YuE2 3B BF16" : "YuE2 3B Q8_0";
    public static string Decoder(string id) => MusicHybridCatalog.IsHybrid(id) ? MusicFtwCatalog.DecoderId : MusicFlashCatalog.IsFlash(id) ? MusicFlashCatalog.Variation : MusicFtwCatalog.IsFtw(id) ? MusicFtwCatalog.DecoderId : MusicHeartMuLaCatalog.IsHeart(id) ? MusicHeartMuLaCatalog.Companions : MusicDiffRhythmCatalog.IsDiff(id) ? MusicDiffRhythmCatalog.Companions : MusicAceCatalog.IsAce(id) ? MusicAceCatalog.Companions : id == Bf16 ? Bf16Vae : MusicComponentCatalog.DecoderId;
    public static IReadOnlyList<string> Components(string id) => [.. GenerationComponents(id), .. MusicLyricsComponentCatalog.LicenseIds];
    internal static IReadOnlyList<string> GenerationComponents(string id) => MusicHybridCatalog.IsHybrid(id) ? MusicHybridCatalog.Components : MusicFlashCatalog.IsFlash(id) ? MusicFlashCatalog.Components : MusicFtwCatalog.IsFtw(id) ? [id, MusicFtwCatalog.DecoderId, MusicFtwCatalog.RuntimeId] : MusicHeartMuLaCatalog.IsHeart(id) ? MusicHeartMuLaCatalog.Components : MusicDiffRhythmCatalog.IsDiff(id) ? MusicDiffRhythmCatalog.Components : MusicAceCatalog.IsAce(id) ? MusicAceCatalog.Components : id == MusicStudioRuntime.Variation
        ? [MusicComponentCatalog.ModelId, MusicComponentCatalog.DecoderId, MusicStudioRuntime.CompanionId, MusicStudioRuntime.ComponentId]
        : id == Bf16 ? [id, Decoder(id), RuntimeId] : [id, Decoder(id)];
    public static bool SupportsParameter(string id, string key) => MusicHybridCatalog.IsHybrid(id) ? key is "preview" or "lm_seed" or "seed" : MusicFlashCatalog.IsFlash(id) ? MusicFlashCatalog.Parameters.Any(p => p.Key == key) : MusicFtwCatalog.IsFtw(id) ? key != "peak_clip" : id != Bf16 || key is not ("lm_seed" or "peak_clip");
    public static MusicExpertSettings Defaults(string id)
    {
        if (MusicHybridCatalog.IsHybrid(id)) return MusicHybridSettings.Defaults();
        if (MusicFlashCatalog.IsFlash(id)) return MusicFlashCatalog.Defaults();
        if (MusicFtwCatalog.IsFtw(id)) return MusicFtwCatalog.Defaults(id);
        if (MusicHeartMuLaCatalog.IsHeart(id)) return MusicHeartMuLaCatalog.Defaults();
        if (MusicDiffRhythmCatalog.IsDiff(id)) return MusicDiffRhythmCatalog.Defaults();
        if (MusicAceCatalog.IsAce(id)) return MusicAceCatalog.Defaults();
        var settings = new MusicExpertSettings { Variation = id };
        if (id != Bf16) return settings;
        // Accepted listening sample; seeds remain automatic for ordinary use.
        settings.Values["cfg_scale"] = 1.9;
        settings.Values["abc_sampling.temperature"] = .576278;
        settings.Values["abc_sampling.top_p"] = .841022;
        settings.Values["abc_sampling.top_k"] = 20;
        settings.Values["semantic_sampling.temperature"] = .913074;
        settings.Values["semantic_sampling.top_p"] = .923922;
        settings.Values["semantic_sampling.top_k"] = 78;
        return settings with { Tuning = new() { Profile = MusicTuningProfile.Bf16Id,
            X = -.7372220341089587, Y = -.4346309007060279 } };
    }
    public static MusicExpertSettings Transfer(MusicExpertSettings source, string variation)
    {
        source.Validate(); var target = Defaults(variation);
        if (MusicFtwCatalog.IsFtw(source.Variation) && MusicFtwCatalog.IsFtw(variation))
            return source.Snapshot() with { Variation = variation };
        if (MusicFtwCatalog.IsFtw(source.Variation) || MusicFtwCatalog.IsFtw(variation)) return target;
        if (MusicModelVariants.ExternalPipeline(source.Variation) || MusicModelVariants.ExternalPipeline(variation)) throw new InvalidDataException("Settings cannot be transferred between different model families.");
        foreach (var pair in source.Values.Where(p => SupportsParameter(source.Variation, p.Key) && SupportsParameter(variation, p.Key)))
            target.Values[pair.Key] = pair.Value;
        target.Validate(); return target;
    }
    public static IReadOnlyList<ManagedModelArtifactCard> Cards(string root, string id)
    {
        if (MusicHybridCatalog.IsHybrid(id)) return MusicHybridCatalog.Cards(root);
        if (MusicFlashCatalog.IsFlash(id)) return MusicFlashCatalog.Cards(root);
        if (MusicFtwCatalog.IsFtw(id)) return MusicFtwCatalog.Cards(root, id);
        if (MusicHeartMuLaCatalog.IsHeart(id)) return MusicHeartMuLaCatalog.Cards(root);
        if (MusicDiffRhythmCatalog.IsDiff(id)) return MusicDiffRhythmCatalog.Cards(root);
        if (MusicAceCatalog.IsAce(id)) return MusicAceCatalog.Cards(root);
        if (id == MusicStudioRuntime.Variation) return MusicStudioRuntime.Cards(root);
        if (id == MusicComponentCatalog.ModelId) return MusicComponentCatalog.CreateCards(root);
        if (id != Bf16) throw new InvalidDataException("Unsupported music model variation.");
        var manifest = JsonSerializer.Deserialize<Bf16Files>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Tools", "yue2-bf16-models.json")))!;
        return [Card(Bf16, "m-a-p/YuE2-3B", Bf16Revision, manifest.Model), Card(Bf16Vae, "m-a-p/YuE2-Vae", VaeRevision, manifest.Vae),
            Card(RuntimeId, "m-a-p/YuE2-3B", Bf16Revision, manifest.Runtime)];
        ManagedModelArtifactCard Card(string key, string repo, string revision, List<ManagedModelArtifactFile> files) => new() {
            ModelArtifactId = key, DisplayName = key == Bf16 ? "YuE2 3B BF16 · Safetensors" : key == RuntimeId ? "YuE2 BF16 · Python libraries" : "YuE2 VAE F32 · Safetensors",
            Family = "YuE2", Role = ManagedModelRoles.Tool, Provider = "Hugging Face", RepositoryId = repo, Revision = revision,
            Format = key == RuntimeId ? "Python wheels" : "Safetensors", License = key == RuntimeId ? "Bundled upstream licenses" : "CC BY-NC 4.0", SourcePage = "https://huggingface.co/" + repo,
            RuntimeBackend = "yue2-infer/PyTorch", IsManaged = true, CanRemoveFiles = true, ModelsRoot = root,
            InstallDirectory = string.IsNullOrWhiteSpace(root) ? "" : Path.Combine(root, "Music", key, revision[..12]),
            Origin = ManagedModelOrigins.PredefinedScenario,
            Consumers = [new() { Id = ScenarioNavigationCatalog.Music, DisplayName = "Музыка / Music", Kind = "scenario" }], Files = files
        };
    }
    private sealed record Bf16Files(List<ManagedModelArtifactFile> Model, List<ManagedModelArtifactFile> Vae, List<ManagedModelArtifactFile> Runtime);
    public static string Artifact(string root, string variation, string id) {
        var card = Cards(root, variation).Single(c => c.ModelArtifactId == Weights(id));
        if (ExternalPipeline(variation)) return card.InstallDirectory;
        var extension = variation == Bf16 || id == MusicStudioRuntime.CompanionId ? ".safetensors" : ".gguf";
        return Path.Combine(card.InstallDirectory, card.Files.Single(f => f.RelativePath.EndsWith(extension, StringComparison.Ordinal)).RelativePath);
    }
}
