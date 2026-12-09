using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIHub.Services.VideoUpscale;

internal sealed class KandinskyRtxInput(FileStream stream, UpscalePart part) : IDisposable
{
    internal string Path => part.Path;
    internal string Sha256 => part.Sha256;
    public void Dispose() => stream.Dispose();
}

internal static class KandinskyRtxPreparation
{
    // Keep the original receipt fields so an older reader can still verify accepted output.
    private sealed record Binding(string SourceSha256, string Job, string? Crop, int Width, int Height, int Frames, string Rate);
    private sealed record Receipt(string Path, string Sha256, long Frames, int Width, int Height, Binding? Request,
        string? KandinskyInputSha256)
    {
        internal UpscalePart Part() => new(Path, Sha256, Frames, Width, Height);
    }

    internal delegate Task Render(string input, string output, string inputSha256,
        Func<string, CancellationToken, Task> validate, CancellationToken token);

    internal static async Task<KandinskyRtxInput> PrepareAsync(string source, string work, string? crop,
        int width, int height, int frames, Render render, Action<string> log, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var montage = File.OpenRead(source);
        var sourceHash = await KandinskyFfv1Verifier.HashAsync(montage, token);
        var binding = new Binding(sourceHash, Path.GetFullPath(work), crop, width, height, frames, "24/1");
        var preparation = RuntimeFileAudit.Contained(work, $"kandinsky-{sourceHash[..16]}-{width}x{height}-{frames}");
        Directory.CreateDirectory(preparation);
        var input = RuntimeFileAudit.Contained(preparation, "source.mkv");
        var sourceReceipt = RuntimeFileAudit.Contained(preparation, "source.json");
        var enhanced = RuntimeFileAudit.Contained(preparation, "enhanced.mkv");
        var enhancedReceipt = RuntimeFileAudit.Contained(preparation, "enhanced.json");
        var pendingReceipt = RuntimeFileAudit.Contained(preparation, "enhanced.pending.json");
        var (size, recovering) = ((width, height), false);

        try
        {
            var accepted = ReadReceipt(enhancedReceipt) ?? ReadReceipt(pendingReceipt);
            if (File.Exists(enhanced))
            {
                var existing = await AcceptOutputAsync(accepted);
                if (accepted?.KandinskyInputSha256 is { } inputHash) CleanAccepted(inputHash);
                return existing;
            }
        }
        catch (KandinskyFfv1IntegrityException error) { StartRecovery("enhanced", error); }

        var recoveryClock = recovering ? Stopwatch.StartNew() : null;
        KandinskyRtxInput result;
        string inputSha;
        using (var verifiedInput = await VerifySourceAsync())
        {
            inputSha = verifiedInput.Sha256;
            try { result = await ProduceAsync(inputSha, recovering); }
            catch (KandinskyFfv1IntegrityException error) when (!recovering)
            {
                StartRecovery("enhanced", error);
                recoveryClock = Stopwatch.StartNew();
                try { result = await ProduceAsync(inputSha, true); }
                catch (KandinskyFfv1IntegrityException repeated) { throw RecoveryFailed("enhanced", repeated); }
            }
            catch (KandinskyFfv1IntegrityException error) { throw RecoveryFailed("enhanced", error); }
        }
        // All of these files are owned by this attempt. Acceptance survives cleanup failures.
        CleanAccepted(inputSha);
        if (recoveryClock is not null) KandinskyFfv1Verifier.Report(log, "enhanced-recovery", recoveryClock, null, "resumed");
        return result;

        async Task<KandinskyRtxInput> VerifySourceAsync()
        {
            try
            {
                if (ReadReceipt(sourceReceipt) is { } saved)
                    return await OpenCheckedAsync(input, saved, binding, null, log, token);
                return await BuildSourceAsync(false);
            }
            catch (KandinskyFfv1IntegrityException error)
            {
                token.ThrowIfCancellationRequested();
                LogRecovery("source", error);
                ClearReceipt(sourceReceipt);
                var elapsed = Stopwatch.StartNew();
                try
                {
                    var sourceForKandinsky = await BuildSourceAsync(true);
                    KandinskyFfv1Verifier.Report(log, "source-recovery", elapsed, null, "resumed");
                    return sourceForKandinsky;
                }
                catch (KandinskyFfv1IntegrityException failed) { throw RecoveryFailed("source", failed); }
            }
        }

        async Task<KandinskyRtxInput> BuildSourceAsync(bool stock)
        {
            token.ThrowIfCancellationRequested();
            await UpscaleFfmpeg.RunAsync(false, ["-nostdin", "-v", "error", "-y", "-i", source, "-map", "0:v:0",
                "-vf", string.IsNullOrEmpty(crop) ? "setsar=1" : crop + ",setsar=1", "-frames:v",
                frames.ToString(CultureInfo.InvariantCulture), .. UpscaleMediaTools.Lossless, input], token);
            var file = Open(input);
            try
            {
                var checkedInput = await KandinskyFfv1Verifier.CheckAsync(file, frames, null, stock, "source", log, token);
                token.ThrowIfCancellationRequested();
                UpscaleStore.Save(sourceReceipt, CreateReceipt(checkedInput, binding));
                return new(file, checkedInput);
            }
            catch { file.Dispose(); throw; }
        }

        async Task<KandinskyRtxInput> ProduceAsync(string inputSha256, bool stock)
        {
            token.ThrowIfCancellationRequested();
            Receipt? checkedOutput = null;
            await render(input, enhanced, inputSha256, async (path, ct) =>
            {
                using var file = Open(path);
                var part = await KandinskyFfv1Verifier.CheckAsync(file, frames, size, stock, "before-move", log, ct);
                checkedOutput = CreateReceipt(part with { Path = enhanced }, binding, inputSha256);
                ct.ThrowIfCancellationRequested();
                UpscaleStore.Save(pendingReceipt, checkedOutput);
            }, token);
            return await AcceptOutputAsync(checkedOutput);
        }

        async Task<KandinskyRtxInput> AcceptOutputAsync(Receipt? receipt)
        {
            if (receipt is null)
                throw new KandinskyFfv1IntegrityException("FFV1 output has no matching checkpoint receipt.");
            var verified = await OpenCheckedAsync(enhanced, receipt, binding, size, log, token);
            try
            {
                token.ThrowIfCancellationRequested();
                UpscaleStore.Save(enhancedReceipt, receipt with { Request = binding });
                return verified;
            }
            catch { verified.Dispose(); throw; }
        }

        void StartRecovery(string stage, KandinskyFfv1IntegrityException error)
        {
            token.ThrowIfCancellationRequested();
            ClearReceipt(enhancedReceipt);
            ClearReceipt(pendingReceipt);
            File.Delete(enhanced);
            recovering = true;
            LogRecovery(stage, error);
        }

        void LogRecovery(string stage, KandinskyFfv1IntegrityException error)
        {
            log("DenoQuality.Ffv1Recovering");
            log($"FFV1 · {stage} · recovering from verified montage/checkpoints · {error.Message}");
        }

        InvalidDataException RecoveryFailed(string stage, KandinskyFfv1IntegrityException error)
        {
            token.ThrowIfCancellationRequested();
            VideoFailureReport.Record($"FFV1 · {stage} · recovery failed · {error.Message}");
            return new("DenoQuality.Ffv1RecoveryFailed", error);
        }

        void CleanAccepted(string inputSha256)
        {
            try
            {
                ClearReceipt(pendingReceipt);
                ClearReceipt(sourceReceipt);
                File.Delete(input);
                if (inputSha256.Length != 64 || !inputSha256.All(Uri.IsHexDigit)) return;
                var worker = KandinskyVsr.WorkerDirectory(enhanced, inputSha256, width, height);
                Lopata.Updates.SafeUpdatePath.RejectLinks(worker);
                if (!Directory.Exists(worker)) return;
                foreach (var file in Directory.EnumerateFiles(worker))
                    if (Regex.IsMatch(Path.GetFileName(file), @"^[0-9]{9}-[0-9]{2}\.(mkv|json)$")) File.Delete(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { log($"FFV1 · checkpoint cleanup deferred · {error.Message}"); }
        }
    }

    private static async Task<KandinskyRtxInput> OpenCheckedAsync(string path, Receipt receipt, Binding binding,
        (int Width, int Height)? size, Action<string> log, CancellationToken token)
    {
        if (!string.Equals(path, receipt.Path, StringComparison.OrdinalIgnoreCase) || receipt.Frames != binding.Frames
            || receipt.Width <= 0 || receipt.Height <= 0 || size is { } expected && (receipt.Width, receipt.Height) != expected
            || receipt.Request is { } saved && saved != binding)
            throw new KandinskyFfv1IntegrityException("FFV1 receipt does not match the current request.");

        var file = Open(path);
        try
        {
            var elapsed = Stopwatch.StartNew();
            var digest = await KandinskyFfv1Verifier.HashAsync(file, token);
            if (!string.Equals(digest, receipt.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new KandinskyFfv1IntegrityException("FFV1 SHA-256 differs from its accepted receipt.");
            // Legacy receipts predate strict decoder diagnostics and request binding.
            if (receipt.Request is null)
                await KandinskyFfv1Verifier.CheckAsync(file, receipt.Frames, (receipt.Width, receipt.Height), true,
                    "legacy-checkpoint", log, token);
            else KandinskyFfv1Verifier.Report(log, "checkpoint-hash", elapsed, null, "receipt-matched");
            return new(file, receipt.Part());
        }
        catch { file.Dispose(); throw; }
    }

    private static Receipt CreateReceipt(UpscalePart part, Binding request, string? inputSha = null) =>
        new(part.Path, part.Sha256, part.Frames, part.Width, part.Height, request, inputSha);

    private static Receipt? ReadReceipt(string path)
    {
        if (!File.Exists(path)) return null;
        try { return UpscaleStore.Load<Receipt>(path); }
        catch (Exception error) when (error is JsonException or InvalidDataException or FileNotFoundException) { return null; }
    }

    private static FileStream Open(string path)
    {
        Lopata.Updates.SafeUpdatePath.RejectLinks(path);
        try { return File.OpenRead(path); }
        catch (FileNotFoundException error) { throw new KandinskyFfv1IntegrityException("FFV1 checkpoint file is missing.", error); }
    }

    private static void ClearReceipt(string path)
    {
        File.Delete(path);
        File.Delete(path + ".previous");
    }
}
