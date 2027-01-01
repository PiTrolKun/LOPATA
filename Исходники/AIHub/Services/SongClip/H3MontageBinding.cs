using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.SongClip;

/// <summary>No connected checkpoint or output may be adopted into a montage attempt.</summary>
internal static class H3MontageBinding
{
    internal static readonly (string File, string Resource)[] Scripts = [
        ("song_clip_montage.py", "AIHub.SongClip.MontageWorker"),
        ("song_clip_montage_state.py", "AIHub.SongClip.MontageState"),
        ("song_clip_montage_media.py", "AIHub.SongClip.MontageMedia"),
        ("song_clip_motion.py", "AIHub.SongClip.MotionWorker"),
        ("song_clip_motion_state.py", "AIHub.SongClip.MotionState"), ("h3_memory.py", "AIHub.H3Memory")];
    private sealed record Binding(int Schema, string Mode, string Hash);
    private static readonly (string File, string Resource)[] DenoScripts = [
        (SongClipDeno.Worker, "AIHub.SongClip.DenoWorker"), (SongClipDeno.FinishWorker, "AIHub.SongClip.DenoFinishWorker"),
        (SongClipDeno.LipSyncWorker, "AIHub.SongClip.DenoLipSyncWorker")];
    private static readonly PinnedTreeFile[] PreLipSyncAdapters = [
        new(SongClipDeno.Worker, 6759, "FAFD0DD7C9B731323D3F864F87365FD7F0DA528E169F4D1CACC169ADD7715C29"),
        new(SongClipDeno.TurboWorker, 4468, "95F45A5278C05FCB6A01301FFCB9236582718CF0197FD21056A993FB85EF58AF")];
    private static readonly PinnedTreeFile[] BeforeDirectTurbo = [
        new(SongClipDeno.Worker, 7472, "73C27E88BB701AF986BD9C6C5F56D19DB9F360DA8C75466614A7E8424F513BE3"),
        new(SongClipDeno.TurboWorker, 4664, "7104E38CC27D600429F6F5D978F4D283EB110F9C9C9A396C5C48B9FD000BF61C")];
    internal const string LipSyncAdapterPin = "lopata-deno-lipsync-adapter";
    // The full-length Sage pass can now dispatch several head groups per DiT block.
    private const string GroupedUltraSha = "3EA0A50623FC913729FA985CFA8A08B888888D75816B565E62EED32C4045AE91";
    private static readonly PinnedTreeFile BeforeGroupedUltra = new(SongClipUltra.Worker, 18673,
        "E96DF480C55E09CE42385F4A890FD1DF7C68F99BE747D35A724D8669718A5C25");
    // The mask change only handles scenes that could not previously complete.
    private const string LocalMaskSha = "8F94EEAE0643F3FBC5A31AC5D666F074B2A174FDADAF8D72AEF6AB7AAE06D6AB";
    private static readonly PinnedTreeFile PriorMask = new("song_clip_deno_ultra_mask.py", 3384,
        "8C03DCF0CE493186871837B0EB45562DD6D62BF3DC9AE8830972FED846350108");
    private static readonly PinnedTreeFile[] PriorUltraWorkers = [
        new(SongClipUltra.Worker, 13265, "6F20D12BDC99ECEA2CDC3D96A78B661AF0BAF451D3A4262B9D3B70BBC05A6CD9"),
        new(SongClipUltra.Worker, 14990, "D7E80BE6FD3D550C41F0CCDF059DAD8BF614D45787955CA24AB52E3769500F88")];
    internal const string PreLipSyncGridSha = "B99B3B9167E00119CF1D92DAEF0475B54BBEE3F8037365EA803637A9581DC5CD";
    private static readonly PinnedTreeFile PreLipSyncGridAdapter = new(SongClipDeno.LipSyncWorker, 6355, PreLipSyncGridSha);
    internal static readonly PinnedTreeFile PriorMedia = new("song_clip_montage_media.py", 3741,
        "4132875023B58DDEB1EE5A8DF1775129964BEBBEAF193F92E6F2225EDEAE815A");
    internal const string PriorWorkerSha = "925C49C1E5DBD34DC4C77B642EBF1E8181E5DAD8DFC85B651D63D449B0987F1C";
    internal const string PreStorageWorkerSha = "2302A708198E9D7741FF7236647C3E17D2E6FEA2434FBDB89B84615DB25AF63A";
    internal const string PreSubjectVariantsWorkerSha = "826E0E13EB9D4E92AC0DF63286E85729291F3974090B90090477905C9C2A6F45";
    internal const string PreSharedSubjectWorkerSha = "E745BE02A3B48A96BD92411FD6034FCCF8B35D2955E94E7AFDFCCBC780711E8B";
    internal const string PreDirectionWorkerSha = "384303CAB3A9DCE83AA2E4BA2950495473509CC9E040F673F66FE49BA9969F2B";
    private static readonly PinnedTreeFile PreDirectionWorker = new("song_clip_montage.py", 40149, PreDirectionWorkerSha);
    internal const string PreScoreWorkerSha = "7DC7D0A6124435246996E1D2EF98F3A044F3DAD48808C6449B1E29EAED81649C";
    private static readonly PinnedTreeFile PreScoreWorker = new("song_clip_montage.py", 41874, PreScoreWorkerSha);
    internal const string PreScopedStyleWorkerSha = "5D546A3564C48DFA131CF80D322DC22AB7197E9AB3CD1CDA965CA0D1EBBBF83F";
    private static readonly PinnedTreeFile PreScopedStyleWorker = new("song_clip_montage.py", 48406, PreScopedStyleWorkerSha);
    internal const string PreSingleViewWorkerSha = "0C7C8D1B506EDA054BCE1FD338F30E081478C66AAE7C9DA769B4AAEB66052831";
    private static readonly PinnedTreeFile PreSingleViewWorker = new("song_clip_montage.py", 50515, PreSingleViewWorkerSha);
    internal const string BeforeFrameCountSha = "2F47BA648490809F2A7DC33BF2FEB924A4CF9D3561A5A7D60ED538B7B16F152F";
    private static readonly PinnedTreeFile[] BeforeFrameCount = [
        new("song_clip_montage.py", 56191, BeforeFrameCountSha),
        new(SongClipDeno.FinishWorker, 8531, "04D76DB95B789F30503BDA936AEBEC60AAFDEA78B5EAF0E0E995669EA632CC83")];
    internal const string PreLabelWorkerSha = "7D76E84295B95675CB527DD0685B9AEFFC017C300D7615579142A81C1336C265";
    private static readonly PinnedTreeFile PreLabelWorker = new("song_clip_montage.py", 52577, PreLabelWorkerSha);
    private static readonly PinnedTreeFile[] PreSharedSubjectAdapters = [
        new("song_clip_montage.py", 39229, PreSharedSubjectWorkerSha),
        new("song_clip_montage_state.py", 10491, "9D046AAAD1D7A1AE84E1A76CED54996C5DBD675BA353A9CBA8C98D95985320A6")];
    private static readonly PinnedTreeFile PreSubjectVariantsState = new("song_clip_montage_state.py", 9409,
        "3DF600BB7B9C11061ED9654F3A6D38E013A768AE1C6B4694910FC104306045CE");
    private static readonly PinnedTreeFile[] PreSubjectVariantsAdapters = [
        new("song_clip_montage.py", 37543, PreSubjectVariantsWorkerSha), PreSubjectVariantsState];
    private static readonly PinnedTreeFile[] PreStorageAdapters = [
        new("song_clip_montage.py", 36064, PreStorageWorkerSha),
        new("song_clip_motion.py", 40370, "278FB74F1F0CE80660B17F7443C685DB1580AC31FA5A92B876F962021D47887D"),
        PreSubjectVariantsState];
    private static readonly PinnedTreeFile PriorDenoFinisher = new(SongClipDeno.FinishWorker, 6025,
        "14230B421A173E166F5D146EFBF16A98EA4DB7A8FD8921CDE5036448E3B6CAB5");
    private static readonly PinnedTreeFile WorkshopDenoFinisher = new(SongClipDeno.FinishWorker, 6332,
        "394F893A5E0325347F561E1771A2C192093E0D844974EABE54B0514CC6FAC9BC");
    private static readonly PinnedTreeFile[] PriorAdapters = [
        new("song_clip_montage.py", 33301, PriorWorkerSha),
        new("song_clip_montage_state.py", 9410, "69E1BD20BD7868DA3CF0AA852D054B52F6EC534E402D227A15079CC1CAB7D0A1"),
        PriorMedia,
        new("song_clip_motion.py", 39928, "14BD9498C755B2AEE2CE84EA2047BFA210F21B5D0D54FF74B8C0BC385F443F28")];
    internal static PinnedTreeFile[] AdapterFiles(bool deno = false, bool accelerated = false, bool turbo = false,
        bool codecOpsd = false, bool situational = false)
    {
        var scripts = deno ? Scripts.Concat(DenoScripts) : Scripts;
        if (deno && accelerated)
            scripts = scripts.Append((SongClipDeno.AcceleratedWorker, "AIHub.SongClip.DenoSolWorker"));
        if (deno && turbo)
            scripts = scripts.Append((SongClipDeno.TurboWorker, "AIHub.SongClip.DenoTurboWorker"));
        if (deno && (codecOpsd || situational))
            scripts = scripts.Append((SongClipDenoCodecOpsd.Worker, "AIHub.SongClip.DenoCodecOpsdWorker"));
        if (deno && situational)
            scripts = scripts.Append((SongClipDeno.SceneTurboWorker, "AIHub.SongClip.DenoSceneTurboWorker"));
        return Pin(scripts);
    }

    // The final full evaluation no longer retains unused forecast buffers.
    internal static readonly PinnedTreeFile BeforeForecastCleanup = new("song_clip_ultra3_forecast.py", 9796,
        "43662785C484856C5A32F3D89898B5D235E6C72672EA08C848C91F6DFF6E497F");
    // Same predictor before adding the inline Comfy block interface (engine sets 001/002).
    internal static readonly PinnedTreeFile BeforeInlineBlocks = new("song_clip_ultra3_forecast.py", 10659,
        "8A16846E9E30476FFA321B1B80987BBA746C11850D5BFCFC710A888DBD51B81B");

    // Before deterministic LR decoder cleanup. Accept only the complete known old binding.
    internal static readonly PinnedTreeFile[] BeforeRestoreCleanup = [
        new("song_clip_ultra3_post.py", 3511,
            "6F3520F2EF0DD374E22F06D979DE07E7E8131B8133316281BDBD5BDAA23A86A8"),
        new("song_clip_ultra3_restore.py", 7312,
            "1540216DC083FA2B1B8294C480F82CE20853E56A1E4BEAA498EBF4B297CF7A81"),
        new("song_clip_ultra3_stream.py", 3412,
            "B9E04826015EB6871CDE26BC454DFF13957FAF69681C7774EDB4620DC3BEA045")];

    internal static PinnedTreeFile[] UltraAdapters(SongClipAttempt attempt) =>
        attempt.Settings.Deno?.UltraProfile is null ? [] : Pin([
            (SongClipUltra.Worker, "AIHub.SongClip.UltraWorker"),
            ("song_clip_deno_ultra_fl.py", "AIHub.SongClip.UltraFl"),
            ("song_clip_deno_ultra_mask.py", "AIHub.SongClip.UltraMask"),
            .. SongClipUltraImprovements.Scripts(attempt)]);

    internal static PinnedTreeFile[] QualityAdapters(DenoQuality quality) =>
        (quality & SongClipDeno.Experimental) == 0 ? [] : Pin([
            ("deno_motion.py", "AIHub.Deno.Motion"), ("deno_motion_signal.py", "AIHub.Deno.MotionSignal")]);

    internal static PinnedTreeFile[] Pin(IEnumerable<(string File, string Resource)> scripts)
    {
        return scripts.Select(item => {
            using var source = typeof(H3MontageBinding).Assembly.GetManifestResourceStream(item.Resource)
                ?? throw new InvalidDataException("Missing H3 montage adapter.");
            return new PinnedTreeFile(item.File, source.Length, Convert.ToHexString(SHA256.HashData(source)));
        }).ToArray();
    }

    // Keep verified request identities while the installed files go through RuntimeFileAudit.
    internal static PinnedTreeFile[] IdentityAdapters(SongClipAttempt attempt)
    {
        var deno = SongClipModes.IsDeno(attempt);
        var adapters = AdapterFiles(deno, SongClipDeno.Accelerated(attempt), SongClipDeno.IsTurbo(attempt),
            SongClipDenoCodecOpsd.IsSelected(attempt), SongClipDeno.IsSituational(attempt));
        if (!deno) return adapters;
        if (attempt.Settings.Deno?.LipSync is null)
            return WithAdapters(adapters.Where(file => file.Path != SongClipDeno.LipSyncWorker).ToArray(), PreLipSyncAdapters);
        if (attempt.DenoRevision == 0) return WithAdapters(adapters, BeforeDirectTurbo);
        return [.. adapters, .. QualityAdapters(attempt.Settings.Deno.Quality), .. UltraAdapters(attempt)];
    }

    /// <returns>Only the ULTRA pins verified against a complete historical binding, otherwise null.</returns>
    internal static async Task<PinnedTreeFile[]?> EnsureAsync(SongClipAttempt attempt, SongClipStore store, string job,
        IReadOnlyList<ManagedModelArtifactCard> cards, CancellationToken token)
    {
        var song = await HashAsync(store.Resolve(attempt.ProjectId, attempt.Song), token);
        var references = await SongClipReferences.HashAsync(attempt, store, token);
        var deno = SongClipModes.IsDeno(attempt);
        var adapters = IdentityAdapters(attempt);
        Binding Identity(PinnedTreeFile[] scripts) => new(1, deno ? SongClipDeno.Mode : SongClipModes.Montage,
            Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
            attempt, song, references, adapters = scripts,
            pins = cards.OrderBy(c => c.ModelArtifactId, StringComparer.Ordinal).Select(c => new {
                c.ModelArtifactId, c.Revision, files = c.Files.OrderBy(f => f.RelativePath, StringComparer.Ordinal)
                    .Select(f => new { f.RelativePath, f.SizeBytes, f.Sha256 }) })
        }))));
        var expected = Identity(adapters);
        var path = Path.Combine(job, "montage-input-binding.json");
        if (File.Exists(path)) {
            var recorded = JsonSerializer.Deserialize<Binding>(await File.ReadAllTextAsync(path, token));
            if (recorded == expected) return null;
            // Duration rounding did not change any rendered shot, route or content.
            // Replace the exact historical pair, retaining all other pins and settings.
            var beforeCount = WithAdapters(adapters, BeforeFrameCount);
            if (recorded == Identity(beforeCount)) return null;
            var beforeLabel = WithAdapters(beforeCount, [PreLabelWorker]);
            if (recorded == Identity(beforeLabel)) return null;
            var beforeSingleView = WithAdapters(beforeCount, [PreSingleViewWorker]);
            if (recorded == Identity(beforeSingleView)) return null;
            // The previous worker rejected unbound style references before committing any shots.
            var beforeScopedStyle = WithAdapters(beforeCount, [PreScopedStyleWorker]);
            if (recorded == Identity(beforeScopedStyle)) return null;
            var beforeScore = WithAdapters(beforeCount, [PreScoreWorker]);
            if (recorded == Identity(beforeScore)) return null;
            // NewDirection must always retain its own montage worker and prompt semantics.
            var beforeDirection = attempt.NewDirection ? null : WithAdapters(beforeCount, [PreDirectionWorker]);
            if (beforeDirection is not null && recorded == Identity(beforeDirection)) return null;
            if (attempt.Settings.Deno?.UltraProfile is not null)
            {
                bool Verified(PinnedTreeFile[] prior) => recorded == Identity(WithAdapters(adapters, prior))
                    || recorded == Identity(WithAdapters(beforeCount, prior))
                    || recorded == Identity(WithAdapters(beforeLabel, prior))
                    || recorded == Identity(WithAdapters(beforeSingleView, prior))
                    || recorded == Identity(WithAdapters(beforeScopedStyle, prior))
                    || recorded == Identity(WithAdapters(beforeScore, prior))
                    || beforeDirection is not null && recorded == Identity(WithAdapters(beforeDirection, prior));
                if (attempt.UltraImprovementRevision == 1 && adapters.Any(file => file.Path == BeforeForecastCleanup.Path))
                {
                    var restoration = attempt.Settings.Deno.UltraProfile == "RV91";
                    if (restoration && Verified(BeforeRestoreCleanup)) return BeforeRestoreCleanup;
                    foreach (var forecast in new[] { BeforeInlineBlocks, BeforeForecastCleanup })
                    {
                        if (Verified([forecast])) return [forecast];
                        if (!restoration) continue;
                        PinnedTreeFile[] both = [forecast, .. BeforeRestoreCleanup];
                        if (Verified(both)) return both;
                    }
                }
                var maskCompatible = attempt.Settings.Deno.UltraRevision == 1
                    && adapters.Any(file => file.Path == PriorMask.Path && file.Sha256 == LocalMaskSha);
                if (maskCompatible && Verified([PriorMask])) return [PriorMask];
                if (attempt.Settings.Deno.UltraRevision == 1
                    && adapters.Any(file => file.Path == SongClipUltra.Worker && file.Sha256 == GroupedUltraSha))
                {
                    if (Verified([BeforeGroupedUltra])) return [BeforeGroupedUltra];
                    if (maskCompatible && Verified([BeforeGroupedUltra, PriorMask])) return [BeforeGroupedUltra, PriorMask];
                    // The two older workers predate both the motion and new direction policies.
                    if (attempt.NewDirection || attempt.UltraMotionRevision != 0)
                        throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
                    foreach (var prior in PriorUltraWorkers)
                    {
                        if (Verified([prior])) return [prior];
                        if (maskCompatible && Verified([prior, PriorMask])) return [prior, PriorMask];
                    }
                }
                throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            }
            if (beforeDirection is null) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            PinnedTreeFile[][] compatible = deno
                ? [PreSharedSubjectAdapters, PreSubjectVariantsAdapters, PreStorageAdapters,
                    [.. PreStorageAdapters, PriorDenoFinisher], [.. PreStorageAdapters, WorkshopDenoFinisher]]
                : [PreSharedSubjectAdapters, PreSubjectVariantsAdapters, PreStorageAdapters, PriorAdapters];
            // The grid correction only affects scenes the old renderer could not complete.
            bool Matches(PinnedTreeFile[] scripts) => recorded == Identity(scripts)
                || (deno && attempt.Settings.Deno?.LipSync is not null
                    && recorded == Identity(WithAdapters(scripts, [PreLipSyncGridAdapter])));
            if (!Matches(adapters) && !Matches(beforeCount) && !Matches(beforeLabel) && !Matches(beforeSingleView)
                && !Matches(beforeScopedStyle) && !Matches(beforeScore) && !Matches(beforeDirection)
                && !compatible.Any(previous => Matches(WithAdapters(beforeCount, previous))))
                throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            return null;
        }
        if (new[] { "montage-analysis.json", "request.json", "motion-state.json", "montage-state.json", "worker-result.json", "clip.mp4" }
            .Any(name => File.Exists(Path.Combine(job, name)))) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        token.ThrowIfCancellationRequested(); SongClipStore.Atomic(path, expected);
        return null;
    }
    internal static PinnedTreeFile[] WithAdapters(PinnedTreeFile[] current, PinnedTreeFile[] prior) =>
        current.Select(file => prior.FirstOrDefault(item => item.Path == file.Path) ?? file).ToArray();
    internal static async Task<string> HashAsync(string path, CancellationToken token)
    {
        await using var input = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(input, token));
    }
}
