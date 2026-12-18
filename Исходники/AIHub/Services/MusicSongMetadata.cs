using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace AIHub.Services;

public static class MusicSongMetadata
{
    public static Dictionary<string, string> Create(MusicGenerationJob job, MusicGenerationVariant variant, int index)
    {
        var culture = CultureInfo.InvariantCulture;
        var studioProfile = job.Variation == MusicStudioRuntime.Variation
            ? MusicStudioRuntime.ResolveProfile(job.RuntimeRevision, job.RuntimePack) : null;
        var engineSetId = studioProfile?.EngineSetId ?? job.EngineSetId;
        var sequenceLimit = variant.EffectiveDurationLimitSeconds is { } limit && !MusicModelVariants.ExternalPipeline(job.Variation)
            ? (int)Math.Round(limit * 25) : job.Expert.SequenceLimit(job.DurationSeconds);
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            ["title"] = string.IsNullOrWhiteSpace(job.Title) ? System.IO.Path.GetFileNameWithoutExtension(variant.ResultPath) : job.ResultTitle,
            ["artist"] = job.Artist, ["comment"] = job.Comment,
            ["lyrics"] = job.Lyrics, ["LOPATA_STYLE"] = job.Style,
            ["date"] = job.CreatedAt.ToString("O", culture), ["track"] = (index + 1).ToString(culture),
            ["LOPATA_JOB"] = job.Id, ["LOPATA_MODEL"] = MusicModelVariants.Name(job.Variation),
            [MusicCoverProvenance.ModelTag] = MusicCoverProvenance.Model(job.Cover),
            [MusicCoverProvenance.SourceTag] = job.Cover is null ? "standard" : "generated",
            ["LOPATA_VARIATION"] = job.Variation, ["LOPATA_DECODER_REVISION"] = job.DecoderRevision,
            ["LOPATA_MODEL_REVISION"] = job.ModelRevision, ["LOPATA_RUNTIME_REVISION"] = job.RuntimeRevision,
            ["LOPATA_RUNTIME_PACK"] = variant.UsedRuntimePack ?? job.RuntimePack, ["LOPATA_VERSION"] = job.AppVersion,
            ["producer"] = EngineSetMetadataIdentity.Producer(job.AppVersion, engineSetId),
            ["encoded_by"] = "LOPATA",
            ["LOPATA_GGML_REVISION"] = job.Variation is MusicModelVariants.Bf16 or MusicStudioRuntime.Variation or MusicAceCatalog.Variation or MusicDiffRhythmCatalog.Variation or MusicHeartMuLaCatalog.Variation ? "" : MusicYueRuntime.GgmlRevision,
            ["LOPATA_AUDIO_RUNTIME"] = MusicAudioRuntime.Revision,
            ["LOPATA_LM_SEED"] = variant.LanguageSeed.ToString(culture),
            ["LOPATA_SEED"] = variant.SoundSeed.ToString(culture),
            ["LOPATA_DURATION_REQUEST_SECONDS"] = job.DurationAutomatic ? "auto" : job.DurationSeconds.ToString(culture),
            ["LOPATA_PARAMETERS"] = string.Join('\n', job.Expert.Values.Where(p => MusicModelVariants.SupportsParameter(job.Variation, p.Key)).OrderBy(p => p.Key).Select(p => p.Key + "=" +
                (p.Key == "lm_seed" ? variant.LanguageSeed : p.Key == "seed" ? variant.SoundSeed : p.Value).ToString("R", culture))) +
                (MusicModelVariants.ExternalPipeline(job.Variation) ? "\n" + string.Join('\n', job.Expert.TextValues.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value)) : "\ncot_mode=" + job.Expert.Cot + "\neffective_cfg=" + job.Expert.Guidance.ToString("R", culture) +
                "\nsemantic_output_limit=" + sequenceLimit.ToString(culture) +
                "\neffective_semantic_min_tokens=" + Math.Min(job.Expert.Integer("semantic_sampling.min_tokens"), sequenceLimit).ToString(culture))
        };
        if (job.Resing is { } resing)
        {
            result["LOPATA_OPERATION"] = MusicResingWork.Kind;
            result["LOPATA_RESING"] = JsonSerializer.Serialize(resing);
        }
        if (variant.EffectiveDurationLimitSeconds is { } effectiveDuration)
            result["LOPATA_DURATION_EFFECTIVE_LIMIT_SECONDS"] = effectiveDuration.ToString("R", culture);
        if (variant.DurationSeconds is { } actualDuration)
            result["LOPATA_DURATION_ACTUAL_SECONDS"] = actualDuration.ToString("R", culture);
        if (variant.DurationStopReason is { } stopReason)
            result["LOPATA_DURATION_STOP_REASON"] = stopReason;
        EngineSetMetadataIdentity.AddTags(result, engineSetId);
        if(variant.AceIdea is {} aceIdea)result["LOPATA_ACE_IDEA"]=JsonSerializer.Serialize(new {
            aceIdea.Idea.Id,aceIdea.Idea.Hash,aceIdea.Idea.Origin,aceIdea.Idea.Created,aceIdea.Idea.Seed,aceIdea.Idea.SourceJob,aceIdea.Idea.SourceVariant,
            aceIdea.Idea.SourceRevision,aceIdea.Idea.ModelRevision,aceIdea.Idea.RuntimeRevision,aceIdea.Preview,
            operation=aceIdea.Preview?"idea-preview":aceIdea.RetakeSeed is not null?"retake":"idea-render",
            base_seed=variant.SoundSeed,aceIdea.RetakeSeed,aceIdea.Variance,effective_hash=MusicAceIdeas.MusicAceIdea.Stamp(aceIdea.EffectiveData.Codes)
        });
        if (job.Scores is { } scores) result["LOPATA_SCORE"] = JsonSerializer.Serialize(new {
            variant.ScoreVersionId, selectedHash = variant.PlanHash, effectiveHash = variant.EffectivePlanHash,
            scores.Keep, scores.FollowSections, scores.LyricTiming,
            source = scores.Versions.FirstOrDefault(v => v.Id == variant.ScoreVersionId)?.Origin,
            adapter = MusicFlashCatalog.IsFlash(job.Variation) ? "ACE Music Flash ABC" :
                MusicFtwCatalog.IsFtw(job.Variation) ? "Ruach intro guard; checked ABC" : "Studio ABC; pinned parser c3e214f3; score helper 2"
        });
        if (job.Melody is { Enabled: true } melody) result["LOPATA_MELODY"] = JsonSerializer.Serialize(new {
            adapter = job.Variation == MusicStudioRuntime.Variation ? "bounded ABC; melody score" : "synthesized melody; ACE src_audio cover",
            melody.Bpm, melody.Numerator, melody.Denominator, melody.Notes, grid = "1/32", melody.ImportWarnings,
            source = System.IO.Path.GetFileName(melody.SourceName), variant.MelodyInputHash });
        if (job.Loras.Length > 0) result["LOPATA_LORAS"] = JsonSerializer.Serialize(job.Loras.Select<MusicLora.MusicLoraUse, object>(u => {
            if (u.Local is { } local) return new { u.Id, u.Revision, u.Strength, local.Name, local.Generated,
                Format = "ruach-ftw-nar", BaseRevision = local.Generated ? MusicLora.MusicFtwLoraFormat.BaseRevision : null };
            var d = MusicLora.MusicLoraCatalog.Find(u.Id); return new { u.Id, u.Revision, u.Strength, d.Repository,
                slots = d.Slots, Format = d.Variation == MusicAceCatalog.Variation ? d.Format : "native-engine",
                files = d.Files.Select(f => new { f.RelativePath, f.Sha256 }) };
        }));
        if (job.Loras.Length > 0 && job.Variation == MusicStudioRuntime.Variation)
            result["LOPATA_LORA_RUNTIME"] = MusicLora.MusicLoraStudioRuntime.Revision + "; sha256=" + MusicLora.MusicLoraStudioRuntime.ServerHash;
        if (job.Loras.Length > 0 && MusicFtwCatalog.IsFtw(job.Variation))
            result["LOPATA_LORA_RUNTIME"] = "Ruach yue-server " + job.RuntimeRevision;
        result["LOPATA_ENGINE_SET_HISTORY"] = studioProfile is not null
            ? job.EngineSetId is not null && job.EngineSetId != engineSetId ? "runtime-profile; conflicting-job-snapshot" : "runtime-profile"
            : engineSetId is null ? "unknown" : "job-snapshot";
        if (job.Wishes is { } wishes) {
            result["LOPATA_WISHES"] = JsonSerializer.Serialize(wishes);
            if (wishes.Selections.TryGetValue("genres", out var genres)) result["genre"] = string.Join("; ", genres);
        }
        if (MusicFlashCatalog.IsFlash(job.Variation)) {
            result.Remove("LOPATA_GGML_REVISION");
            if (job.AudioTask is not { Enabled: true, UsesGenerator: false }) {
                var source = job.FlashSource;
                result["LOPATA_OPERATION"] = job.Resing is not null ? MusicResingWork.Kind :
                    job.AudioTask is { Enabled: true } recording ? recording.Mode == MusicAudioTaskMode.Cover
                        ? "music.flash.cover" : "music.flash.style-voice" :
                    source is null ? MusicGenerationRunner.BackgroundKind :
                    source.CutSeconds is null ? "music.flash.replay" : "music.flash.continue";
                result["LOPATA_ENGINE_REVISION"] = job.RuntimeRevision;
                if (variant.FlashAssets is { } artifacts) {
                    result["LOPATA_GGML_REVISION"] = artifacts.GgmlRevision;
                    result["LOPATA_ADAPTER"] = "Serveurperso acemusic.cpp " + artifacts.Adapter;
                }
                result["LOPATA_PRECISION"] = "LM=BF16;DiT=BF16;decoder=F32";
                result["LOPATA_FLASH"] = JsonSerializer.Serialize(new {
                    sourceJob = job.Resing?.SourceJobId ?? source?.JobId, sourceVariant = job.Resing?.SourceVariant ?? source?.Variant,
                    requestedSeconds = job.Resing?.Start ?? source?.RequestedSeconds,
                    cutSeconds = job.Resing?.SourceCutSeconds ?? source?.CutSeconds,
                    replayHash = variant.FlashAssets?.ReplayHash, latentHash = variant.FlashAssets?.LatentHash,
                    scoreHash = variant.EffectivePlanHash ?? variant.PlanHash,
                    models = new[] {
                        new { role = source is { CutSeconds: null } ? "saved music codes" : "composer", revision = job.ModelRevision },
                        new { role = "DiT", revision = job.ModelRevision },
                        new { role = "audio decoder", revision = job.DecoderRevision }
                    }
                });
            }
        }
        if (MusicHeartMuLaCatalog.IsHeart(job.Variation)) {
            result.Remove("LOPATA_LM_SEED");
            result["LOPATA_ENGINE_REVISION"] = MusicHeartMuLaCatalog.SourceRevision;
            result["LOPATA_HEARTMULA_REQUEST"] = variant.ExecutionReceipt ?? "";
            result["LOPATA_ADAPTER"] = "HeartMuLa author API; Windows eager execution and device-aware release";
        }
        if (MusicDiffRhythmCatalog.IsDiff(job.Variation)) {
            result.Remove("LOPATA_LM_SEED");
            result["LOPATA_ENGINE_REVISION"] = MusicDiffRhythmCatalog.SourceRevision;
            result["LOPATA_DIFFRHYTHM_REQUEST"] = variant.ExecutionReceipt ?? "";
            result["LOPATA_ADAPTER"] = "DiffRhythm2 author pipeline; " +
                (job.Expert.Integer("experimental_ru") == 1 ? "experimental Russian eSpeak frontend v1 enabled" : "author EN/ZH frontend");
        }
        if (MusicAceCatalog.IsAce(job.Variation)) {
            result.Remove("LOPATA_LM_SEED");
            result["LOPATA_ACE_REQUEST"] = PublicAceReceipt(variant.ExecutionReceipt);
            result["LOPATA_ADAPTER"] = "official Python API; LM="+(variant.AceIdea is null?"1.7B/PyTorch":"saved 5Hz codes; planning skipped")+"; task=" + (job.Melody?.Enabled == true ? "MIDI-cover" : job.AudioTask?.Mode.ToString() ?? "text2music") + "; batch=1; no lyric rewrite";
        }
        if (job.Variation == MusicModelVariants.Bf16) {
            result.Remove("LOPATA_LM_SEED");
            result["LOPATA_PRECISION"] = "generator=bfloat16;vae=float32;quantization=none";
            result["LOPATA_ADAPTER"] = "yue2-infer-0.1.5;torch-eager;offload_ar=true;ode_method=midpoint;context=24576";
        }
        if (job.Variation == MusicStudioRuntime.Variation) {
            var profile = studioProfile!;
            result["LOPATA_ENGINE_REVISION"] = profile.EngineRevision;
            result["LOPATA_STUDIO_SOURCE"] = profile.SourceRevision;
            result["LOPATA_PRECISION"] = "generator=Q8_0;vae=F32";
            result["LOPATA_ADAPTER"] = "nar_lora_joint_v9.safetensors;revision=" + MusicStudioRuntime.CompanionRevision;
            result["LOPATA_STUDIO_POLICY"] = profile.OutputPolicy;
            result["LOPATA_STUDIO_SOLVER"] = job.Expert.StudioSolver;
            if (variant.ExecutionReceipt is { Length: > 0 } receipt) result["LOPATA_STUDIO_REQUEST"] = receipt;
        }
        if (job.Expert.Tuning is { } tuning) result["LOPATA_TUNING"] = JsonSerializer.Serialize(tuning);
        if (job.Expert.Hybrid is { } hybrid)
        {
            static object Role(bool ftw) => ftw
                ? new { model = MusicFtwCatalog.Bf16, revision = MusicFtwCatalog.Revision }
                : new { model = MusicFlashCatalog.Variation, revision = MusicFlashCatalog.ModelRevision };
            result.Remove("LOPATA_GGML_REVISION");
            result["LOPATA_OPERATION"] = "music.hybrid";
            result["LOPATA_PRECISION"] = "BF16";
            result["LOPATA_HYBRID_SETTINGS"] = JsonSerializer.Serialize(hybrid);
            result["LOPATA_HYBRID_ROLES"] = JsonSerializer.Serialize(new {
                composition = Role(hybrid.PlanFtw), performance = Role(hybrid.PerformanceFtw),
                style = hybrid.PerformanceFtw && hybrid.FlashStyle ? Role(false) : null,
                sound = Role(hybrid.SoundFtw), decoder = !hybrid.SoundFtw ? MusicFlashCatalog.DecoderFile
                    : hybrid.StudioDecoder ? MusicComponentCatalog.DecoderId : MusicFtwCatalog.DecoderId,
                decoderRevision = job.DecoderRevision
            });
        }
        if (job.Expert.Ftw is { } ftw)
        {
            result.Remove("LOPATA_GGML_REVISION");
            result["LOPATA_ENGINE_REVISION"] = job.RuntimeRevision;
            result["LOPATA_ADAPTER"] = "Ruach yue-synth; " + MusicFtwDecoders.Get(ftw.Decoder).DisplayName;
            result["LOPATA_PRECISION"] = MusicFtwCatalog.Format(job.Variation);
            result["LOPATA_FTW_SETTINGS"] = JsonSerializer.Serialize(ftw);
            result[MusicFtwPassport.Tag] = MusicFtwPassport.Create(job, variant);
            result["LOPATA_FTW_SOLVER"] = job.Expert.StudioSolver;
            if (variant.ExecutionReceipt is { } replay && job.Expert.Cot != "off")
            {
                using var json = JsonDocument.Parse(replay);
                if (json.RootElement.TryGetProperty("plan_seed", out var seed) && seed.TryGetInt64(out var actual))
                    result["LOPATA_SCORE_SEED"] = actual.ToString(culture);
            }
        }
        if (job.Output is { } output) result["LOPATA_OUTPUT"] = JsonSerializer.Serialize(output);
        if (job.ProjectId is { } project) {
            result["LOPATA_PROJECT"] = project;
            result["LOPATA_PROJECT_NAME"] = job.ProjectName ?? "";
            result["LOPATA_PROJECT_STEP"] = job.ProjectStep!.Value.ToString(culture);
        }
        if (variant.Hardware is { Length: > 0 }) result["LOPATA_HARDWARE"] = variant.Hardware;
        if (variant.PlanHardware is { Length: > 0 }) result["LOPATA_PLAN_HARDWARE"] = variant.PlanHardware;
        if ((GenerationHistory.ActiveSeconds ?? variant.GenerationSeconds) is { } seconds)
            result["LOPATA_GENERATION_SECONDS"] = seconds.ToString("0.###", culture);
        if (job.AudioTask is { Enabled: true } transform) {
            result["LOPATA_AUDIO_OPERATION"] = JsonSerializer.Serialize(transform.PublicReceipt());
            result["LOPATA_AUDIO_PROCESSING"] = variant.AudioTask?.Detail ?? "";
            if (!transform.UsesGenerator) {
                foreach (var key in new[] { "LOPATA_VARIATION", "LOPATA_DURATION_REQUEST_SECONDS", "LOPATA_MODEL", "LOPATA_MODEL_REVISION", "LOPATA_DECODER_REVISION", "LOPATA_RUNTIME_REVISION", "LOPATA_RUNTIME_PACK", "LOPATA_ENGINE_REVISION", "LOPATA_STUDIO_SOURCE", "LOPATA_STUDIO_POLICY", "LOPATA_STUDIO_SOLVER", "LOPATA_PRECISION", "LOPATA_PARAMETERS", "LOPATA_LORAS", "LOPATA_LORA_RUNTIME", "LOPATA_SEED", "LOPATA_LM_SEED", "LOPATA_ACE_REQUEST", "LOPATA_STUDIO_REQUEST" }) result.Remove(key);
                result.Remove("LOPATA_DURATION_EFFECTIVE_LIMIT_SECONDS");
                result.Remove("LOPATA_DURATION_STOP_REASON");
                result.Remove("LOPATA_FTW_SETTINGS");
                result.Remove(MusicFtwPassport.Tag);
                result.Remove("LOPATA_FTW_SOLVER");
                result.Remove("LOPATA_SCORE_SEED");
                result["LOPATA_ADAPTER"] = "LOPATA PCM soft pause gate / peak normalization; no music generation model used; input model history unknown";
            }
        }
        return result.Where(p => p.Value.Length > 0).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
    }
    private static string PublicAceReceipt(string? receipt)
    {
        if (string.IsNullOrEmpty(receipt)) return "";
        var node = System.Text.Json.Nodes.JsonNode.Parse(receipt);
        if (node?["initialization"] is System.Text.Json.Nodes.JsonObject init) { init.Remove("project_root"); init.Remove("config_path"); }
        if (node?["request"]?["params"] is System.Text.Json.Nodes.JsonObject parameters) { parameters.Remove("src_audio"); parameters.Remove("reference_audio"); }
        if (node?["request"] is System.Text.Json.Nodes.JsonObject body) body.Remove("audio_task");
        foreach (var bank in new[] { node?["loras"], node?["request"]?["loras"] }.OfType<System.Text.Json.Nodes.JsonArray>())
            foreach (var item in bank.OfType<System.Text.Json.Nodes.JsonObject>()) item.Remove("directory");
        return node?.ToJsonString() ?? "";
    }
    public static string AppVersion => Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion.Split('+')[0] ?? "unknown";
    public static string FfMetadata(IReadOnlyDictionary<string, string> values)
    {
        var text = new StringBuilder(";FFMETADATA1\n");
        foreach (var item in values) text.Append(Escape(item.Key)).Append('=').Append(Escape(item.Value)).Append('\n');
        return text.ToString();
    }
    private static string Escape(string text)
    {
        if (text.Contains('\0')) throw new System.IO.InvalidDataException("Audio tags cannot contain NUL characters.");
        return text.Replace("\\", "\\\\").Replace("=", "\\=").Replace(";", "\\;").Replace("#", "\\#").Replace("\r", "\\\r").Replace("\n", "\\\n");
    }
}
