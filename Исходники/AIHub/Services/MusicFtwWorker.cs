using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;
using AIHub.Services.MusicLora;
using Lopata.Updates;

namespace AIHub.Services;

internal sealed class MusicFtwWorker(string modelsRoot, string variation,
    string runtimeRevision = MusicFtwCatalog.RuntimeRevision, MusicFtwDecoder decoderProfile = MusicFtwDecoder.X3V1) : IMusicYueWorker
{
    public event Action<string>? Log;
    public string? LastHardware { get; private set; }
    public string? LastRuntimePack { get; private set; }
    public string? LastRequestReceipt { get; private set; }

    internal static async Task VerifyAsync(string root, string id, CancellationToken token,
        string revision = MusicFtwCatalog.RuntimeRevision, MusicFtwDecoder decoder = MusicFtwDecoder.X3V1)
    {
        var cards = MusicFtwCatalog.Cards(root, id, revision, decoder);
        await ComponentLicenseGate.EnsureAsync(cards.Select(card => card.ModelArtifactId).ToArray(), token);
        foreach (var card in cards) await VerifyAsync(card, token);
        VerifyEnginePackage(cards.Single(card => card.ModelArtifactId == MusicFtwCatalog.RuntimeId), token);
    }

    private static Task VerifyAsync(ManagedModelArtifactCard card, CancellationToken token)
    {
        var file = card.Files.Single();
        return RuntimeFileAudit.VerifyAsync(card.ModelArtifactId, card.InstallDirectory, card.Revision,
            [new(file.RelativePath, file.SizeBytes, file.Sha256)], token);
    }

    public Task PlanAsync(string model, MusicYueRequest request, string requestPath, string planPath, CancellationToken token) =>
        throw new NotSupportedException("FTW creates its checked score in the synthesis pass.");

    public Task SynthesizeAsync(string model, string decoder, MusicYueRequest request, string requestPath,
        string outputPath, CancellationToken token) => SynthesizeWithScoreAsync(model, decoder, request, requestPath, outputPath, null, token);

    internal async Task SynthesizeWithScoreAsync(string model, string decoder, MusicYueRequest request, string requestPath,
        string outputPath, string? scorePath, CancellationToken token)
    {
        using var operation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(line => Log?.Invoke(line));
        request.Validate();
        if (request.EffectiveExpert.Variation != variation || request.EffectiveExpert.Ftw is not { } settings)
            throw new InvalidDataException("Music.Ftw.InvalidSettings");
        if (settings.Decoder != decoderProfile) throw new InvalidDataException("Music.Ftw.InvalidSettings");
        await VerifyAsync(modelsRoot, variation, token, runtimeRevision, decoderProfile);
        var tokenizer = await Task.Run(() => new MusicTokenizer(MusicTokenizerMetadata.Read(model, token)), token);
        request.CheckContext(tokenizer, token);
        var body = (JsonObject)JsonSerializer.SerializeToNode(BuildNativeRequest(request, settings))!;
        await RenderPreparedAsync(model, decoder, body, requestPath, outputPath, scorePath,
            settings.SeparateLyricsGuidance, token, request.Loras);
    }

    // The operation has already audited its exact weight, VAE and runtime package.
    internal async Task RenderPreparedAsync(string model, string decoder, JsonObject request, string requestPath,
        string outputPath, string? scorePath, bool forceSeparation, CancellationToken token,
        IReadOnlyList<MusicLoraUse>? loras = null)
    {
        var useLora = loras is { Count: > 0 };
        // Ruach writes a zero-sample placeholder in plan-only mode. Only the ABC and
        // its matching receipt are results. Never publish that placeholder as audio.
        var planOnly = request["plan_only"]?.GetValue<bool>() == true;
        if (planOnly && (useLora || scorePath is null)) throw new InvalidDataException("Music.Ftw.InvalidSettings");
        if (useLora && runtimeRevision != MusicFtwCatalog.RuntimeRevision)
            throw new InvalidDataException("Music.Lora.Local.ServerRequired");
        var backend = ChooseBackend();
        LastHardware = backend.Device;
        LastRuntimePack = MusicFtwCatalog.RuntimePack + "/" + backend.Folder;
        LastRequestReceipt = null;
        Log?.Invoke($"[Hardware] FTW · {backend.Device} · {MusicFtwCatalog.Format(variation)} · Ruach {runtimeRevision}");

        var archive = MusicFtwCatalog.Cards(modelsRoot, variation, runtimeRevision, decoderProfile).Single(c => c.ModelArtifactId == MusicFtwCatalog.RuntimeId);
        var path = Path.Combine(archive.InstallDirectory, archive.Files.Single().RelativePath);
        // CUDA DLLs loaded from a deeply nested project directory can cross Win32 path limits.
        var engineStage = Directory.CreateTempSubdirectory("LOPATA-ftw-");
        var stage = engineStage.FullName;
        var tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        if (!string.Equals(engineStage.Parent?.FullName, tempRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Music.Ftw.RuntimePackage");
        SafeUpdatePath.RejectLinks(stage);
        try
        {
            var executable = useLora ? "yue-server.exe" : "yue-synth.exe";
            Log?.Invoke($"[FTW] Ruach {executable} · {backend.Folder}");
            await UnpackEngineAsync(path, stage, backend.Folder, executable, token);
            if (useLora)
                request["loras"] = await MusicFtwLoraServer.StageAsync(modelsRoot, variation,
                    Path.Combine(stage, "loras"), loras!, token);
            var rawAudio = Path.Combine(stage, "song.wav");
            var rawScore = Path.Combine(stage, "score.abc");
            var receipt = Path.Combine(stage, "song.json");
            var nativeRequestPath = Path.Combine(stage, "request.json");
            await using (var stream = new FileStream(requestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(stream, request, cancellationToken: token);
            long? actualScoreSeed;
            if (useLora)
            {
                var render = await MusicFtwLoraServer.RenderAsync(stage, model, decoder, backend.Folder, backend.Device,
                    request, forceSeparation, line => Log?.Invoke(line), token);
                rawAudio = render.Audio;
                receipt = render.Receipt;
                actualScoreSeed = render.ScoreSeed;
            }
            else
            {
                File.Copy(requestPath, nativeRequestPath);
                var info = CreateStartInfo(stage, executable);
                static string Native(string path) => path.Length >= 248 ? MusicFlashWorker.NativePath(path) : path;
                foreach (var argument in new[] { "--model", Native(model), "--vae", Native(decoder), "--request", Native(nativeRequestPath),
                    "--device", backend.Device, "--out", Native(rawAudio), "--score", Native(rawScore),
                    "--max-seq", MusicTextBudget.ContextSize.ToString(CultureInfo.InvariantCulture), "--vae-halo", "60" })
                    info.ArgumentList.Add(argument);
                actualScoreSeed = await RunAsync(info, backend, forceSeparation, token);
            }
            token.ThrowIfCancellationRequested();
            if (!planOnly) _ = MusicWaveFile.ReadDuration(rawAudio);
            if (!useLora && scorePath is not null && (!File.Exists(rawScore) || new FileInfo(rawScore).Length is <= 0 or > 1_048_576))
                throw new InvalidDataException("Music.Ftw.MissingScore");
            var resultReceipt = Path.ChangeExtension(outputPath, ".json");
            if (!File.Exists(receipt)) throw new InvalidDataException("Music.Ftw.MissingReceipt");
            if (JsonNode.Parse(await File.ReadAllTextAsync(receipt, token)) is not JsonObject replay)
                throw new InvalidDataException("Music.Ftw.MissingReceipt");
            if (useLora && scorePath is not null)
            {
                if (replay["abc"] is not JsonValue value || !value.TryGetValue<string>(out var abc) ||
                    string.IsNullOrWhiteSpace(abc) || Encoding.UTF8.GetByteCount(abc) > 1_048_576)
                    throw new InvalidDataException("Music.Ftw.MissingScore");
                await File.WriteAllTextAsync(rawScore, abc, token);
            }
            if (actualScoreSeed is { } seed && scorePath is not null) replay["plan_seed"] = seed;
            // Ruach does not include these synthesis options in every replay receipt.
            foreach (var key in new[] { "steps", "solver", "cot", "score_guard" })
                if (!replay.ContainsKey(key) && request[key] is { } option) replay[key] = option.DeepClone();
            await File.WriteAllTextAsync(resultReceipt, replay.ToJsonString(), token);
            if (scorePath is not null) File.Move(rawScore, scorePath);
            if (!planOnly) File.Move(rawAudio, outputPath);
            LastRequestReceipt = replay.ToJsonString();
        }
        finally
        {
            // Windows can keep a native DLL mapped briefly after the child exits.
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    SafeUpdatePath.RejectLinks(stage);
                    if (Directory.Exists(stage)) engineStage.Delete(recursive: true);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == 4) Log?.Invoke("[FTW] " + ex.Message);
                    else await Task.Delay(TimeSpan.FromMilliseconds(150 * (attempt + 1)));
                }
            }
        }
    }

    internal static object BuildNativeRequest(MusicYueRequest request, MusicFtwSettings settings) => new
    {
        style = request.Style, lyrics = request.Lyrics, abc = request.Abc, cot = request.EffectiveExpert.Cot,
        duration = request.DurationSeconds, lm_seed = request.LanguageSeed, seed = request.SoundSeed,
        abc_seed = settings.ScoreSeed ?? -2,
        lm_batch_size = 1, synth_batch_size = 1, output_format = "wav16",
        cfg_scale = request.EffectiveExpert.Get("cfg_scale"),
        cfg_lyrics = settings.SeparateLyricsGuidance ? settings.LyricsGuidance : -1,
        solver = request.EffectiveExpert.StudioSolver == "ab2" ? "multistep" : "midpoint",
        steps = request.EffectiveExpert.Integer("steps"), score_guard = settings.ScoreGuard,
        plan_retries = settings.PlanRetries, nar_pieces = settings.NarPieces,
        abc_sampling = request.EffectiveExpert.Sampling("abc_sampling", Math.Max(1, request.EffectivePlanLimit)),
        semantic_sampling = request.EffectiveExpert.Sampling("semantic_sampling", request.SequenceLimit)
    };

    internal static long? ReadScoreSeed(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var receipt = JsonDocument.Parse(json);
            var root = receipt.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            return Seed("plan_seed") ?? Seed("abc_seed");

            long? Seed(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
                value.TryGetInt64(out var seed) && seed >= 0 ? seed : null;
        }
        catch (JsonException) { return null; }
    }

    private sealed record Backend(string Folder, string Device);

    private static Backend ChooseBackend()
    {
        if (MusicFtwCatalog.Gpu() is { } gpu) return new(gpu.Folder, gpu.Device);
        if (!System.Runtime.Intrinsics.X86.Avx2.IsSupported) throw new PlatformNotSupportedException("Music.Ftw.HardwareMissing");
        return new("cpu", "CPU");
    }

    internal static void VerifyEnginePackage(ManagedModelArtifactCard card, CancellationToken token) =>
        VerifyEnginePackage(Path.Combine(card.InstallDirectory, card.Files.Single().RelativePath), ChooseBackend().Folder, token);

    internal static void VerifyEnginePackage(string path, string backend, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        SafeUpdatePath.RejectLinks(path);
        using var zip = ZipFile.OpenRead(path);
        _ = EngineFiles(zip, backend, "yue-synth.exe");
    }

    private static IReadOnlyDictionary<string, ZipArchiveEntry> EngineFiles(ZipArchive zip, string backend, string filename)
    {
        var executable = zip.Entries.SingleOrDefault(entry =>
            entry.FullName.Replace('\\', '/').EndsWith($"/engine/{backend}/{filename}", StringComparison.OrdinalIgnoreCase)
            || entry.FullName.Replace('\\', '/').Equals($"engine/{backend}/{filename}", StringComparison.OrdinalIgnoreCase));
        if (executable is null) throw new FileNotFoundException("Music.Ftw.RuntimePackage", $"engine/{backend}/{filename}");
        var prefix = executable.FullName[..^executable.Name.Length];
        var files = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries.Where(entry => entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            var name = entry.FullName[prefix.Length..];
            if (name.Contains('/') || name.Contains('\\') || name.Contains(':')
                || !name.Equals(filename, StringComparison.OrdinalIgnoreCase)
                && !name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
            if (!files.TryAdd(name, entry)) throw new InvalidDataException("Music.Ftw.RuntimePackage");
        }
        string[] required = [filename, "ggml.dll", "ggml-base.dll", "ggml-cpu.dll",
            "msvcp140.dll", "vcruntime140.dll", "vcruntime140_1.dll", "vcruntime140_threads.dll", "vcomp140.dll"];
        string[] accelerator = backend switch
        {
            "cuda" => ["ggml-cuda.dll", "cublas64_12.dll", "cublasLt64_12.dll", "cudart64_12.dll"],
            "vulkan" => ["ggml-vulkan.dll"],
            _ => []
        };
        foreach (var name in required.Concat(accelerator))
            if (!files.TryGetValue(name, out var entry) || entry.Length == 0)
                throw new FileNotFoundException("Music.Ftw.RuntimePackage", $"engine/{backend}/{name}");
        return files;
    }

    private static async Task UnpackEngineAsync(string path, string destination, string backend, string executable,
        CancellationToken token)
    {
        SafeUpdatePath.RejectLinks(path);
        using var zip = ZipFile.OpenRead(path);
        foreach (var (name, entry) in EngineFiles(zip, backend, executable))
        {
            token.ThrowIfCancellationRequested();
            using var input = entry.Open();
            await using var target = new FileStream(Path.Combine(destination, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(target, token);
        }
    }

    internal static ProcessStartInfo CreateStartInfo(string stage, string executable)
    {
        var info = new ProcessStartInfo(Path.Combine(stage, executable))
        {
            WorkingDirectory = stage, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        MusicHardwareProbe.CleanEnvironment(info);
        return info;
    }

    private async Task<long?> RunAsync(ProcessStartInfo info, Backend backend, bool forceSeparation, CancellationToken token)
    {
        using var process = await ApplicationInspector.StartWorkerAsync(info, "Music.FTW", token,
            backend.Folder, backend.Device);
        var tail = new Queue<string>();
        var lostSeparation = false;
        long? scoreSeed = null;
        var stderr = DrainAsync(process.StandardError, true);
        var stdout = DrainAsync(process.StandardOutput, false);
        try
        {
            await process.WaitForExitAsync(token);
            await Task.WhenAll(stderr, stdout);
            token.ThrowIfCancellationRequested();
            if (lostSeparation) throw new InvalidOperationException("Music.Ftw.SeparationDoesNotFit");
            if (process.ExitCode != 0)
            {
                var exit = $"[FTW] yue-synth exit 0x{process.ExitCode:X8}.";
                Log?.Invoke(exit);
                throw new InvalidOperationException("Music.Ftw.RuntimeFailed\n" + exit + "\n" + string.Join(Environment.NewLine, tail));
            }
            ApplicationInspector.WorkerFinished(process);
            return scoreSeed;
        }
        catch (Exception ex)
        {
            await ApplicationInspector.WorkerFailedAsync(process, ex, token,
                stderr.IsCompletedSuccessfully ? string.Join(Environment.NewLine, tail) : null);
            throw;
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None); }
            await Task.WhenAll(stderr, stdout);
        }

        async Task DrainAsync(StreamReader stream, bool isError)
        {
            while (await stream.ReadLineAsync() is { } line)
            {
                if (isError) { if (tail.Count == 12) tail.Dequeue(); tail.Enqueue(line); }
                Log?.Invoke(line);
                if (isError)
                {
                    if (ParseSeed(line, "[Pipeline] The score drawn on seed ") is { } initial) scoreSeed = initial;
                    else if (ParseSeed(line, "[Pipeline] the score of song 0 came whole on score seed ") is { } retried) scoreSeed = retried;
                }
                if (forceSeparation && line.StartsWith("[LM-KV] The lyrics sung at the guidance", StringComparison.Ordinal))
                {
                    lostSeparation = true;
                    if (!process.HasExited)
                    {
                        try { process.Kill(entireProcessTree: true); }
                        catch (InvalidOperationException) when (process.HasExited) { }
                    }
                }
            }
        }
    }

    internal static long? ParseSeed(string line, string prefix)
    {
        if (!line.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var seed = line.AsSpan(prefix.Length);
        var end = seed.IndexOfAny(' ', ',');
        if (end >= 0) seed = seed[..end];
        return long.TryParse(seed, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    }
}
