using System.IO;
using Microsoft.Data.Sqlite;
using static AIHub.Services.VideoRepair.VrpManifest;

namespace AIHub.Services.VideoRepair;

public sealed partial class VrpStore
{
    private void CheckRevision(SqliteTransaction tx)
    {
        if (Scalar("SELECT revision FROM project WHERE id=1", tx) != _revision)
            throw new IOException("VideoRepair.ProjectChanged");
    }

    public void Save() => SaveAsync().GetAwaiter().GetResult();

    public Task SaveAsync(CancellationToken token = default) => SaveSnapshot([], token);

    private Task SaveSnapshot(HashSet<string> delete, CancellationToken token)
    {
        // Serialize before dispatch: the next UI action may modify the same lists immediately.
        var doc = Project.Snapshot();
        var times = Project.Times;
        return Queue(() =>
        {
            token.ThrowIfCancellationRequested();
            var state = Read(doc);
            var changedSource = _source != state.SourceId;
            if (changedSource) ValidateTimeMap(state, times);
            else
            {
                Require(state.FrameCount == Math.Max(0, _storedTimes.Length - 1));
                Require(times == _storedTimes || times.AsSpan().SequenceEqual(_storedTimes));
            }
            var keep = Assets(state);
            using var tx = _db.BeginTransaction();
            CheckRevision(tx);
            foreach (var id in keep) Describe(id, tx);
            if (changedSource)
            {
                Execute("DELETE FROM timing", tx);
                if (times.Length > 0)
                {
                    var bytes = new byte[times.Length * sizeof(double)];
                    Buffer.BlockCopy(times, 0, bytes, 0, bytes.Length);
                    Execute("INSERT INTO timing VALUES(1,$data,$digest)", tx,
                        ("$data", bytes), ("$digest", Digest(bytes)));
                }
            }
            var origin = Provenance(state);
            Execute("UPDATE project SET revision=revision+1,document=$data,digest=$digest,provenance=$origin WHERE id=1",
                tx, ("$data", doc), ("$digest", ProjectDigest(doc, origin)), ("$origin", origin));
            foreach (var id in delete.Except(keep).Except(_pending))
                Execute("DELETE FROM media WHERE id=$id", tx, ("$id", id));
            token.ThrowIfCancellationRequested();
            tx.Commit();
            _pending.ExceptWith(keep);
            _revision++;
            _source = state.SourceId;
            _storedTimes = times;
            return true;
        });
    }

    private HashSet<string> Unshared(VrpVariant variant)
    {
        var ids = Assets(Project);
        ids.ExceptWith(Assets(Project, variant.Id));
        return ids;
    }

    private bool CanDelete(VrpLayer layer, VrpVariant variant) =>
        Project.Layers.Contains(layer) && layer.Variants.Contains(variant) && layer.AcceptedId != variant.Id &&
        (Project.Job is not { } job || (job.LayerId != layer.Id && !job.IncludedIds.Contains(variant.Id)));

    public long RemovableBytes(VrpVariant variant)
    {
        if (!Project.Layers.Any(l => CanDelete(l, variant))) return 0;
        var ids = Unshared(variant);
        return Queue(() =>
        {
            using var tx = _db.BeginTransaction(deferred: true);
            return ids.Sum(id => Describe(id, tx).Length);
        }).GetAwaiter().GetResult();
    }

    public void DeleteVariant(VrpLayer layer, VrpVariant variant) =>
        DeleteVariantAsync(layer, variant, default, false).GetAwaiter().GetResult();

    public Task DeleteVariantAsync(VrpLayer layer, VrpVariant variant, CancellationToken token = default) =>
        DeleteVariantAsync(layer, variant, token, true);

    private async Task DeleteVariantAsync(VrpLayer layer, VrpVariant variant, CancellationToken token, bool captureUi)
    {
        int position = layer.Variants.IndexOf(variant);
        if (!CanDelete(layer, variant))
            throw new InvalidOperationException("VideoRepair.ProtectedVariant");

        var delete = Unshared(variant);
        layer.Variants.RemoveAt(position);
        try { await SaveSnapshot(delete, token).ConfigureAwait(captureUi); }
        catch
        {
            layer.Variants.Insert(position, variant);
            throw;
        }
    }

    // Work on committed references only. Uncommitted imports may belong to a different layer.
    public void CollectUnused() => Collect(null);
    internal void AbandonImport(string id) => Collect(id);
    private void Collect(string? abandoned) => Queue(() =>
    {
        using var tx = _db.BeginTransaction();
        CheckRevision(tx);
        using var state = Command("SELECT document FROM project WHERE id=1", tx);
        var keep = Assets(Read((byte[])state.ExecuteScalar()!));
        if (abandoned != null) _pending.Remove(abandoned);
        keep.UnionWith(_pending);
        var unused = new List<string>();
        using (var sql = Command("SELECT id FROM media", tx))
        using (var rows = sql.ExecuteReader())
            while (rows.Read())
                if (!keep.Contains(rows.GetString(0))) unused.Add(rows.GetString(0));
        foreach (var id in unused)
            Execute("DELETE FROM media WHERE id=$id", tx, ("$id", id));
        tx.Commit();
        return unused.Count;
    }).GetAwaiter().GetResult();
}
