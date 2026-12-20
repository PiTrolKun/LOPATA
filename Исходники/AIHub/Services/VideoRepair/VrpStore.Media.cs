using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using Lopata.Updates;
using Microsoft.Data.Sqlite;
using static AIHub.Services.VideoRepair.VrpManifest;

namespace AIHub.Services.VideoRepair;

public sealed partial class VrpStore
{
    // One SQLite value is size limited. Numbered chunks allow videos larger than 4 GiB.
    private const int ChunkSize = 1024 * 1024;

    private static bool Supported(string suffix) => suffix is
        ".mp4" or ".m4v" or ".mov" or ".mkv" or ".avi" or ".webm" or
        ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp";

    public string AddFile(string path, CancellationToken token = default) =>
        Queue(() =>
        {
            var id = Import(path, token);
            _pending.Add(id);
            return id;
        }).GetAwaiter().GetResult();

    private string Import(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        SafeUpdatePath.RejectLinks(path);
        string suffix = Path.GetExtension(path).ToLowerInvariant();
        Require(Supported(suffix));
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        long length = source.Length;
        Require(length > 0);
        string id = StreamDigest(source, token);
        using var tx = _db.BeginTransaction();
        CheckRevision(tx);
        if (Scalar("SELECT count(*) FROM media WHERE id=$id", tx, ("$id", id)) != 0)
        {
            Require(Scalar("SELECT bytes FROM media WHERE id=$id", tx, ("$id", id)) == length);
            tx.Commit();
            return id;
        }
        if (AvailableBytes(FilePath) < length) throw new IOException("VideoRepair.ProjectSpace");

        Execute("INSERT INTO media VALUES ($id,$ext,$bytes)", tx, ("$id", id), ("$ext", suffix), ("$bytes", length));
        using var insert = Command("INSERT INTO parts VALUES($id,$pos,$data)", tx, ("$id", id));
        var index = insert.Parameters.Add("$pos", SqliteType.Integer);
        var data = insert.Parameters.Add("$data", SqliteType.Blob);
        var chunk = new byte[(int)Math.Min(ChunkSize, length)];
        source.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (long position = 0; position < length; position += ChunkSize)
        {
            token.ThrowIfCancellationRequested();
            if (length - position < chunk.Length) chunk = new byte[length - position];
            source.ReadExactly(chunk);
            hash.AppendData(chunk);
            index.Value = position;
            data.Value = chunk;
            insert.ExecuteNonQuery();
        }
        Require(source.Length == length && Convert.ToHexStringLower(hash.GetHashAndReset()) == id);
        token.ThrowIfCancellationRequested();
        tx.Commit();
        return id;
    }

    public string Extract(string assetId, string cacheDirectory, CancellationToken token = default) =>
        Queue(() => Materialize(assetId, cacheDirectory, token)).GetAwaiter().GetResult();

    private string Materialize(string id, string directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var tx = _db.BeginTransaction(deferred: true);
        var (suffix, length) = Describe(id, tx);
        var folder = Path.GetFullPath(directory);
        SafeUpdatePath.RejectLinks(folder);
        Directory.CreateDirectory(folder);
        // Only a digest and an allowlisted extension can enter the file name.
        var target = Path.Combine(folder, id + suffix);
        SafeUpdatePath.RejectLinks(target);
        if (File.Exists(target))
        {
            using var cache = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (cache.Length == length && StreamDigest(cache, token) == id) return target;
            // Do not overwrite any file whose ownership is uncertain.
            target = Path.Combine(folder, Guid.NewGuid().ToString("N") + suffix);
        }
        if (AvailableBytes(folder) < length) throw new IOException("VideoRepair.ProjectSpace");
        var tmp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".part");
        bool created = false;
        try
        {
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                CopyAsset(id, output, tx, token);
            }
            token.ThrowIfCancellationRequested();
            File.Move(tmp, target);
            created = false;
            return target;
        }
        finally { if (created) File.Delete(tmp); }
    }

    private (string Suffix, long Length) Describe(string id, SqliteTransaction tx)
    {
        Require(IsDigest(id));
        using var sql = Command("SELECT suffix,bytes FROM media WHERE id=$id", tx, ("$id", id));
        using var row = sql.ExecuteReader();
        Require(row.Read());
        var suffix = row.GetString(0);
        var length = row.GetInt64(1);
        Require(Supported(suffix) && length > 0);
        return (suffix, length);
    }

    private void CopyAsset(string id, Stream target, SqliteTransaction tx, CancellationToken token)
    {
        var (_, length) = Describe(id, tx);
        using var cmd = Command("SELECT rowid,position,length(data),data FROM parts WHERE asset=$id ORDER BY position",
            tx, ("$id", id));
        using var reader = cmd.ExecuteReader();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);
        try
        {
            long position = 0;
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                int count = (int)Math.Min(ChunkSize, length - position);
                Require(count > 0 && reader.GetInt64(1) == position && reader.GetInt64(2) == count);
                using var input = reader.GetStream(3);
                input.ReadExactly(buffer.AsSpan(0, count));
                hash.AppendData(buffer, 0, count);
                target.Write(buffer, 0, count);
                position += count;
            }
            Require(position == length && Convert.ToHexStringLower(hash.GetHashAndReset()) == id);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static string StreamDigest(Stream stream, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(ChunkSize);
        try
        {
            int read;
            while ((read = stream.Read(buffer)) > 0)
            {
                token.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }
}
