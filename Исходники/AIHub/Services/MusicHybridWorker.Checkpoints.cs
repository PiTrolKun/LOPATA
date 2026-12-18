using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lopata.Updates;

namespace AIHub.Services;

internal sealed partial class MusicHybridWorker
{
    private const string Mismatch = "Music.Hybrid.CheckpointMismatch";
    private const string Invalid = "Music.Hybrid.InvalidTransfer";
    private const string ScoreFile = ".plan.json";
    private const string CodesFile = ".codes.json";
    private const int Hz = MusicFlashResingRecipe.FramesPerSecond;

    private sealed record Score(string Abc, int RemovedGroups);
    private sealed record Performance(string Codes, string Style, string Plan, int Frames, string CodeHash);
    private sealed record Snapshot<T>(string Input, T Data, string Digest);

    // Every stage has its own identity. Decoder, denoising steps and sound seed do not
    // change the score or the codes, so a new take may safely reuse both checkpoints.
    private static string ScoreKey(MusicYueRequest input, MusicHybridSettings settings) => Hash(new
    {
        schema = 1, input.Style, input.Lyrics, input.LanguageSeed, input.DurationSeconds, input.DurationAutomatic,
        settings.PlanFtw, settings.ShortIntro, flash = MusicFlashCatalog.ModelRevision, ftw = MusicFtwCatalog.Revision,
        flashRuntime = MusicFlashCatalog.RuntimeRevision, ftwRuntime = MusicFtwCatalog.RuntimeRevision,
        adapter = MusicFlashRuntime.Adapter
    });

    private static string PerformanceKey(string key, Score score, MusicHybridSettings settings) =>
        Hash(new { key, score, settings.PerformanceFtw, enhance = settings.PerformanceFtw && settings.FlashStyle });

    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private static string HashText(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    internal static bool HasCheckpoints(string requestPath) =>
        File.Exists(requestPath + ScoreFile) && File.Exists(requestPath + CodesFile);

    internal static async Task CopyCheckpointsAsync(string sourceRequestPath, string destinationRequestPath, CancellationToken token)
    {
        if (!HasCheckpoints(sourceRequestPath)) throw new InvalidDataException(Mismatch);
        var plan = await ReadAsync<Score>(sourceRequestPath + ScoreFile, null, token);
        var codes = await ReadAsync<Performance>(sourceRequestPath + CodesFile, null, token);
        if (plan is null || codes is null) throw new InvalidDataException(Mismatch);
        ValidateScore(plan.Data.Abc);
        ValidateCodes(codes.Data);
        await SaveAsync(destinationRequestPath + ScoreFile, plan.Input, plan.Data, token);
        await SaveAsync(destinationRequestPath + CodesFile, codes.Input, codes.Data, token);
    }

    private static async Task<Snapshot<T>?> ReadAsync<T>(string path, string? key, CancellationToken token) where T : class
    {
        if (!File.Exists(path)) return null;
        SafeUpdatePath.RejectLinks(path);
        await using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > 4_194_304) throw new InvalidDataException(Mismatch);
        try
        {
            var saved = await JsonSerializer.DeserializeAsync<Snapshot<T>>(file, cancellationToken: token);
            if (saved?.Data is null || string.IsNullOrWhiteSpace(saved.Input) || (key is not null && saved.Input != key) ||
                saved.Digest != Hash(new { saved.Input, saved.Data }))
                throw new InvalidDataException(Mismatch);
            return saved;
        }
        catch (JsonException ex) { throw new InvalidDataException(Mismatch, ex); }
    }

    private static async Task SaveAsync<T>(string path, string key, T value, CancellationToken token) where T : class
    {
        var saved = new Snapshot<T>(key, value, Hash(new { Input = key, Data = value }));
        var previous = await ReadAsync<T>(path, key, token);
        if (previous is not null)
        {
            if (previous.Digest != saved.Digest) throw new InvalidDataException(Mismatch);
            return;
        }
        SafeUpdatePath.RejectLinks(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(file, saved, cancellationToken: token);
                file.Flush(true);
            }
            File.Move(temp, path);
        }
        finally { File.Delete(temp); }
    }

    private static void ValidateScore(string? score)
    {
        if (string.IsNullOrWhiteSpace(score) || Encoding.UTF8.GetByteCount(score) > 1_048_576 ||
            !score.Contains("\nK:", StringComparison.Ordinal) || !score.Contains('|'))
            throw new InvalidDataException(Invalid);
    }

    internal static int CountCodes(string tokens) =>
        MusicFlashRequest.ReadCodes(new JsonObject { ["music_tokens"] = tokens }, Invalid).Length;

    private static void ValidateCodes(Performance take)
    {
        if (string.IsNullOrEmpty(take.Codes) || take.Style is null || take.Plan is null ||
            take.Frames != CountCodes(take.Codes) || HashText(take.Codes) != take.CodeHash)
            throw new InvalidDataException(Mismatch);
    }

    private static string Text(JsonObject body, string key) =>
        body[key] is JsonValue entry && entry.TryGetValue<string>(out var text) ? text : "";

    private static void VerifyAudio(string path, int frames)
    {
        // The standard and x3 VAEs trim a few samples at the edge. A whole missing
        // 25 Hz frame is never a rounding difference.
        if (Math.Abs(MusicWaveFile.ReadDuration(path).TotalSeconds - frames / (double)Hz) > .01)
            throw new InvalidDataException(Invalid);
    }
}
