using System.IO;
using System.Security.Cryptography;
using System.Text;
using Lopata.Updates;
using Microsoft.Data.Sqlite;
using static AIHub.Services.VideoRepair.VrpManifest;

namespace AIHub.Services.VideoRepair;

/// <summary>Single file. SQLite rollback journal protects the last commit and disappears on close.</summary>
public sealed partial class VrpStore : IDisposable
{
    public const string Extension = ".lopataVRP";
    private const int ApplicationId = 0x56525031;
    private const int Schema = 1;
    private static readonly string[] Tables =
    [
        "CREATE TABLE project (id INTEGER PRIMARY KEY CHECK(id=1), revision INTEGER NOT NULL, document BLOB NOT NULL, digest TEXT NOT NULL, provenance TEXT NOT NULL) STRICT",
        "CREATE TABLE timing (id INTEGER PRIMARY KEY CHECK(id=1), times BLOB NOT NULL, digest TEXT NOT NULL) STRICT",
        "CREATE TABLE media (id TEXT NOT NULL PRIMARY KEY, suffix TEXT NOT NULL, bytes INTEGER NOT NULL CHECK(bytes>0)) STRICT",
        "CREATE TABLE parts (asset TEXT NOT NULL REFERENCES media(id) ON DELETE CASCADE, position INTEGER NOT NULL, data BLOB NOT NULL, PRIMARY KEY(asset,position)) STRICT"
    ];

    public string FilePath { get; }
    public VrpProject Project { get; private set; } = new();
    private readonly SqliteConnection _db;
    private readonly Lock _gate = new();
    private Task _tail = Task.CompletedTask;
    // Other layers may be importing samples while a finished job removes its temporary media.
    private readonly HashSet<string> _pending = [];
    private bool _disposed;
    private long _revision;
    private double[] _storedTimes = [];
    private string _source = "";

    private VrpStore(string path)
    {
        FilePath = path;
        _db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            // Both are needed to open the rollback journal beyond MAX_PATH.
            DataSource = path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path,
            Vfs = "win32-longpath",
            Mode = SqliteOpenMode.ReadWrite,
            Cache = SqliteCacheMode.Private,
            ForeignKeys = true,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
    }

    public static VrpStore Create(string path) => Connect(path, true, default);
    public static VrpStore Open(string path, CancellationToken token = default) => Connect(path, false, token);

    public static long AvailableBytes(string path)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path))!;
        return new DriveInfo(root).AvailableFreeSpace;
    }

    private static VrpStore Connect(string path, bool create, CancellationToken token)
    {
        path = Path.GetFullPath(path);
        Require(!path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal));
        Require(!path.AsSpan(Path.GetPathRoot(path)!.Length).Contains(':'));
        Require(Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase));
        SafeUpdatePath.RejectLinks(path);
        foreach (var suffix in new[] { "-journal", "-wal", "-shm" })
        {
            SafeUpdatePath.RejectLinks(path + suffix);
            if (create && File.Exists(path + suffix)) throw new IOException("VideoRepair.ProjectChanged");
        }
        var store = new VrpStore(path);
        bool reserved = false;
        try
        {
            if (create)
            {
                using var reservation = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                reserved = true;
            }
            else
            {
                token.ThrowIfCancellationRequested();
                Require(new FileInfo(path).Length >= 512);
            }
            store._db.Open();
            store.Execute("PRAGMA trusted_schema=OFF; PRAGMA synchronous=FULL;");
            if (create) store.Initialise();
            else store.Load(token);
            return store;
        }
        catch (Exception ex)
        {
            store.Dispose();
            if (reserved) File.Delete(path);
            if (ex is SqliteException { SqliteErrorCode: 11 or 26 })
                throw new InvalidDataException(Invalid, ex);
            throw;
        }
    }

    private void Initialise()
    {
        // FULL shrinks the physical file after deleting a variant, without a second copy of the movie.
        Execute($"PRAGMA journal_mode=DELETE; PRAGMA auto_vacuum=FULL; PRAGMA application_id={ApplicationId}; PRAGMA user_version={Schema};");
        using var tx = _db.BeginTransaction();
        foreach (var sql in Tables) Execute(sql, tx);
        Project.Title = Path.GetFileNameWithoutExtension(FilePath);
        var doc = Project.Snapshot();
        var origin = Provenance(Project);
        Execute("INSERT INTO project VALUES(1,1,$data,$digest,$origin)", tx,
            ("$data", doc), ("$digest", ProjectDigest(doc, origin)), ("$origin", origin));
        tx.Commit();
        _revision = 1;
    }

    private void Load(CancellationToken token)
    {
        using var tx = _db.BeginTransaction(deferred: true);
        Require(Scalar("PRAGMA application_id", tx) == ApplicationId);
        if (Scalar("PRAGMA user_version", tx) != Schema)
            throw new InvalidDataException("VideoRepair.UnsupportedProject");
        Require(Scalar("PRAGMA auto_vacuum", tx) == 1);
        // No triggers, views or virtual tables from third-party databases.
        using (var sql = Command("SELECT sql FROM sqlite_schema WHERE sql IS NOT NULL", tx))
        using (var rows = sql.ExecuteReader())
        {
            var required = new HashSet<string>(Tables);
            while (rows.Read()) Require(required.Remove(rows.GetString(0)));
            Require(required.Count == 0);
        }
        using (var sql = Command("SELECT revision,document,digest,provenance FROM project WHERE id=1 AND length(document)<=$limit AND length(CAST(provenance AS BLOB))<=48000", tx,
            ("$limit", MaxBytes)))
        using (var rows = sql.ExecuteReader())
        {
            Require(rows.Read());
            _revision = rows.GetInt64(0);
            var doc = (byte[])rows.GetValue(1);
            Require(ProjectDigest(doc, rows.GetString(3)) == rows.GetString(2));
            Project = Read(doc);
        }
        _source = Project.SourceId;
        if (_source.Length > 0)
        {
            using var sql = Command("SELECT times, digest FROM timing WHERE id=1 AND length(times)=$length", tx,
                ("$length", (Project.FrameCount + 1) * sizeof(double)));
            using var rows = sql.ExecuteReader();
            Require(rows.Read());
            var bytes = (byte[])rows.GetValue(0);
            Require(Digest(bytes) == rows.GetString(1));
            _storedTimes = new double[Project.FrameCount + 1];
            Buffer.BlockCopy(bytes, 0, _storedTimes, 0, bytes.Length);
            Project.Times = _storedTimes;
        }
        ValidateTimeMap(Project, _storedTimes);
        foreach (var id in Assets(Project)) CopyAsset(id, Stream.Null, tx, token);
        tx.Commit();
    }

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static string ProjectDigest(byte[] document, string origin)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(document);
        hash.AppendData("\n"u8);
        hash.AppendData(Encoding.UTF8.GetBytes(origin));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    private SqliteCommand Command(string text, SqliteTransaction? tx, params (string Name, object Value)[] parameters)
    {
        var sql = _db.CreateCommand();
        sql.Transaction = tx;
        sql.CommandText = text;
        foreach (var p in parameters) sql.Parameters.AddWithValue(p.Name, p.Value);
        return sql;
    }

    private void Execute(string text, SqliteTransaction? tx = null, params (string, object)[] parameters)
    {
        using var cmd = Command(text, tx, parameters);
        cmd.ExecuteNonQuery();
    }

    private long Scalar(string text, SqliteTransaction tx, params (string, object)[] parameters)
    {
        using var cmd = Command(text, tx, parameters);
        return cmd.ExecuteScalar() is long n ? n : throw new InvalidDataException(Invalid);
    }

    // The WPF thread owns Project. Only snapshots and file operations are sent to this FIFO.
    private Task<T> Queue<T>(Func<T> action)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var task = _tail.ContinueWith(_ =>
            {
                try { return action(); }
                catch (SqliteException ex) when (ex.SqliteErrorCode == 13)
                { throw new IOException("VideoRepair.ProjectSpace", ex); }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            _tail = task;
            return task;
        }
    }

    public void Dispose()
    {
        Task last;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            last = _tail;
        }
        // Save failures are delivered by the individual operations.
        last.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
        _db.Dispose();
    }
}
