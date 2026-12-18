using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AIHub.Services;

public sealed record MusicYueRequest(string Style, string Lyrics, int LanguageSeed, int SoundSeed, int DurationSeconds = 360)
{
    public string Abc { get; init; } = "";
    public bool FollowScoreSections { get; init; }
    public bool ScoreLyricTiming { get; init; }
    public int PlanTokenLimit { get; init; } = 4096;
    public MusicExpertSettings? Expert { get; init; }
    public AIHub.Models.MusicWishSnapshot? Wishes { get; init; }
    public MusicLora.MusicLoraUse[] Loras { get; init; } = [];
    public bool DurationAutomatic { get; init; }
    public bool UseNativeDurationPolicy { get; init; }
    internal (int Score, int Sound)? FittedDurationBudget { get; init; }
    internal bool ExpandsStudioBudget => UseNativeDurationPolicy && DurationSeconds > MusicDurationPolicy.LegacySeconds &&
        EffectiveExpert.Variation == MusicStudioRuntime.Variation &&
        MusicDurationPolicy.MaximumManualSeconds(EffectiveExpert.Variation, StudioRuntimeRevision) > MusicDurationPolicy.LegacySeconds;
    public string? StudioRuntimeRevision { get; init; }
    public string? StudioRuntimePack { get; init; }
    public MusicAudioTask? AudioTask { get; init; }
    internal MusicFlashInput? FlashInput { get; init; }
    public MusicAceIdeas.MusicAceIdeaUse? AceIdea {get;init;}
    public MusicExpertSettings EffectiveExpert => Expert ?? new();
    public int EffectivePlanLimit => FittedDurationBudget?.Score ?? MusicDurationPolicy.ScoreTokens(this);
    public int SequenceLimit => FittedDurationBudget?.Sound ?? MusicDurationPolicy.SequenceTokens(this);
    public string Instruction => EffectiveExpert.Instruction;
    public object NativeRequest => new { style = Style, lyrics = Lyrics, abc = Abc, cot = EffectiveExpert.Cot, duration = DurationSeconds,
        lm_seed = LanguageSeed, seed = SoundSeed, steps = EffectiveExpert.Integer("steps"), lm_batch_size = 1, synth_batch_size = 1,
        cfg_scale = EffectiveExpert.Get("cfg_scale"), peak_clip = EffectiveExpert.Integer("peak_clip"),
        output_format = "wav16", abc_sampling = EffectiveExpert.Sampling("abc_sampling", Math.Max(1, EffectivePlanLimit)),
        semantic_sampling = EffectiveExpert.Sampling("semantic_sampling", SequenceLimit) };
    public int OutputReserve => checked(EffectivePlanLimit + SequenceLimit);
    private int MinimumScoreTokens => EffectivePlanLimit == 0 ? 0 :
        Math.Min(EffectivePlanLimit, Math.Max(32, EffectiveExpert.Integer("abc_sampling.min_tokens")));
    private int MinimumSoundTokens => Math.Min(SequenceLimit, MusicDurationPolicy.FramesPerSecond);

    internal int EditorOutputReserve => !ExpandsStudioBudget ? OutputReserve :
        checked(MinimumScoreTokens + (DurationAutomatic ? MinimumSoundTokens : SequenceLimit));

    public void CheckContext(IMusicTokenizer tokenizer, CancellationToken token) =>
        _ = FitContext(tokenizer, Style, token);

    internal MusicYueRequest FitContext(IMusicTokenizer tokenizer, string effectiveStyle, CancellationToken token)
    {
        Validate();
        var prefix = checked(tokenizer.Count(MusicTextBudget.BuildText(Lyrics, effectiveStyle, Instruction), token) + 2);
        var hasScore = !string.IsNullOrWhiteSpace(Abc);
        var room = MusicTextBudget.FillLimit - prefix - (hasScore ? checked(tokenizer.Count(Abc, token) + 2) : 0);
        if (!ExpandsStudioBudget)
        {
            if (room < (hasScore ? SequenceLimit : OutputReserve))
                throw new InvalidDataException("Music request exceeds the context budget including generated output.");
            return this;
        }

        var scoreFloor = hasScore ? 0 : MinimumScoreTokens;
        var soundRoom = room - scoreFloor;
        if (soundRoom < (DurationAutomatic ? MinimumSoundTokens : SequenceLimit))
            throw new MusicDurationContextException(Math.Max(0, soundRoom / MusicDurationPolicy.FramesPerSecond));

        var sound = Math.Min(SequenceLimit, soundRoom);
        var score = hasScore ? 0 : Math.Min(EffectivePlanLimit, room - sound);
        return this with { FittedDurationBudget = (score, sound) };
    }
    public void Validate()
    {
        Expert?.Validate(); MusicLora.MusicLoraCatalog.Validate(Loras, EffectiveExpert.Variation);
        var maximum = UseNativeDurationPolicy || MusicFtwCatalog.IsFtw(EffectiveExpert.Variation)
            ? MusicDurationPolicy.MaximumManualSeconds(EffectiveExpert.Variation, StudioRuntimeRevision)
            : MusicDurationPolicy.LegacySeconds;
        if (LanguageSeed < 0 || SoundSeed < 0 || DurationSeconds < 1 || DurationSeconds > maximum || PlanTokenLimit is < 32 or > 4096)
            throw new ArgumentOutOfRangeException(nameof(DurationSeconds), "YuE2 seeds and duration must be fixed before execution.");
    }
}

internal interface IMusicPreviewSource
{
    event Action<byte[], double, bool>? Preview;
}

/// <summary>One owned CLI process per stage. Completed plan files can survive a cancelled synthesis.</summary>
public interface IMusicYueWorker
{
    string? LastHardware => null;
    string? LastRuntimePack => null;
    string? LastRequestReceipt => null;
    event Action<string>? Log;
    Task PlanAsync(string model, MusicYueRequest request, string requestPath, string planPath, CancellationToken token);
    Task SynthesizeAsync(string model, string decoder, MusicYueRequest request, string requestPath, string outputPath, CancellationToken token);
}
public sealed class MusicYueWorker(string runtimeDirectory) : IMusicYueWorker
{
    public event Action<string>? Log;
    public event Action<MusicHardwareChoice>? HardwareChanged;
    public string? LastHardware { get; private set; }
    public string? LastRuntimePack { get; private set; }
    public async Task PlanAsync(string model, MusicYueRequest request, string requestPath, string planPath, CancellationToken token)
    {
        using var auditOperation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(line => Log?.Invoke(line));
        request.Validate();
        await PrepareAsync(model, request, token);
        await WriteRequestAsync(requestPath, request, token);
        await RunStageAsync("yue-plan.exe", model, DecoderBesideModel(model), request, requestPath, planPath, false, token);
        var plan = await File.ReadAllTextAsync(planPath, Encoding.UTF8, token);
        if (string.IsNullOrWhiteSpace(plan) || new FileInfo(planPath).Length > 1_048_576)
            throw new InvalidDataException("YuE2 produced no usable musical plan.");
    }
    public async Task SynthesizeAsync(string model, string decoder, MusicYueRequest request, string requestPath,
        string outputPath, CancellationToken token)
    {
        using var auditOperation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(line => Log?.Invoke(line));
        request.Validate();
        if (request.EffectiveExpert.Cot != "off" && string.IsNullOrWhiteSpace(request.Abc))
            throw new InvalidDataException("A saved musical plan is required before synthesis.");
        await PrepareAsync(model, request, token);
        await VerifyModelAsync(decoder, MusicComponentCatalog.DecoderId, token);
        await WriteRequestAsync(requestPath, request, token);
        await RunStageAsync("yue-synth.exe", model, decoder, request, requestPath, outputPath, true, token);
        _ = MusicWaveFile.ReadDuration(outputPath);
    }
    private async Task PrepareAsync(string model, MusicYueRequest request, CancellationToken token)
    {
        string[] components = MusicYueRuntime.IsCuda(runtimeDirectory)
            ? [MusicYueRuntime.ComponentId, MusicYueRuntime.CudaComponentId, MusicYueRuntime.VulkanComponentId, MusicComponentCatalog.ModelId, MusicComponentCatalog.DecoderId]
            : [MusicYueRuntime.ComponentId, MusicComponentCatalog.ModelId, MusicComponentCatalog.DecoderId];
        await ComponentLicenseGate.EnsureAsync(components, token);
        await MusicYueRuntime.VerifyAsync(runtimeDirectory, token);
        await VerifyModelAsync(model, MusicComponentCatalog.ModelId, token);
        if (!System.Runtime.Intrinsics.X86.Avx2.IsSupported) throw new PlatformNotSupportedException("This YuE2 CPU build requires AVX2.");
        await Task.Run(() => request.CheckContext(new MusicTokenizer(MusicTokenizerMetadata.Read(model, token)), token), token);
    }
    private static string DecoderBesideModel(string model)
    {
        // Cards retain their canonical installation layout; never guess a sibling file name.
        var modelsRoot = Directory.GetParent(Path.GetDirectoryName(model)!)!.Parent!.Parent!.FullName;
        var card = MusicComponentCatalog.CreateCards(modelsRoot).Single(c => c.ModelArtifactId == MusicComponentCatalog.DecoderId);
        return Path.Combine(card.InstallDirectory, card.Files.Single().RelativePath);
    }
    private async Task RunStageAsync(string executable, string model, string decoder, MusicYueRequest request,
        string requestPath, string outputPath, bool synthesis, CancellationToken token)
    {
        if (File.Exists(outputPath)) throw new IOException("Music stage output already exists.");
        var choice = await MusicHardwareProbe.CheckAsync(runtimeDirectory, model, decoder, request, synthesis, token, line => Log?.Invoke(line));
        await MusicGpuFallback.ExecuteAsync(choice, async selected =>
        {
            HardwareChanged?.Invoke(selected);
            LastHardware = selected.Device.Backend + ": " + selected.Device.Description + " (" + selected.Device.Name +
                "; driver=" + selected.Device.Driver + "; capability=" + selected.Device.Capability + ")";
            var directory = selected.Device.Backend == "CPU" ? MusicYueRuntime.DirectoryForPack(MusicYueRuntime.CpuPack) : runtimeDirectory;
            LastRuntimePack = Path.GetFileName(directory);
            await MusicYueRuntime.VerifyAsync(directory, token);
            var temporary = outputPath + "." + Guid.NewGuid().ToString("N") + ".part";
            var args = new List<string> { "--model", model, "--request", requestPath, "--out", temporary,
                "--max-seq", selected.Demand.ContextTokens.ToString(System.Globalization.CultureInfo.InvariantCulture) };
            if (synthesis) { args.Add("--vae"); args.Add(decoder); }
            try { await RunAsync(directory, selected.Device, executable, args, token); File.Move(temporary, outputPath, false); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }, async () => await MusicHardwareProbe.CheckAsync(runtimeDirectory, model, decoder, request, synthesis, token,
            line => Log?.Invoke(line), "GpuFailed"), line => Log?.Invoke(line), token);
    }
    private static async Task VerifyModelAsync(string path, string id, CancellationToken token)
    {
        var card = MusicComponentCatalog.CreateCards("").Single(c => c.ModelArtifactId == id);
        var expected = card.Files.Single();
        await RuntimeFileAudit.VerifyAsync(id, Path.GetDirectoryName(path)!, card.Revision,
            [new(Path.GetFileName(path), expected.SizeBytes, expected.Sha256)], token);
    }
    private static async Task WriteRequestAsync(string path, MusicYueRequest request, CancellationToken token)
    {
        // New requests only: never silently replace the durable request of a prior attempt.
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(stream, request.NativeRequest, cancellationToken: token);
        await stream.FlushAsync(token);
        stream.Flush(flushToDisk: true);
    }
    private async Task RunAsync(string directory, MusicDevice device, string executable, IReadOnlyList<string> arguments, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(Path.Combine(directory, executable))
        { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            RedirectStandardOutput = true, StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        MusicHardwareProbe.CleanEnvironment(info); info.Environment["GGML_BACKEND"] = device.Name;
        using var process = await ApplicationInspector.StartWorkerAsync(info, "Music.YuE2", token,
            device.Backend, device.Backend == "CPU" ? "cpu" : device.Name);
        var tail = new StringBuilder();
        var output = DrainAsync(process.StandardOutput, false);
        var errors = DrainAsync(process.StandardError, true);
        try
        {
            await process.WaitForExitAsync(token);
            await Task.WhenAll(output, errors);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                var diagnostic = $"YuE2 {executable} exited with {process.ExitCode}: {tail}";
                if (device.Backend != "CPU" && MusicHardwarePolicy.IsRecoverableGpuFailure(diagnostic)) throw new MusicGpuException(diagnostic);
                throw new InvalidOperationException(diagnostic);
            }
            ApplicationInspector.WorkerFinished(process);
        }
        catch (Exception error)
        {
            await ApplicationInspector.WorkerFailedAsync(process, error, token, errors.IsCompletedSuccessfully ? tail.ToString() : null);
            throw;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                // No cancelled token: pause is confirmed only once the model process has actually exited.
                await process.WaitForExitAsync(CancellationToken.None);
            }
            await Task.WhenAll(output, errors);
        }
        async Task DrainAsync(StreamReader reader, bool error)
        {
            while (await reader.ReadLineAsync() is { } line)
            {
                if (line.Length > 4096) line = line[..4096];
                if (error) { tail.AppendLine(line); if (tail.Length > 4096) tail.Remove(0, tail.Length - 4096); }
                try { Log?.Invoke(line); }
                catch (Exception callback) { OwnedProcessRegistry.Log("music_log_callback_failed", "Music.YuE2", detail: callback.GetType().Name); }
            }
        }
    }
}
