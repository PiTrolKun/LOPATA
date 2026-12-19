using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

internal static partial class SoundWorkshopAudio
{
    internal const string SeparationKind = "sound-workshop.separate";
    private sealed record SeparationJob(Guid Id, SoundWorkshopSource Project, string SourceHash);
    private sealed record PairReceipt(string SourceHash, string VoiceHash, string MusicHash);

    internal static void RegisterBackground(BackgroundOperationController controller) =>
        controller.Register(SeparationKind, (state, token) =>
        {
            var job = state.Input.Deserialize<SeparationJob>();
            if (job?.Project is null || state.Project != job.Project.Id || job.Id == Guid.Empty)
                throw new BackgroundOperationFailedException("SoundWorkshop.Audio.Invalid");
            return RunSeparationAsync(job, state.Title, null, token, state);
        });

    internal sealed class MissingSeparatorException(long bytes)
        : InvalidOperationException("SoundWorkshop.Audio.SeparatorMissing")
    {
        public long MissingBytes { get; } = bytes;
    }

    /// <summary>Reuse the installed music worker only. No acquisition plan, downloads or new model distribution.</summary>
    public static async Task<(string VoicePath, string MusicPath)> SeparateAsync(string path, CancellationToken token,
        Action<string>? log = null, string? title = null, SoundWorkshopSource? project = null)
    {
        token.ThrowIfCancellationRequested();
        path = AudioPath(path);
        _ = await Task.Run(InstalledDevice, token);
        // A bad file or a declined component notice must not leave the global queue waiting.
        using var operation = ComponentAudit.CaptureOperation();
        await Runtime.PrepareAsync(token);
        try { _ = await InspectAsync(path, token); }
        catch (InvalidDataException ex) when (!ex.Message.StartsWith("SoundWorkshop.Audio.", StringComparison.Ordinal))
        { throw new InvalidDataException("SoundWorkshop.Audio.Invalid", ex); }
        await ComponentLicenseGate.EnsureAsync(ComponentCatalog.ResolveDependencies([MusicStemsCatalog.ModelId])
            .SelectMany(item => item.LicenseIds).Distinct().ToArray(), token);
        var id = Guid.NewGuid();
        project ??= new SoundWorkshopSource(id.ToString("N"), Path.GetFileNameWithoutExtension(path), path);
        var job = new SeparationJob(id, project with { MixPath = path }, await MusicAudioTaskFiles.HashAsync(path, token));
        return await RunSeparationAsync(job, title ?? project.Title, log, token);
    }

    private static Task<(string VoicePath, string MusicPath)> RunSeparationAsync(SeparationJob job, string title,
        Action<string>? log, CancellationToken token, BackgroundOperationState? restored = null) =>
        ApplicationBackgroundOperations.RunAsync(SeparationKind, title, job.Project.Id, job, async attempt =>
        {
            var folder = ManagedWorkStorage.Current.Job(Path.Combine("SoundWorkshop", "Stems"), job.Id.ToString("N"));
            var voice = Path.Combine(folder, "Voice.wav");
            var music = Path.Combine(folder, "Music.wav");
            if (!Directory.Exists(folder))
            {
                var path = AudioPath(job.Project.MixPath);
                using var snapshot = File.OpenRead(path);
                await MusicOutputPublisher.MatchHashAsync(path, job.SourceHash, attempt);
                await ApplicationBackgroundOperations.RetireModelsAsync();
                ApplicationBackgroundOperations.Current?.SaveCheckpoint(new { job.Id, Stage = "separating" });
                await SeparateCoreAsync(path, job.SourceHash, folder, log, attempt);
            }
            // A pause or shutdown between the atomic rename and registration must not launch the model twice.
            var receipt = JsonSerializer.Deserialize<PairReceipt>(
                await File.ReadAllBytesAsync(Path.Combine(folder, "receipt.json"), attempt));
            if (receipt is null || receipt.SourceHash != job.SourceHash)
                throw new BackgroundOperationFailedException("SoundWorkshop.Audio.Validation");
            await MusicOutputPublisher.MatchHashAsync(voice, receipt.VoiceHash, attempt);
            await MusicOutputPublisher.MatchHashAsync(music, receipt.MusicHash, attempt);
            ApplicationBackgroundOperations.Current?.SaveCheckpoint(new { job.Id, Stage = "pair" });
            attempt.ThrowIfCancellationRequested();
            SoundWorkshopStore.Register(job.Project with { VoicePath = voice, MusicPath = music });
            return (voice, music);
        }, token, restored);

    private static async Task SeparateCoreAsync(string path, string sourceHash, string folder,
        Action<string>? log, CancellationToken token)
    {
        using var auditLog = ComponentAudit.CaptureLog(log);
        var device = await Task.Run(InstalledDevice, token).ConfigureAwait(false);
        await Runtime.PrepareAsync(token);
        var info = await InspectAsync(path, token);
        using var scratch = new Scratch(Path.GetDirectoryName(folder));
        var pcm = scratch.FilePath("source.wav");
        await DecodeAsync(path, pcm, 48000, token);
        var expected = MusicWaveFile.ReadDuration(pcm);
        var receipt = await new MusicStemsWorker(device).SeparateAsync(pcm, await MusicAudioTaskFiles.HashAsync(pcm, token),
            scratch.FilePath("split"), log ?? (_ => { }), token);
        var pair = Directory.CreateDirectory(scratch.FilePath("pair"));
        await StoreAsync(receipt.VoicePcm, receipt.VoiceHash, "Voice");
        await StoreAsync(receipt.MusicPcm, receipt.MusicHash, "Music");
        var stored = new PairReceipt(sourceHash,
            await MusicAudioTaskFiles.HashAsync(Path.Combine(pair.FullName, "Voice.wav"), token),
            await MusicAudioTaskFiles.HashAsync(Path.Combine(pair.FullName, "Music.wav"), token));
        await File.WriteAllBytesAsync(Path.Combine(pair.FullName, "receipt.json"),
            JsonSerializer.SerializeToUtf8Bytes(stored), token);
        token.ThrowIfCancellationRequested();
        Directory.Move(pair.FullName, folder);

        async Task StoreAsync(string source, string sha256, string layer)
        {
            await MusicOutputPublisher.MatchHashAsync(source, sha256, token);
            var file = Path.Combine(pair.FullName, layer + ".wav");
            File.Move(source, file, overwrite: false);
            var tags = OutputTags(info, "", "separate", layer);
            await AudioMetadataWriter.AttachAsync(file, MusicAudioFormat.Wav, tags, info.Covers, token);
            if (MusicWaveFile.ReadDuration(file) != expected ||
                !TagsMatch(tags, (await AudioConversionMetadata.ReadAsync(Runtime, file, token)).Tags))
                throw new InvalidDataException("SoundWorkshop.Audio.Validation");
        }
    }

    private static string InstalledDevice()
    {
        var manager = new ComponentManager();
        var installed = manager.GetStatus().Where(s => s.IsSelfAvailable).Select(s => s.Entry.Id).ToHashSet();
        var missing = ComponentCatalog.ResolveDependencies([MusicStemsCatalog.ModelId])
            .Where(item => !installed.Contains(item.Id)).ToList();
        if (missing.Count > 0) throw new MissingSeparatorException(missing.Sum(item => item.DownloadSizeBytes));
        // The worker verifies every selected component and applies its usual GPU memory and fallback policy.
        return installed.Contains("runtime.music-stems.onnxruntime-gpu") ? "auto" : "cpu";
    }
}
