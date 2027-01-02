using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;

namespace AIHub.Services.Diagnostics;

/// <summary>AUDIO-01@1. A fixed synthetic one-second PCM fixture, never a project or a generated song.</summary>
internal static class AudioStand
{
    internal const int Frames = 48_000;
    internal const long RequiredSpace = 8L * 1024 * 1024;
    internal const string WaveHash = "AC76F87BDEBCA20F8554B6C4A831E20C0B24C494EE4C7E76D06C9CF82275B4C5";
    internal const string PcmHash = "39B0B10455F58FEAF9C9A2B0C4591764F236545CD717652EC455D24C1883C018";
    internal const string CoverHash = "A7A1BE6A97A17EAD5056C674CEE7A35724A632AE9CB1CC164F1C8E57436B361E";
    internal const string ManifestHash = "EBC67F4796445D06FFFC1FBBB93FB83254FE4A8E1940846F1531E45929B8D1E3";

    internal static async Task RunAsync(StandRun run, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try { await CheckAsync(run, limit.Token); }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !token.IsCancellationRequested)
        { run.Fail("audio.timeout"); }
        catch (TimeoutException) { run.Fail("audio.timeout"); }
        catch (UnauthorizedAccessException) { run.Fail("audio.access"); }
        catch (IOException) { run.Fail("audio.io"); }
        catch (InvalidDataException) { run.Fail("audio.invalid"); }
    }

    private static async Task CheckAsync(StandRun run, CancellationToken token)
    {
        run.Begin("prepare");
        var folder = Path.Combine(run.Folder, "AUDIO-01");
        Lopata.Updates.SafeUpdatePath.RejectLinks(folder);
        if (Directory.Exists(folder) || File.Exists(folder)) run.Unavailable("audio.stale");
        if (new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace < RequiredSpace) run.Unavailable("audio.space");
        var manifest = Path.Combine(AppContext.BaseDirectory, "MusicAudioRuntime", "manifest.json");
        if (!File.Exists(manifest)) run.Unavailable("audio.missing");
        var revision = await MusicOutputPublisher.HashAsync(manifest, token);
        run.Hash("manifest", revision);
        if (revision != ManifestHash) run.Unavailable("audio.revision");
        if (!HasConsent()) run.Unavailable("audio.license");

        Directory.CreateDirectory(folder);
        // Keep audit receipts and child-process scratch files scoped to this run across awaits.
        using var storage = ManagedWorkStorage.Use(new(folder, () => new() { Locations = [new() { Path = folder }] }));
        run.Metric("components.full_audit", ComponentAudit.Enabled ? 1 : 0);
        using var operation = ComponentAudit.CaptureOperation();
        try { await MusicAudioRuntime.Default.PrepareAsync(token); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or InvalidDataException)
        { run.Unavailable("audio.component"); }
        var cover = Digest(MusicCoverArt.Default.Data);
        run.Hash("cover", cover);
        if (cover != CoverHash) run.Unavailable("audio.cover");

        var source = Path.Combine(folder, "сигнал 01.wav");
        var encoded = Path.Combine(folder, "сигнал 01.flac");
        var decoded = Path.Combine(folder, "decoded.wav");
        var pcm = Samples();
        MusicPcm16.Write(source, pcm);
        var wave = await MusicOutputPublisher.HashAsync(source, token);
        var reference = Digest(pcm);
        run.Hash("wav", wave);
        run.Hash("pcm", reference);
        run.Metric("frames", Frames);
        run.Metric("sample_rate", 48_000);
        run.Metric("channels", 2);
        if (wave != WaveHash || reference != PcmHash) run.Unavailable("audio.input");
        run.Progress(0.25);
        run.Pass("prepare");

        token.ThrowIfCancellationRequested();
        run.Begin("encode");
        var tags = new Dictionary<string, string> {
            ["title"] = "AUDIO-01@1", ["encoded_by"] = "LOPATA", ["LOPATA_OPERATION"] = "diagnostics/audio",
            ["LOPATA_AUDIO_RUNTIME"] = MusicAudioRuntime.Revision
        };
        // The production encoder validates the audio stream, tags and embedded PNG with ffprobe.
        await MusicAudioEncoder.Default.EncodeAsync(source, encoded, MusicAudioFormat.Flac, 160, tags, token);
        var encodedHash = await MusicOutputPublisher.HashAsync(encoded, token);
        run.Hash("flac", encodedHash);
        run.Metric("flac_bytes", new FileInfo(encoded).Length);
        run.Progress(0.75);
        run.Pass("encode");

        token.ThrowIfCancellationRequested();
        run.Begin("validate");
        await MusicAudioRuntime.Default.DecodeAsync(encoded, decoded, token);
        var actual = MusicPcm16.Read(decoded);
        run.Hash("decoded", Digest(actual));
        run.Metric("decoded_frames", actual.Length / 4);
        var differences = DifferentFrames(pcm, actual);
        run.Metric("mismatches", differences);
        if (differences != 0) run.Fail("audio.samples");
        if (await MusicOutputPublisher.HashAsync(source, token) != wave) run.Fail("audio.source_changed");
        if (await MusicOutputPublisher.HashAsync(encoded, token) != encodedHash) run.Fail("audio.output_changed");
        token.ThrowIfCancellationRequested();
        run.Pass("validate");
    }

    private static bool HasConsent()
    {
        // Desktop consent must already exist. Never open a confirmation or write a receipt for this test.
        // Headless callers retain the normal ComponentLicenseGate policy in PrepareAsync.
        if (ComponentLicenseGate.ConfirmAsync is null) return true;
        var licenses = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"),
            Path.Combine(AppDataPaths.BaseDirectory, "Licenses", "receipts.json"));
        var entry = licenses.Entries.SingleOrDefault(x => x.Id == MusicAudioRuntime.ComponentId);
        return entry is not null && licenses.ReadReceipts().Any(x => x.Id == entry.Id && x.Terms == entry.Terms);
    }

    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    internal static byte[] Samples()
    {
        // Distinct integer ramps detect swapped channels and missing or repeated frames, including the tail.
        var pcm = new byte[Frames * 4];
        for (var i = 0; i < Frames; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4), (short)(i * 257 % 32749 - 16374));
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4 + 2), (short)(i * 509 % 24571 - 12285));
        }
        return pcm;
    }

    internal static int DifferentFrames(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        if ((expected.Length | actual.Length) % 4 != 0) throw new InvalidDataException("audio.partial_frame");
        var differences = Math.Abs(expected.Length - actual.Length) / 4;
        for (var i = 0; i < Math.Min(expected.Length, actual.Length); i += 4)
            if (!expected.Slice(i, 4).SequenceEqual(actual.Slice(i, 4))) differences++;
        return differences;
    }
}
