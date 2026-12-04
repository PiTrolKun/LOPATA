using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services;

/// <summary>Completes a staged timing update when a reader releases an existing image.</summary>
internal sealed class ImageGenerationTiming(string directory)
{
    private sealed record Pending(string SessionDirectory, string RequestId, double Seconds, string OriginalHash, string StagedHash);
    internal static ImageGenerationTiming Default { get; } = new(Path.Combine(AppDataPaths.BaseDirectory, "ImageGenerationTiming"));

    internal static bool CanStamp(ImageGenerationRequest request) =>
        request.Seeds.Length == 1 && GenerationHistory.CurrentMeasure is
            { Kind: ImageGenerationCatalog.BackgroundKind, PublishedSeconds: null };

    private string Journal(string id) => Path.Combine(directory, id + ".json");
    private static string Stage(ImageGenerationRequest request) => Path.Combine(request.SessionDirectory, "." + request.Id + ".timing.pending");

    internal bool IsPending(ImageGenerationRequest request, int index) =>
        index == 0 && request.Seeds.Length == 1 && File.Exists(Stage(request)) && File.Exists(Journal(request.Id));

    internal void StampExisting(ImageGenerationRequest request, Func<double, IReadOnlyDictionary<string, string>> fields,
        int width, int height, CancellationToken token)
    {
        if (!Guid.TryParseExact(request.Id, "N", out _)) throw new ArgumentException("Invalid image timing request.");
        var journal = Journal(request.Id);
        using var lease = new BackgroundOperationStore(journal).TryOwnOperation()
            ?? throw new IOException("Image timing receipt is in use.");
        if (File.Exists(journal))
        {
            var pending = Read(journal);
            TryComplete(journal, pending, request, export: false);
            if (GenerationHistory.CurrentMeasure is { } clock) clock.PublishedSeconds = pending.Seconds;
            return;
        }

        var path = ImageGenerationOutput.PathFor(request, 0);
        var staging = Stage(request);
        SafeUpdatePath.RejectLinks(path);
        SafeUpdatePath.RejectLinks(staging);
        var temporary = staging + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(path, temporary, overwrite: false);
            var originalHash = Hash(temporary);
            var seconds = GenerationHistory.MeasurePublication(ImageGenerationCatalog.BackgroundKind)!.Value;
            var metadata = fields(seconds);
            if (request.OutputFormat == ImageGenerationFileFormat.Png)
                PngMetadataWriter.Write(temporary, metadata, token);
            else
                OutputImageMetadata.WriteXmp(temporary, ImageGenerationOutput.FormatId(request.OutputFormat),
                    width, height, metadata["XML:com.adobe.xmp"], token);
            var pending = new Pending(request.SessionDirectory, request.Id, seconds, originalHash, Hash(temporary));
            token.ThrowIfCancellationRequested();
            File.Move(temporary, staging, overwrite: true);
            BackgroundOperationStore.SaveAtomic(journal, pending);
            if (!TryComplete(journal, pending, request, export: false))
                OwnedProcessRegistry.Log("image_generation_timing_pending", ImageGenerationCatalog.BackgroundKind, detail: request.Id);
        }
        finally
        {
            File.Delete(temporary);
            if (!File.Exists(journal) && File.Exists(staging)) File.Delete(staging);
        }
    }

    internal async Task RunRecoveryAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            do
            {
                try { RecoverPending(token); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { OwnedProcessRegistry.Log("image_generation_timing_scan_failed", ImageGenerationCatalog.BackgroundKind, detail: error.GetType().Name); }
            }
            while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    internal void RecoverPending(CancellationToken token)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var journal in Directory.EnumerateFiles(directory, "*.json"))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(journal), "N", out _)) continue;
                using var lease = new BackgroundOperationStore(journal).TryOwnOperation();
                if (lease is null || !File.Exists(journal)) continue;
                var pending = Read(journal);
                var session = ImageGenerationSessionStore.Load(pending.SessionDirectory);
                var turn = session.Turns.SingleOrDefault(turn => turn.Request.Id == pending.RequestId);
                if (turn is null) throw new InvalidDataException("Image timing request is missing.");
                if (turn.Results.All(result => result.Index != 0)) continue;
                TryComplete(journal, pending, turn.Request, export: true);
            }
            catch (Exception error) when (error is InvalidDataException or JsonException or ArgumentException or
                FileNotFoundException or DirectoryNotFoundException)
            {
                OwnedProcessRegistry.Log("image_generation_timing_rejected", ImageGenerationCatalog.BackgroundKind, detail: error.GetType().Name);
                try { File.Move(journal, journal + ".rejected", overwrite: true); }
                catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException) { }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { OwnedProcessRegistry.Log("image_generation_timing_recovery_failed", ImageGenerationCatalog.BackgroundKind, detail: error.GetType().Name); }
        }
    }

    private Pending Read(string journal)
    {
        SafeUpdatePath.RejectLinks(journal);
        var pending = JsonSerializer.Deserialize<Pending>(File.ReadAllBytes(journal), BackgroundOperationStore.Options);
        if (pending is null || pending.RequestId != Path.GetFileNameWithoutExtension(journal) ||
            !Path.IsPathFullyQualified(pending.SessionDirectory) || !double.IsFinite(pending.Seconds) || pending.Seconds < 0 ||
            pending.OriginalHash is not { Length: 64 } || pending.StagedHash is not { Length: 64 })
            throw new InvalidDataException("Invalid image timing receipt.");
        SafeUpdatePath.RejectLinks(Path.Combine(pending.SessionDirectory, "session.json"));
        return pending;
    }

    private bool TryComplete(string journal, Pending pending, ImageGenerationRequest request, bool export)
    {
        if (request.Id != pending.RequestId || request.Seeds.Length != 1 ||
            !string.Equals(request.SessionDirectory, pending.SessionDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Image timing request does not match the receipt.");
        var path = ImageGenerationOutput.PathFor(request, 0);
        var staging = Stage(request);
        SafeUpdatePath.RejectLinks(path);
        SafeUpdatePath.RejectLinks(staging);
        var hash = Hash(path);
        if (hash != pending.StagedHash)
        {
            if (!File.Exists(staging) || Hash(staging) != pending.StagedHash)
                throw new InvalidDataException("Staged image timing file does not match the receipt.");
            if (hash != pending.OriginalHash)
            {
                File.Delete(staging);
                throw new InvalidDataException("Image was changed while its timing update was pending.");
            }
            try { File.Move(staging, path, overwrite: true); }
            catch (Exception error) when (error is (IOException or UnauthorizedAccessException) &&
                (error.HResult & 0xffff) is (5 or 32 or 33)) { return false; }
        }
        if (File.Exists(staging) && Hash(staging) == pending.StagedHash) File.Delete(staging);
        if (export)
        {
            var turn = ImageGenerationSessionStore.Load(request.SessionDirectory).Turns.Single(turn => turn.Request.Id == request.Id);
            ImageGenerationExport.Save(request, turn.Results.Single(result => result.Index == 0), this);
        }
        File.Delete(journal);
        return true;
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
