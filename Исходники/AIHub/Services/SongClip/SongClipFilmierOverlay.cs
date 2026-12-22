using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using AIHub.Models;

namespace AIHub.Services.SongClip;

/// <summary>Materialize the pinned NInfer v4 layout from the audited checkpoint.
/// FilmierLayout.bin.gz contains only the converter's directory and byte ranges.
/// See Инструменты/FilmierLayout.py for provenance and regeneration.</summary>
internal sealed class SongClipFilmierOverlay : IDisposable
{
    internal const string OutputHash = "85b2667f17625cb6c8f4702841b49873557a8cc7c2ce4285e1d194fa173924ca";
    private const int DirectorySize = 151552, ObjectCount = 823, FileSize = 114732032;
    private readonly string _file;
    private int _disposed;
    internal string FileName => _file;

    private SongClipFilmierOverlay(string file) => _file = file;

    internal static SongClipFilmierOverlay Create(ManagedModelArtifactCard card, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var source = File.OpenRead(SongClipWaveCutPackage.PathOf(card));
        var path = RuntimeFileAudit.Contained(card.InstallDirectory, $"filmier-{Guid.NewGuid():N}.ninfer");
        FileStream target = new(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        var lease = new SongClipFilmierOverlay(path);
        try
        {
            using (target)
            {
                Pack(source, target, token);
                target.Position = 0;
                // This checks a freshly written conversion against the original
                // converter output. Installed files use ComponentAudit separately.
                if (target.Length != FileSize || Convert.ToHexStringLower(SHA256.HashData(target)) != OutputHash)
                    throw new InvalidDataException(SongClipFilmier.Incomplete);
                token.ThrowIfCancellationRequested();
            }
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private static void Pack(Stream source, Stream output, CancellationToken token)
    {
        using var resource = typeof(SongClipFilmierOverlay).Assembly.GetManifestResourceStream("AIHub.FilmierLayout")
            ?? throw new InvalidDataException(SongClipFilmier.Incomplete);
        using var gzip = new GZipStream(resource, CompressionMode.Decompress);
        using var reader = new BinaryReader(gzip);
        var buffer = new byte[256 * 1024];
        gzip.ReadExactly(buffer, 0, DirectorySize);
        output.Write(buffer, 0, DirectorySize);
        for (var index = 0; index < ObjectCount; index++)
        {
            long destination = DirectorySize + reader.ReadInt32();
            var begin = reader.ReadInt32();
            var stride = reader.ReadInt32();
            var rows = reader.ReadInt32();
            var bytes = reader.ReadInt32();
            if (destination < output.Position || begin < 0 || bytes <= 0 || stride < bytes || rows is not (1 or 16)
                || destination + (long)rows * bytes > FileSize || begin + (rows - 1L) * stride + bytes > source.Length)
                throw new InvalidDataException(SongClipFilmier.Incomplete);
            output.Position = destination;
            for (var row = 0; row < rows; row++)
            {
                source.Position = begin + (long)row * stride;
                for (var remaining = bytes; remaining > 0;)
                {
                    token.ThrowIfCancellationRequested();
                    var count = Math.Min(remaining, buffer.Length);
                    source.ReadExactly(buffer, 0, count);
                    output.Write(buffer, 0, count);
                    remaining -= count;
                }
            }
        }
        if (gzip.ReadByte() != -1) throw new InvalidDataException(SongClipFilmier.Incomplete);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { File.Delete(_file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { OwnedProcessRegistry.Log("filmier_overlay_cleanup_failed", SongClipFilmier.Id, detail: e.GetType().Name); }
    }
}
