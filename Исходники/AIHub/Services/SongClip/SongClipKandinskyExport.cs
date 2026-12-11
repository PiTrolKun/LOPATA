using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.SongClip;

internal static class SongClipKandinskyExport
{
    internal const string InvalidSource = "SongClip.KandinskyExportInvalid";

    internal sealed record Source(string File, long Bytes, string Sha256);

    internal static Source? Find(SongClipStore store, SongClipProject project)
    {
        if (!Guid.TryParseExact(project.PendingAttemptId, "N", out _) ||
            project.Results.Any(result => result.Id == project.PendingAttemptId)) return null;

        try
        {
            var work = store.Resolve(project.Id, "attempts/" + project.PendingAttemptId);
            if (File.Exists(RuntimeFileAudit.Contained(work, "clip.mp4"))) return null;

            var file = RuntimeFileAudit.Contained(work, "montage-raw.mp4");
            if (!File.Exists(file)) return null;

            var snapshot = RuntimeFileAudit.Contained(work, "snapshot.json");
            var attempt = JsonSerializer.Deserialize<SongClipAttempt>(File.ReadAllText(snapshot));
            if (attempt is null || attempt.Id != project.PendingAttemptId || attempt.ProjectId != project.Id ||
                attempt.Model != H3MusicRunner.ModelId || !SongClipModes.IsDeno(attempt) ||
                attempt.Settings.Deno?.Quality.HasFlag(DenoQuality.Kandinsky) != true) return null;

            using var receipt = JsonDocument.Parse(File.ReadAllText(RuntimeFileAudit.Contained(work, "worker-result.json")));
            var data = receipt.RootElement;
            var bytes = data.GetProperty("outputBytes").GetInt64();
            var hash = data.GetProperty("outputSha256").GetString();
            return data.GetProperty("generationMode").GetString() == SongClipModes.Montage &&
                string.Equals(Path.GetFileName(data.GetProperty("output").GetString()), Path.GetFileName(file), StringComparison.OrdinalIgnoreCase) &&
                bytes > 0 && hash is { Length: 64 } && new FileInfo(file).Length == bytes
                ? new(file, bytes, hash) : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or
            InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        { return null; }
    }

    internal static async Task SaveAsync(Source source, string destination, CancellationToken token)
    {
        var target = Path.GetFullPath(destination);
        if (string.Equals(target, source.File, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(InvalidSource);

        var staging = Path.Combine(Path.GetDirectoryName(target)!, $".lopata-export-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var input = File.OpenRead(source.File))
            {
                if (input.Length != source.Bytes) throw new InvalidDataException(InvalidSource);
                await using var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                await input.CopyToAsync(output, token);
            }
            if (!string.Equals(await H3MontageBinding.HashAsync(staging, token), source.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(InvalidSource);
            token.ThrowIfCancellationRequested();
            File.Move(staging, target, true);
        }
        finally { File.Delete(staging); }
    }

    internal static async Task<FileStream> OpenVerifiedAsync(Source source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var input = File.OpenRead(source.File);
        try
        {
            if (input.Length != source.Bytes ||
                !Convert.ToHexString(await SHA256.HashDataAsync(input, token)).Equals(source.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(InvalidSource);
            return input;
        }
        catch
        {
            input.Dispose();
            throw;
        }
    }
}
