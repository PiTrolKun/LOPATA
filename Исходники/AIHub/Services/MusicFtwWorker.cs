using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services;

internal sealed class MusicFtwWorker(string modelsRoot, string variation) : IMusicYueWorker
{
    public event Action<string>? Log;
    public string? LastHardware { get; private set; }
    public string? LastRuntimePack { get; private set; }
    public string? LastRequestReceipt { get; private set; }

    internal static async Task VerifyAsync(string root, string id, CancellationToken token)
    {
        await ComponentLicenseGate.EnsureAsync(MusicModelVariants.GenerationComponents(id), token);
        foreach (var card in MusicFtwCatalog.Cards(root, id)) await VerifyAsync(card, token);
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
        await VerifyAsync(modelsRoot, variation, token);
        var tokenizer = await Task.Run(() => new MusicTokenizer(MusicTokenizerMetadata.Read(model, token)), token);
        request.CheckContext(tokenizer, token);
        var backend = ChooseBackend();
        LastHardware = backend.Device;
        LastRuntimePack = MusicFtwCatalog.RuntimePack + "/" + backend.Folder;
        LastRequestReceipt = null;
        Log?.Invoke($"[Hardware] FTW · {backend.Device} · {MusicFtwCatalog.Format(variation)} · Ruach {MusicFtwCatalog.RuntimeRevision}");

        var archive = MusicFtwCatalog.Cards(modelsRoot, variation).Single(c => c.ModelArtifactId == MusicFtwCatalog.RuntimeId);
        var path = Path.Combine(archive.InstallDirectory, archive.Files.Single().RelativePath);
        var stage = Path.Combine(Path.GetDirectoryName(outputPath)!, "ftw-" + Guid.NewGuid().ToString("N"));
        SafeUpdatePath.RejectLinks(stage);
        Directory.CreateDirectory(stage);
        try
        {
            Log?.Invoke("[FTW] Ruach yue-synth · " + backend.Folder);
            await UnpackEngineAsync(path, stage, backend.Folder, token);
            var rawAudio = Path.Combine(stage, "song.wav");
            var rawScore = Path.Combine(stage, "score.abc");
            var receipt = Path.Combine(stage, "song.json");
            await using (var stream = new FileStream(requestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await JsonSerializer.SerializeAsync(stream, BuildNativeRequest(request, settings), cancellationToken: token);

            var info = new ProcessStartInfo(Path.Combine(stage, "yue-synth.exe"))
            {
                WorkingDirectory = stage, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            MusicHardwareProbe.CleanEnvironment(info);
            foreach (var argument in new[] { "--model", model, "--vae", decoder, "--request", requestPath,
                "--device", backend.Device, "--out", rawAudio, "--score", rawScore,
                "--max-seq", MusicTextBudget.ContextSize.ToString(CultureInfo.InvariantCulture), "--vae-halo", "60" })
                info.ArgumentList.Add(argument);
            var actualScoreSeed = await RunAsync(info, backend, settings.SeparateLyricsGuidance, token);
            token.ThrowIfCancellationRequested();
            _ = MusicWaveFile.ReadDuration(rawAudio);
            if (scorePath is not null && (!File.Exists(rawScore) || new FileInfo(rawScore).Length is <= 0 or > 1_048_576))
                throw new InvalidDataException("Music.Ftw.MissingScore");
            var resultReceipt = Path.ChangeExtension(outputPath, ".json");
            if (!File.Exists(receipt)) throw new InvalidDataException("Music.Ftw.MissingReceipt");
            if (JsonNode.Parse(await File.ReadAllTextAsync(receipt, token)) is not JsonObject replay)
                throw new InvalidDataException("Music.Ftw.MissingReceipt");
            if (actualScoreSeed is { } seed && scorePath is not null) replay["plan_seed"] = seed;
            File.Move(receipt, resultReceipt);
            if (scorePath is not null) File.Move(rawScore, scorePath);
            File.Move(rawAudio, outputPath);
            LastRequestReceipt = replay.ToJsonString();
        }
        finally
        {
            try { Directory.Delete(stage, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log?.Invoke("[FTW] " + ex.Message); }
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

    private static async Task UnpackEngineAsync(string path, string destination, string backend, CancellationToken token)
    {
        SafeUpdatePath.RejectLinks(path);
        using var zip = ZipFile.OpenRead(path);
        var executable = zip.Entries.SingleOrDefault(entry =>
            entry.FullName.Replace('\\', '/').EndsWith($"/engine/{backend}/yue-synth.exe", StringComparison.OrdinalIgnoreCase)
            || entry.FullName.Replace('\\', '/').Equals($"engine/{backend}/yue-synth.exe", StringComparison.OrdinalIgnoreCase));
        if (executable is null) throw new InvalidDataException("Music.Ftw.RuntimePackage");
        var prefix = executable.FullName[..^executable.Name.Length];
        foreach (var entry in zip.Entries.Where(entry => entry.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
        {
            token.ThrowIfCancellationRequested();
            var name = entry.FullName[prefix.Length..];
            if (name.Contains('/') || name.Contains('\\') || name.Contains(':')
                || !name.Equals("yue-synth.exe", StringComparison.OrdinalIgnoreCase)
                && !name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
            using var input = entry.Open();
            await using var target = new FileStream(Path.Combine(destination, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(target, token);
        }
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
                throw new InvalidOperationException("Music.Ftw.RuntimeFailed\n" + string.Join(Environment.NewLine, tail));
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

    private static long? ParseSeed(string line, string prefix)
    {
        if (!line.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var seed = line.AsSpan(prefix.Length);
        var end = seed.IndexOfAny(' ', ',');
        if (end >= 0) seed = seed[..end];
        return long.TryParse(seed, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    }
}
