using System.IO;
using System.IO.Compression;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.SongClip;

internal static class SongClipDenoCodecOpsd
{
    internal const string Worker = "song_clip_deno_codecopsd.py";
    internal const string ComponentId = "song-clip-deno-codecopsd";
    private const string BundleVersion = "windows-1";
    private const string Release = "https://github.com/PiTrolKun/LOPATA/releases/";
    private const string Encoder = "encoder/imageio_ffmpeg/binaries/ffmpeg-win-x86_64-v7.1.exe";
    private const string EncoderWheel = "imageio_ffmpeg-0.7.0-py3-none-win_amd64.whl";
    private const string Weights = "weights/codecopsd_minimax_h3_ref2va.safetensors";
    private const string WeightRepository = "https://huggingface.co/HikariDawn/CodecOPSD-H3-Ref2VA";
    private const string WeightCommit = "d93fbaa59fc918a99f6a714a50d65ec1555a08ec";
    private static readonly SemaphoreSlim Extraction = new(1);
    internal static string DirectoryPath => Path.Combine(AppContext.BaseDirectory, "Tools", "CodecOPSD");

    private static readonly Lazy<PinnedTreeFile[]> Manifest = new(() =>
    {
        using var source = typeof(SongClipDenoCodecOpsd).Assembly.GetManifestResourceStream("AIHub.SongClip.CodecOpsdManifest")
            ?? throw new InvalidDataException("Missing CodecOPSD component manifest.");
        return JsonSerializer.Deserialize<PinnedTreeFile[]>(source)
            ?? throw new InvalidDataException("Invalid CodecOPSD component manifest.");
    });

    internal static string Revision => RuntimeFileAudit.Revision("local-win-1", Manifest.Value);

    internal static bool Eligible(SongClipAttempt attempt) =>
        SongClipDeno.IsTurbo(attempt) && attempt.Settings.Deno?.UltraProfile is null && SongClipReferences.For(attempt).Length > 2;

    internal static bool IsSelected(SongClipAttempt attempt) => attempt.CodecOpsd && Eligible(attempt);

    internal static bool NeedsManagedBundle(bool turbo, int userReferences) =>
        turbo && userReferences > 2 && !HasLocalBundle();

    internal static SongClipAttempt SelectForNewAttempt(SongClipAttempt attempt, bool? managed = null)
    {
        if (!Eligible(attempt)) return attempt;
        var useManaged = managed ?? !HasLocalBundle();
        if (SongClipDeno.IsSituational(attempt) && (useManaged
                ? SongClipAutomaticPreparation.NeedsDownload([Card(attempt.ModelsRoot)]) : !HasLocalBundle()))
            return attempt;
        return attempt with { CodecOpsd = true, ManagedCodecOpsd = useManaged };
    }

    internal static bool HasLocalBundle() => Manifest.Value.All(file =>
        new FileInfo(Path.Combine(DirectoryPath, file.Path)) is { Exists: true } info && info.Length == file.Size);

    internal static ManagedModelArtifactCard Card(string root) => new()
    {
        ModelArtifactId = ComponentId, Family = SongClipDeno.Title, DisplayName = "CodecOPSD H3 Ref2VA · Windows",
        Role = ManagedModelRoles.Tool, Provider = "CodecOPSD Authors / ЛОПАТА", Revision = BundleVersion,
        License = "CodecOPSD License / MiniMax H3 Community License / LGPL-2.1-or-later",
        SourcePage = Release + "tag/codecopsd-windows-1", RepositoryId = ComponentId, IsManaged = true, IsPinned = true,
        Origin = ManagedModelOrigins.PredefinedScenario, ModelsRoot = root, InstallDirectory = ManagedDirectory(root),
        Files = [.. Manifest.Value.Where(file => file.Path != Encoder).Select(file => new ManagedModelArtifactFile
        {
            RelativePath = file.Path, SizeBytes = file.Size, Sha256 = file.Sha256,
            SourceUrl = file.Path == Weights ? WeightRepository + "/resolve/" + WeightCommit + "/" + Path.GetFileName(Weights)
                : Release + "download/codecopsd-windows-1/" + file.Path.Replace("/", "__", StringComparison.Ordinal)
        }), new()
        {
            RelativePath = EncoderWheel, SizeBytes = 31247004,
            Sha256 = "7A22B45F60321D4172BDF2BC61F716BCE4C81B85727BD59C7C7E371055A6A440",
            SourceUrl = "https://files.pythonhosted.org/packages/e5/55/1d50cdd78d862a30c2ce44f01cea387f77b364b21fa2fecf1590258b215b/" + EncoderWheel
        }],
        Consumers = [new() { Id = "song_clip", DisplayName = "Песня → клип / Song to clip", Kind = "scenario" },
            new() { Id = "shorts", DisplayName = "Шортсы / Shorts", Kind = "scenario" }]
    };

    private static string ManagedDirectory(string root) => Path.Combine(root, "Video", "SongClip", ComponentId, BundleVersion);

    internal static string DirectoryFor(SongClipAttempt attempt) =>
        attempt.ManagedCodecOpsd ? ManagedDirectory(attempt.ModelsRoot) : DirectoryPath;

    internal static async Task VerifyAsync(SongClipAttempt attempt, CancellationToken token, Action<string> log)
    {
        var directory = DirectoryFor(attempt);
        if (attempt.ManagedCodecOpsd)
        {
            await ComponentLicenseGate.EnsureAsync(ComponentId, token);
            await ExtractEncoderAsync(directory, token);
        }
        await RuntimeFileAudit.VerifyAsync("SongClip.Deno.CodecOPSD", directory, "local-win-1", Manifest.Value, token, log);
    }

    private static async Task ExtractEncoderAsync(string directory, CancellationToken token)
    {
        await Extraction.WaitAsync(token);
        try
        {
            var source = RuntimeFileAudit.Contained(directory, EncoderWheel);
            var target = RuntimeFileAudit.Contained(directory, Encoder);
            var entry = Manifest.Value.Single(file => file.Path == Encoder);
            if (new FileInfo(target) is { Exists: true } existing && existing.Length == entry.Size) return;
            using var archive = ZipFile.OpenRead(source);
            var binary = archive.GetEntry(Encoder["encoder/".Length..]);
            if (binary?.Length != entry.Size) throw new InvalidDataException("SongClip.CodecOpsdEncoderInvalid");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (var input = binary.Open())
                await using (var output = File.Create(temporary))
                    await input.CopyToAsync(output, token);
                token.ThrowIfCancellationRequested();
                File.Move(temporary, target, overwrite: true);
                ComponentAudit.Invalidate(directory);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { Extraction.Release(); }
    }
}
