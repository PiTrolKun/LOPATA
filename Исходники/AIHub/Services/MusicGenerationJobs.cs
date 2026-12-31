using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIHub.Models;

namespace AIHub.Services;

public sealed record MusicGenerationVariant(int LanguageSeed, int SoundSeed, string ResultPath)
{
    public string? PlanFile { get; init; }
    public string? PlanHash { get; init; }
    public string? ScoreVersionId { get; init; }
    public string? EffectivePlanFile { get; init; }
    public string? EffectivePlanHash { get; init; }
    public string? AudioFile { get; init; }
    public string? AudioHash { get; init; }
    public string? ResultHash { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WorkshopMixHash { get; init; }
    public string? AdditionalPath { get; init; }
    public string? AdditionalHash { get; init; }
    public double? DurationSeconds { get; init; }
    public double? EffectiveDurationLimitSeconds { get; init; }
    public string? DurationStopReason { get; init; }
    public double? GenerationSeconds { get; init; }
    public string? Hardware { get; init; }
    public string? PlanHardware { get; init; }
    public string? UsedRuntimePack { get; init; }
    public string? ExecutionReceipt { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MusicFlashAssets? FlashAssets { get; init; }
    public MusicAceIdeas.MusicAceIdeaUse? AceIdea {get;init;}
    public bool Completed { get; init; }
    public MusicStemBundle? Stems { get; init; }
    public MusicAudioTaskReceipt? AudioTask { get; init; }
    public string? MelodyInputPath { get; init; }
    public string? MelodyInputHash { get; init; }
    // Null preserves legacy jobs. Pending audio exists durably but is not yet exposed in the scenario.
    public MusicKaraokeReadiness? KaraokeReadiness { get; init; }
}
public sealed record MusicWorkshopOrigin(string JobId, int Variant);
public sealed record MusicGenerationJob(string Id, string ModelsRoot, string OutputFolder, string Title,
    string Style, string Lyrics, int DurationSeconds, DateTime CreatedAt, MusicGenerationVariant[] Variants)
{
    public int Schema { get; init; } = 1;
    public string Variation { get; init; } = MusicComponentCatalog.ModelId;
    public string DecoderRevision { get; init; } = MusicComponentCatalog.Revision;
    public string RuntimeRevision { get; init; } = MusicYueRuntime.Revision;
    public string ModelRevision { get; init; } = MusicComponentCatalog.Revision;
    public string RuntimePack { get; init; } = MusicYueRuntime.CpuPack;
    public MusicExpertSettings Expert { get; init; } = new();
    public MusicWishSnapshot? Wishes { get; init; }
    // Absent on older jobs, which used their original style and lyrics directly.
    public MusicFtwPrompt? FtwPrompt { get; init; }
    public MusicResingProvenance? Resing { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MusicFlashSource? FlashSource { get; init; }
    public MusicLora.MusicLoraUse[] Loras { get; init; } = [];
    // Null means the original WAV-only job contract, including recovery of old jobs.
    public MusicOutputSettings? Output { get; init; }
    public string Artist { get; init; } = "";
    public string Comment { get; init; } = "";
    public MusicCoverSelection? Cover { get; init; }
    public bool DurationAutomatic { get; init; }
    // Missing in saved jobs predating model-specific duration. They keep their original worker contract.
    public bool UseNativeDurationPolicy { get; init; }
    public bool SeparateTracks { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool FastSeparation { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public MusicWorkshopOrigin? WorkshopOrigin { get; init; }
    public MusicAudioTask? AudioTask { get; init; }
    public MusicMelody? Melody { get; init; }
    public MusicScoreWorkspace? Scores { get; init; }
    public string AppVersion { get; init; } = MusicSongMetadata.AppVersion;
    // Null is unknown history in old jobs, never a request to use today's selected set.
    public string? EngineSetId { get; init; }
    public string? ProjectId { get; init; }
    public string? ProjectName { get; init; }
    public int? ProjectStep { get; init; }

    internal string EditorTitle => Resing is { TitleSuffix: null }
        ? MusicResingProvenance.WithoutLegacyTitleSuffix(Title) : Title;
    internal string ResultTitle => Resing?.TitleSuffix is { Length: > 0 } suffix ? (Title + " " + suffix).TrimStart() : Title;
}

public sealed class MusicGenerationJobs(string? directory)
{
    public static MusicGenerationJobs Default { get; } = new(null);
    public string Folder(string id) => Guid.TryParseExact(id, "N", out _) ? directory is null
        ? ManagedWorkStorage.Current.Job("Music/Jobs", id) : Path.Combine(directory, id)
        : throw new InvalidDataException("Invalid music job identifier.");
    public MusicGenerationJob Load(string id)
    {
        lock (MusicLyricsTimingStore.Gate(Folder(id))) {
        var job = JsonSerializer.Deserialize<MusicGenerationJob>(File.ReadAllText(Path.Combine(Folder(id), "job.json")))
            ?? throw new InvalidDataException("Missing music job.");
        Validate(job); if (job.Id != id) throw new InvalidDataException("Music job identity mismatch.");
        return MusicStemTextTransaction.Recover(this, MusicLyricsTimingStore.Recover(this, job));
        }
    }
    public void Save(MusicGenerationJob job)
    {
        Validate(job); var folder = Folder(job.Id); Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "job.json"); var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        if (File.Exists(path) && !File.Exists(path + ".schema1.bak") &&
            JsonSerializer.Deserialize<MusicGenerationJob>(File.ReadAllText(path))?.Schema == 1) File.Copy(path, path + ".schema1.bak");
        using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        { JsonSerializer.Serialize(file, job with { Schema = 2 }); file.Flush(flushToDisk: true); }
        File.Move(temporary, path, true);
    }
    public MusicGenerationJob Create(string modelsRoot, string output, string title, int count, int duration, string style, string lyrics,
        MusicGenerationVariant? repeat = null, MusicExpertSettings? expert = null, MusicWishSnapshot? wishes = null,
        MusicOutputSettings? outputSettings = null, string artist = "", string comment = "", bool durationAutomatic = false,
        MusicCoverSelection? cover = null, MusicLora.MusicLoraUse[]? loras = null, bool separateTracks = false,
        MusicGenerationJob? repeatSource = null, string? requestedJobId = null, MusicResingProvenance? resing = null,
        MusicFtwPrompt? ftwPrompt = null)
    {
        if (count is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(count));
        var settings = (expert ?? new()).Snapshot(); settings.Validate();
        if (repeatSource is not null && repeatSource.Variation != settings.Variation)
            throw new InvalidDataException("Music repeat requires the original variation.");
        var engineSetId = repeatSource is null ? EngineSetSelection.ActiveId : repeatSource.EngineSetId;
        var studioProfile = settings.Variation != MusicStudioRuntime.Variation ? null : repeatSource is null
            ? MusicStudioRuntime.ProfileForSet(engineSetId!)
            : MusicStudioRuntime.ResolveProfile(repeatSource.RuntimeRevision, repeatSource.RuntimePack);
        outputSettings?.Validate();
        if (separateTracks && (outputSettings is null || wishes?.Instrumental == true)) throw new InvalidDataException("Invalid separation request.");
        var useNativeDurationPolicy = repeatSource?.UseNativeDurationPolicy ?? true;
        if (repeatSource is not null)
        {
            duration = repeatSource.DurationSeconds;
            durationAutomatic = repeatSource.DurationAutomatic;
        }
        else if (durationAutomatic)
            duration = MusicDurationPolicy.AutomaticSeconds(settings.Variation, studioProfile?.Revision);

        var maximum = useNativeDurationPolicy ? MusicDurationPolicy.MaximumManualSeconds(settings.Variation, studioProfile?.Revision)
            : MusicDurationPolicy.LegacyMaximumSeconds(settings.Variation);
        if (duration < 1 || duration > maximum) throw new InvalidDataException($"Music duration must be between 1 and {maximum} seconds.");
        if (string.IsNullOrWhiteSpace(output)) throw new ArgumentException("Choose an audio output folder.");
        output = Path.GetFullPath(output); Directory.CreateDirectory(output);
        var jobId = requestedJobId ?? Guid.NewGuid().ToString("N");
        if (!Guid.TryParseExact(jobId, "N", out _)) throw new InvalidDataException("Invalid music job identifier.");
        var now = DateTime.Now;
        var marker = resing?.TitleSuffix is { Length: > 0 } suffix ? " " + CleanTitle(suffix, 32) : "";
        var name = CleanTitle(ArtistAndTitle(artist.Trim(), title.Trim()), 100 - marker.Length);
        if (name.Length == 0) name = "Music_" + now.ToString("yyyy-MM-dd_HH-mm-ss");
        name += marker;
        var variants = Enumerable.Range(0, count).Select(i => new MusicGenerationVariant(
            repeat?.LanguageSeed ?? Seed("lm_seed", i),
            repeat?.SoundSeed ?? Seed("seed", i),
            UniquePath(output, name + (count > 1 ? "_" + (i + 1).ToString("000") : ""), outputSettings))).ToArray();
        if (outputSettings?.AdditionalFormat is { } extra) variants = variants.Select(v => v with {
            AdditionalPath = Path.ChangeExtension(v.ResultPath, MusicOutputSettings.Extension(extra)) }).ToArray();
        if (separateTracks) variants = variants.Select((v, i) => {
            var bundle = Path.Combine(output, name + "_" + now.ToString("yyyyMMdd_HHmmss") + "_" + (i + 1) + "_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(bundle);
            var voice = Path.Combine(bundle, "voice" + MusicOutputSettings.Extension(outputSettings!.Format));
            return v with { ResultPath = voice, Stems = new(), AdditionalPath = outputSettings.AdditionalFormat is { } f
                ? Path.ChangeExtension(voice, MusicOutputSettings.Extension(f)) : null };
        }).ToArray();
        var flash = MusicFlashCatalog.IsFlash(settings.Variation);
        var job = new MusicGenerationJob(jobId, Path.GetFullPath(modelsRoot), output,
            (outputSettings is null || separateTracks) && string.IsNullOrWhiteSpace(title) ? name : title.Trim(), style, lyrics, duration, now, variants)
            { Schema = 2, EngineSetId = engineSetId, Variation = settings.Variation, ModelRevision = MusicModelVariants.Revision(settings.Variation),
                DecoderRevision = settings.Hybrid is { } hybrid ? hybrid.DecoderRevision : flash ? MusicFlashCatalog.CompanionRevision : settings.Ftw is { } ftw ? MusicFtwDecoders.Get(ftw.Decoder).Revision : MusicHeartMuLaCatalog.IsHeart(settings.Variation) ? MusicHeartMuLaCatalog.CompanionRevision : MusicDiffRhythmCatalog.IsDiff(settings.Variation) ? MusicDiffRhythmCatalog.CompanionRevision : MusicAceCatalog.IsAce(settings.Variation) ? MusicAceCatalog.CompanionRevision : settings.Variation == MusicModelVariants.Bf16 ? MusicModelVariants.VaeRevision : MusicComponentCatalog.Revision,
                RuntimeRevision = settings.Hybrid is not null ? MusicHybridSettings.RuntimeRevision : flash ? MusicFlashCatalog.SourceRevision : MusicFtwCatalog.IsFtw(settings.Variation) ? repeatSource?.RuntimeRevision ?? MusicFtwCatalog.RuntimeRevision : MusicHeartMuLaCatalog.IsHeart(settings.Variation) ? MusicHeartMuLaCatalog.SourceRevision : MusicDiffRhythmCatalog.IsDiff(settings.Variation) ? MusicDiffRhythmCatalog.SourceRevision : MusicAceCatalog.IsAce(settings.Variation) ? MusicAceCatalog.SourceRevision : studioProfile is not null ? studioProfile.Revision : settings.Variation == MusicModelVariants.Bf16 ? MusicModelVariants.RuntimeRevision : MusicYueRuntime.Revision,
                RuntimePack = settings.Hybrid is not null ? MusicHybridSettings.RuntimePack : flash ? MusicFlashCatalog.RuntimeRevision : MusicFtwCatalog.IsFtw(settings.Variation) ? MusicFtwCatalog.RuntimePack : MusicHeartMuLaCatalog.IsHeart(settings.Variation) ? MusicHeartMuLaCatalog.RuntimeRevision : MusicDiffRhythmCatalog.IsDiff(settings.Variation) ? MusicDiffRhythmCatalog.RuntimeRevision : MusicAceCatalog.IsAce(settings.Variation) ? MusicAceCatalog.RuntimeRevision : studioProfile is not null ? studioProfile.Pack : settings.Variation == MusicModelVariants.Bf16 ? "pytorch-bf16" : Path.GetFileName(MusicYueRuntime.DirectoryPath), Expert = settings, Wishes = wishes?.Snapshot(), DurationAutomatic = durationAutomatic,
                UseNativeDurationPolicy = useNativeDurationPolicy, Output = outputSettings, Artist = artist.Trim(), Comment = comment, Cover = cover, Loras = loras?.ToArray() ?? [], SeparateTracks = separateTracks, Resing = resing };
        if (MusicFtwCatalog.IsFtw(job.Variation))
            job = job with { FtwPrompt = ftwPrompt ?? (repeatSource is null ? MusicFtwPrompt.Prepare(style, lyrics, job.Wishes) : repeatSource.FtwPrompt) };
        if (flash && resing is null && repeat is not null && repeatSource?.FlashSource is { } source)
            job = job with { FlashSource = source };
        if (settings.Variation == MusicModelVariants.Bf16 || MusicModelVariants.ExternalPipeline(settings.Variation) && !flash && settings.Hybrid is null)
            job = job with { Variants = job.Variants.Select(v => v with { LanguageSeed = v.SoundSeed }).ToArray() };
        if (directory is null) _ = ManagedWorkStorage.Current.Job("Music/Jobs", job.Id, outputDirectory: output);
        Save(job); return job;
        int Seed(string key, int index) => !settings.Values.ContainsKey(key) || settings.Integer(key) < 0 ? RandomNumberGenerator.GetInt32(1, int.MaxValue)
            : (int)(((long)settings.Integer(key) + index) % ((long)int.MaxValue + 1));
    }
    // Stable across restarts, private to this take. Native scratch paths are deliberately volatile.
    internal string HybridRequestPath(string id, int index) =>
        Path.Combine(Folder(id), $"hybrid-{index:D2}.json");

    public string StagePath(string id, string suffix)
    {
        var durable = Folder(id);
        var scratch = directory is not null || suffix.EndsWith(".abc", StringComparison.OrdinalIgnoreCase)
            ? durable : ManagedWorkStorage.Current.Job("Music/Stages", id, temporary: true);
        Directory.CreateDirectory(scratch);
        return Path.Combine(scratch, Guid.NewGuid().ToString("N") + suffix);
    }
    public MusicGenerationJob SetKaraokeReadiness(string id, int index, MusicKaraokeReadiness readiness)
    {
        lock (MusicLyricsTimingStore.Gate(Folder(id))) {
            var job = Load(id);
            if (index < 0 || index >= job.Variants.Length) throw new ArgumentOutOfRangeException(nameof(index));
            var variants = job.Variants.ToArray(); variants[index] = variants[index] with { KaraokeReadiness = readiness };
            job = job with { Variants = variants }; Save(job); return job;
        }
    }
    public async Task<IReadOnlyList<MusicTrack>> CancelPendingKaraokeAsync(string id, CancellationToken token)
    {
        var job = Load(id); var ready = new List<MusicTrack>();
        for (var index = 0; index < job.Variants.Length; index++) {
            if (!job.Variants[index].Completed) continue;
            job = await MusicOutputPublisher.VerifyCompletedAsync(this, id, index, token);
            if (job.Variants[index].KaraokeReadiness == MusicKaraokeReadiness.Pending)
                job = SetKaraokeReadiness(id, index, MusicKaraokeReadiness.Unavailable);
            ready.Add(Track(job, job.Variants[index], index));
        }
        return ready;
    }
    public static bool ResultVisible(MusicGenerationVariant variant) => variant.Completed && variant.KaraokeReadiness != MusicKaraokeReadiness.Pending
        && (variant.Stems is null || variant.Stems.Published);
    public IReadOnlyList<MusicTrack> Tracks(string id)
    {
        var job = Load(id);
        return job.Variants.Select((v, i) => (v, i)).Where(p => ResultVisible(p.v) && File.Exists(p.v.ResultPath))
            .Select(p => Track(job, p.v, p.i)).ToArray();
    }
    public static MusicTrack Track(MusicGenerationJob job, MusicGenerationVariant variant, int index)
    {
        var title = Path.GetFileName(variant.ResultPath);
        if (job.SeparateTracks)
            title = (string.IsNullOrWhiteSpace(job.Title) ? Path.GetFileName(Path.GetDirectoryName(variant.ResultPath))! : job.Title)
                + (job.Variants.Length > 1 ? " · " + (index + 1) : "");
        else if (job.Resing is not null)
            title = string.IsNullOrWhiteSpace(job.Title) ? Path.GetFileNameWithoutExtension(variant.ResultPath)
                : ArtistAndTitle(job.Artist, job.ResultTitle);
        return new(variant.ResultPath, title, variant.DurationSeconds is { } seconds ? TimeSpan.FromSeconds(seconds)
            : MusicWaveFile.ReadDuration(variant.ResultPath), job.CreatedAt)
        { JobId = job.Id, Variant = index, AdditionalPath = variant.AdditionalPath, KaraokeReadiness = variant.KaraokeReadiness,
            DurationStopReason = variant.DurationStopReason,
            ScoreSeed = MusicFtwCatalog.IsFtw(job.Variation) ? MusicFtwWorker.ReadScoreSeed(variant.ExecutionReceipt) : null,
            BundleFolder = variant.Stems?.Published == true ? Path.GetDirectoryName(variant.ResultPath) : null,
            MusicPath = variant.Stems?.Published == true ? MusicStemBundle.MusicPath(variant) : null,
            AdditionalMusicPath = variant.Stems?.Published == true && variant.AdditionalPath is not null ? MusicStemBundle.MusicPath(variant, true) : null };
    }
    private void Validate(MusicGenerationJob job)
    {
        if (job.WorkshopOrigin is { } origin && (!job.SeparateTracks || job.Variants.Length != 1 ||
            !Guid.TryParseExact(origin.JobId, "N", out _) || origin.JobId == job.Id || origin.Variant is < 0 or > 7))
            throw new InvalidDataException("Music.Workshop.MissingHistory");
        if (job.EngineSetId is not null) EngineSetSelection.ValidateId(job.EngineSetId);
        if (job.Expert is null) throw new InvalidDataException("Missing music settings snapshot.");
        job.Expert.Validate(); MusicLora.MusicLoraCatalog.Validate(job.Loras, job.Variation);
        job.Output?.Validate();
        if (job.ProjectId is not null && (!Guid.TryParseExact(job.ProjectId, "N", out _) || job.ProjectStep is null or < 1)
            || job.ProjectId is null && job.ProjectStep is not null) throw new InvalidDataException("Invalid music project link.");
        var folder = Path.GetFullPath(Folder(job.Id)) + Path.DirectorySeparatorChar;
        var stage = directory is null ? ManagedWorkStorage.Current.ManagedFolder("Music/Stages", job.Id) : null;
        bool OwnsStage(string path)
        {
            var full = Path.GetFullPath(path);
            return full.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
                || stage is not null && full.StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        foreach(var use in job.Variants.Select(v=>v.AceIdea).OfType<MusicAceIdeas.MusicAceIdeaUse>()) {
            use.Validate();if(!MusicAceCatalog.IsAce(job.Variation)||job.AudioTask?.Enabled==true||job.Melody?.Enabled==true)
                throw new InvalidDataException("Music.AceIdeas.Conflict");
        }
        MusicAudioTaskFiles.ValidateOwned(job.AudioTask, folder);
        job.AudioTask?.Validate(job.Variation, true);
        MusicMidi.MusicMelodyPipeline.Validate(job.Melody, job.AudioTask, job.Variation);
        MusicScore.MusicScorePipeline.Validate(job.Scores,job.Variation,job.Expert,job.AudioTask,job.Melody,job.Lyrics);
        foreach (var receipt in job.Variants.Select(v => v.AudioTask).OfType<MusicAudioTaskReceipt>()) {
            foreach (var path in new[] { receipt.ScorePath, receipt.RenderPath, receipt.OutputPath, receipt.FittedLayerPath,
                receipt.OriginalStems?.VoicePcm, receipt.OriginalStems?.MusicPcm, receipt.RenderedStems?.VoicePcm, receipt.RenderedStems?.MusicPcm }.OfType<string>())
                if (!OwnsStage(path)) throw new InvalidDataException("Music.Transform.InvalidInput");
        }
        var bf16 = job.Variation == MusicModelVariants.Bf16;
        var studio = job.Variation == MusicStudioRuntime.Variation;
        var ace = MusicAceCatalog.IsAce(job.Variation);
        var diff = MusicDiffRhythmCatalog.IsDiff(job.Variation);
        var heart = MusicHeartMuLaCatalog.IsHeart(job.Variation);
        var ftw = MusicFtwCatalog.IsFtw(job.Variation);
        var flash = MusicFlashCatalog.IsFlash(job.Variation);
        var hybrid = job.Expert.Hybrid;
        if (hybrid is not null && (job.Schema != 2 || !job.UseNativeDurationPolicy ||
            job.AudioTask?.Enabled == true || job.Melody?.Enabled == true || job.Scores?.Enabled == true ||
            job.FtwPrompt is not null || job.Loras.Length != 0 || job.Resing is not null ||
            job.Variants.Any(t => t.PlanFile is not null || t.PlanHash is not null)))
            throw new InvalidDataException("Music.Hybrid.InvalidSettings");
        if (flash && job.AudioTask is { Enabled: true } audioTask)
        {
            if (job.FlashSource is not null || job.Resing is not null) throw new InvalidDataException("Music.Transform.Unsupported");
            if (audioTask.Mode == MusicAudioTaskMode.StyleAndVoice &&
                (job.Wishes?.Instrumental == true || string.IsNullOrWhiteSpace(job.Lyrics)))
                throw new InvalidDataException("Music.Transform.FlashSampleWords");
        }
        if (job.FlashSource is not null) MusicFlashTakes.ValidateSource(job);
        if (job.Resing is { } edit)
        {
            if ((!ftw && !flash) || !Guid.TryParseExact(edit.SourceJobId, "N", out _) || edit.SourceJobId == job.Id || edit.SourceVariant is < 0 or > 7
                || job.Variants.Length != 1 || job.SeparateTracks || job.Output is null || job.FlashSource is not null
                || flash != edit.RecreateTail.HasValue || flash && (edit.LyricsGuidance is not null ||
                    edit.SourceCutSeconds != MusicFlashTakes.Cut(edit.Start) ||
                    edit.RecreateTail == true && (edit.SeparatorRevision is not null || edit.SeparatorProvider is not null)))
                throw new InvalidDataException("Music.Resing.DraftIncomplete");
            new MusicResingSpan(edit.Start, edit.End).Validate((flash ? MusicFlashCatalog.MaximumDuration : MusicFtwCatalog.MaximumSeconds) + 0.05);
        }
        if (job.Melody is { Enabled: true } melody && (job.DurationAutomatic
            || job.DurationSeconds != Math.Max(1, (int)Math.Ceiling(melody.Seconds)) || studio && job.Expert.Cot != "melody"))
            throw new InvalidDataException("Music.Midi.Invalid");
        var maximum = job.UseNativeDurationPolicy ? MusicDurationPolicy.MaximumManualSeconds(job.Variation, job.RuntimeRevision)
            : MusicDurationPolicy.LegacyMaximumSeconds(job.Variation);
        if (job.Schema is not (1 or 2) || job.Schema == 1 && (bf16 || studio || ace || diff || heart || ftw || flash) || !MusicModelVariants.Supported(job.Variation) || job.Expert.Variation != job.Variation
            || job.ModelRevision != MusicModelVariants.Revision(job.Variation)
            || job.DecoderRevision != (hybrid is not null ? hybrid.DecoderRevision : flash ? MusicFlashCatalog.CompanionRevision : ftw ? MusicFtwDecoders.Get(job.Expert.Ftw!.Decoder).Revision : heart ? MusicHeartMuLaCatalog.CompanionRevision : diff ? MusicDiffRhythmCatalog.CompanionRevision : ace ? MusicAceCatalog.CompanionRevision : bf16 ? MusicModelVariants.VaeRevision : MusicComponentCatalog.Revision)
            || (hybrid is not null ? !MusicHybridSettings.SupportsRevision(job.RuntimeRevision) : ftw ? !MusicFtwCatalog.SupportsRuntime(job.RuntimeRevision) : flash ? !MusicFlashCatalog.SupportsRuntime(job.RuntimeRevision, job.RuntimePack) : studio ? !MusicStudioRuntime.IsSupported(job.RuntimeRevision, job.RuntimePack) : job.RuntimeRevision != (heart ? MusicHeartMuLaCatalog.SourceRevision : diff ? MusicDiffRhythmCatalog.SourceRevision : ace ? MusicAceCatalog.SourceRevision : bf16 ? MusicModelVariants.RuntimeRevision : MusicYueRuntime.Revision))
            || (hybrid is not null ? job.RuntimePack != MusicHybridSettings.RuntimePack : ftw ? job.RuntimePack != MusicFtwCatalog.RuntimePack : flash ? false : heart ? job.RuntimePack != MusicHeartMuLaCatalog.RuntimeRevision : diff ? job.RuntimePack != MusicDiffRhythmCatalog.RuntimeRevision : ace ? job.RuntimePack != MusicAceCatalog.RuntimeRevision : studio ? false : bf16 ? job.RuntimePack != "pytorch-bf16" : job.RuntimePack is not (MusicYueRuntime.CpuPack or MusicYueRuntime.CudaPack))
            || job.Variants.Length is < 1 or > 8 || !Path.IsPathFullyQualified(job.ModelsRoot)
            || !Path.IsPathFullyQualified(job.OutputFolder) || job.DurationSeconds < 1 || job.DurationSeconds > maximum)
            throw new InvalidDataException("Unsupported music job.");
        foreach (var v in job.Variants)
        {
            if (v.WorkshopMixHash is { } mixHash
                ? job.WorkshopOrigin is null || mixHash.Length != 64 || !mixHash.All(Uri.IsHexDigit)
                : job.WorkshopOrigin is not null && v.Completed)
                throw new InvalidDataException("Music.Workshop.MissingMix");
            if (v.FlashAssets is { } assets) {
                if (!flash || v.AudioHash is null) throw new InvalidDataException("Unexpected Flash artifacts.");
                assets.Validate();
            }
            if (flash && job.AudioTask is not { Enabled: true, UsesGenerator: false } && v.AudioHash is not null && v.FlashAssets is null)
                throw new InvalidDataException("Missing Flash artifacts.");
            if (v.EffectiveDurationLimitSeconds is { } limit && (!double.IsFinite(limit) || limit <= 0) ||
                v.DurationStopReason is not (null or "duration_limit" or "natural_end"))
                throw new InvalidDataException("Invalid music duration receipt.");
            if (v.KaraokeReadiness is { } readiness && (!Enum.IsDefined(readiness) ||
                readiness != MusicKaraokeReadiness.Pending && !v.Completed)) throw new InvalidDataException("Invalid karaoke readiness.");
            if ((bf16 || ace || diff || heart) && v.LanguageSeed != v.SoundSeed) throw new InvalidDataException("This model requires one seed for all stages.");
            if (job.Output is null && (v.AdditionalPath is not null || v.AdditionalHash is not null)) throw new InvalidDataException("Unexpected duplicate in legacy music job.");
            var parent = Path.GetDirectoryName(Path.GetFullPath(v.ResultPath));
            if (v.LanguageSeed < 0 || v.SoundSeed < 0 || (job.SeparateTracks
                ? Path.GetDirectoryName(parent) != job.OutputFolder || Path.GetFileNameWithoutExtension(v.ResultPath) != "voice" || v.Stems is null || job.Output is null
                : parent != job.OutputFolder || v.Stems is not null))
                throw new InvalidDataException("Invalid music variant.");
            if (v.Stems is { } stems) {
                if (stems.Published && (!v.Completed || stems.MusicHash is null || stems.TextHash is null ||
                    v.AdditionalPath is not null && stems.AdditionalMusicHash is null)) throw new InvalidDataException("Incomplete song bundle receipt.");
                if (stems.Receipt is { } r) {
                    if (r.SourceHash != v.AudioHash || (!MusicSeparationRuntime.Classic(r) &&
                        !(flash && MusicSeparationRuntime.Matches(r))) ||
                        !double.IsFinite(r.Gain) || r.Gain is <= 0 or > 1) throw new InvalidDataException("Invalid separation receipt.");
                    foreach (var path in new[] { r.VoicePcm, r.MusicPcm })
                        if (!OwnsStage(path)) throw new InvalidDataException("Separation stage escapes job.");
                }
            }
            if (job.Output is { } output && (Path.GetExtension(v.ResultPath) != MusicOutputSettings.Extension(output.Format) ||
                (output.AdditionalFormat is { } additional ? v.AdditionalPath != Path.ChangeExtension(v.ResultPath, MusicOutputSettings.Extension(additional)) : v.AdditionalPath is not null)))
                throw new InvalidDataException("Invalid additional audio path.");
            if (job.Output is not null && v.Completed && (v.ResultHash is null || v.DurationSeconds is null ||
                v.AdditionalPath is not null && v.AdditionalHash is null)) throw new InvalidDataException("Missing completed audio receipt.");
            if (v.DurationSeconds is { } seconds && (!double.IsFinite(seconds) || seconds <= 0) ||
                v.GenerationSeconds is { } elapsed && (!double.IsFinite(elapsed) || elapsed < 0)) throw new InvalidDataException("Invalid audio timing.");
            if ((v.MelodyInputPath is null) != (v.MelodyInputHash is null)
                || v.MelodyInputHash is { } melodyHash && (melodyHash.Length != 64 || !melodyHash.All(Uri.IsHexDigit)))
                throw new InvalidDataException("Music.Midi.Invalid");
            if((v.EffectivePlanFile is null)!=(v.EffectivePlanHash is null))throw new InvalidDataException("Music.Score.Invalid");
            foreach (var path in new[] { v.PlanFile, v.AudioFile, v.MelodyInputPath, v.EffectivePlanFile }.OfType<string>())
                if (!OwnsStage(path))
                    throw new InvalidDataException("Music stage path escapes its job folder.");
        }
        if (job.Variants.Select(v => v.ResultPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != job.Variants.Length)
            throw new InvalidDataException("Duplicate music result path.");
    }
    private static string ArtistAndTitle(string artist, string title) =>
        string.Join(" — ", new[] { artist, title }.Where(value => value.Length > 0));

    private static string CleanTitle(string value, int maxLength)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = string.Concat(value.Trim().Take(maxLength).Select(c => invalid.Contains(c) ? '_' : c)).TrimEnd(' ', '.');
        if (name.Length > 0 && new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }
            .Contains(name.Split('.')[0], StringComparer.OrdinalIgnoreCase)) name = "_" + name;
        return name;
    }
    private static string UniquePath(string folder, string name, MusicOutputSettings? output)
    {
        for (var i = 0; i < 100000; i++)
        { var path = Path.Combine(folder, name + (i == 0 ? "" : "_" + i) + MusicOutputSettings.Extension(output?.Format ?? MusicAudioFormat.Wav));
            if (!File.Exists(path) && (output?.AdditionalFormat is not { } extra || !File.Exists(Path.ChangeExtension(path, MusicOutputSettings.Extension(extra))))) return path; }
        throw new IOException("No free music result name.");
    }
}
