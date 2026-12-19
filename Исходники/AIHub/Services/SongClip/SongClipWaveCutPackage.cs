using System.IO;
using AIHub.Models;

namespace AIHub.Services.SongClip;

/// <summary>The releases share a filename and length, but not weights. Keep the old file
/// and any interrupted v3 transfer isolated from the new download until explicitly removed.</summary>
internal sealed record SongClipWaveCutPackage(ManagedModelArtifactCard Weights, ManagedModelArtifactCard Engine,
    long MissingBytes)
{
    internal const string Id = "songclip-qwen4-wavecut";
    internal const string EngineId = Id + "-engine";
    internal const string Current = "8b9b81171545662df45815b77aed3d28c6fd16ab";
    internal const string Previous = "c305be005f039fcd1bff7cac9021576d4dc73551";
    internal const string Ple = "f11ba7adcab2d13907ca6d264c7428484bf76ff3";
    internal const string MainFile = "Qwen4-35B-A3B-UD-IQ4_XS-ninfer-v3.ninfer";
    private const string PleFile = "Qwen4-35B-A3B-ngram-table-IQ4_NL-ninfer-v3.ninfer";
    private const string ModelRepo = "WaveCut/Qwen4-35B-A3B-UD-IQ4_XS-NInfer-all";
    private const string PleRepo = "WaveCut/Qwen4-35B-A3B-ngram-table-NInfer-all";
    private const string Releases = "https://github.com/iamwavecut/ninfer-all/releases";

    internal sealed record Build(string Revision, string Release, long Size, string ArchiveHash,
        string ServerHash, string InventoryHash)
    {
        internal string Folder => "ninfer-windows-x64-cuda13.4-sm75-80-86-89-120a-" + Revision;
        internal string Archive => Folder + ".7z.001";
    }

    internal static readonly Build Latest = new("2a09a2a47c81", "2026-12-19.9", 801176684,
        "72e29bcf4d3d06c0a56d719f3b2d1a1201d4dbb3a9c4feb1e79574b6860a1204",
        "2533e1a292fb5040508187b32a0229d9e1192f844b7778baddac0812cef09de1",
        "66b4844f9be4827c0a8eb033bb6dfa1f46f3e0e2a9a06cf00d11485dec6b7281");
    internal static readonly Build Legacy = new("758baa4a944d", "2026-12-08.1", 780327683,
        "5e47750bd7cce3b02632b95b560ce3b457c14002175f3d215147e5b75ccdd872",
        "150e5292dcb5c9d11f0936cbda2ae021ef6177f165cc8552f2772259bddcaa1f",
        "8072050c53c7fbbddbcc7fbac6bef8edb8cb3cab1f7093f656fe5eaa8a27ef89");

    internal Build Runtime => Engine.Revision == Legacy.Revision ? Legacy : Latest;
    internal string Identity => $"{Weights.Revision}/{Ple}/{Runtime.Revision}";
    internal ManagedModelArtifactCard[] Cards => [Weights, Engine];

    internal static ManagedModelArtifactCard[] NewCards(string root, ModelStorageAddresses? storage = null) =>
        [WeightsCard(root, false, storage), EngineCard(root, Latest, storage)];

    private static ManagedModelArtifactCard WeightsCard(string root, bool old, ModelStorageAddresses? storage)
    {
        var main = old
            ? Artifact(MainFile, "", 21638727424, "459e95f6b2699530268a5c631b23ed636c5d1dfffd725198303f581694ac9edd")
            : Artifact(Current[..12] + "/" + MainFile, $"https://huggingface.co/{ModelRepo}/resolve/{Current}/{MainFile}",
                21638727424, "27d44f12ff04f6609391fed9882408aea60644f7623cf0198d451cba17420e48");
        return Locate(root, storage, new()
        {
            ModelArtifactId = Id, DisplayName = "Qwen4‑35B‑A3B WaveCut", Provider = "Hugging Face",
            RepositoryId = old ? "WaveCut/Qwen4-35B-A3B-UD-IQ4_XS-NInfer-v3" : ModelRepo,
            Revision = old ? Previous : Current, SourcePage = "https://huggingface.co/" + ModelRepo,
            Files = [main, Artifact(PleFile, $"https://huggingface.co/{PleRepo}/resolve/{Ple}/{PleFile}",
                11520262144, "3e80ff27db61a06ada8e8357b68be81318159396b86e38254c9fa235d56c7c24")]
        });
    }

    private static ManagedModelArtifactCard EngineCard(string root, Build build, ModelStorageAddresses? storage) =>
        Locate(root, storage, new()
        {
            ModelArtifactId = EngineId, DisplayName = "NInfer · Windows CUDA", Provider = "GitHub",
            RepositoryId = "iamwavecut/ninfer-all", Revision = build.Revision, SourcePage = $"{Releases}/tag/{Latest.Release}",
            Files = [Artifact(build.Archive, build == Legacy ? "" : $"{Releases}/download/{build.Release}/{build.Archive}",
                build.Size, build.ArchiveHash)]
        });

    private static ManagedModelArtifactCard Locate(string root, ModelStorageAddresses? storage, ManagedModelArtifactCard card)
    {
        card.Family = card.DisplayName;
        card.Role = ManagedModelRoles.Tool;
        card.License = "Apache-2.0";
        card.Format = "NInfer";
        card.RuntimeBackend = "NInfer / CUDA";
        card.ModelsRoot = root;
        card.InstallDirectory = Path.Combine(root, "SongClip", "Qwen4-WaveCut");
        if (card.ModelArtifactId == EngineId)
            card.InstallDirectory = Path.Combine(card.InstallDirectory, "engine-package");
        card.Origin = ManagedModelOrigins.PredefinedScenario;
        card.IsManaged = card.CanRemoveFiles = true;
        var addresses = (storage ?? ModelStorageAddresses.Current).Read();
        // Keep the user's chosen storage when a patch changes an artifact revision.
        var address = addresses.FirstOrDefault(a => ModelStorageAddresses.Matches(a, card.ModelArtifactId, card.Revision))
            ?? addresses.FirstOrDefault(a => ModelStorageAddresses.Matches(a, card.ModelArtifactId,
                card.ModelArtifactId == Id ? Previous : Legacy.Revision));
        if (address != null)
        {
            card.ModelsRoot = address.ModelsRoot;
            card.InstallDirectory = address.Directory;
        }
        return card;
    }

    private static ManagedModelArtifactFile Artifact(string path, string url, long size, string sha) => new()
    { RelativePath = path, SourceUrl = url, SizeBytes = size, Sha256 = sha, Purpose = "screenwriter" };

    internal static ManagedModelArtifactFile? Mirror(ManagedModelArtifactCard card, ManagedModelArtifactFile file)
    {
        if (card.ModelArtifactId != Id) return null;
        var (repo, commit) = file.SourceUrl switch
        {
            "https://huggingface.co/" + ModelRepo + "/resolve/" + Current + "/" + MainFile =>
                (ModelRepo, "cbaff3542a69a1190ac0859ee465c7a41ad61170"),
            "https://huggingface.co/" + PleRepo + "/resolve/" + Ple + "/" + PleFile =>
                (PleRepo, "34ab9a1e0238c355fbc398c58a02ac8220361c4b"),
            _ => ("", "")
        };
        if (commit.Length == 0) return null;
        var source = $"https://huggingface.co/LOPATA-AI-Hub/WaveCut-{repo[8..]}/resolve/{commit}/{Path.GetFileName(file.RelativePath)}";
        return Artifact(file.RelativePath, source, file.SizeBytes, file.Sha256);
    }

    internal static string PathOf(ManagedModelArtifactCard card, int index = 0) =>
        RuntimeFileAudit.Contained(card.InstallDirectory, card.Files[index].RelativePath);

    internal static async Task<SongClipWaveCutPackage> ResolveAsync(string root, CancellationToken token,
        ModelStorageAddresses? storage = null)
    {
        using var operation = ComponentAudit.CaptureOperation();
        var cards = NewCards(root, storage);
        var weights = cards[0];
        var engine = cards[1];
        long missing = 0;
        if (!await ValidAsync(weights, 0, token))
        {
            var previous = WeightsCard(root, true, storage);
            if (await ValidAsync(previous, 0, token))
            {
                weights = previous;
                var legacy = EngineCard(root, Legacy, storage);
                if (await ValidAsync(legacy, 0, token)) engine = legacy;
            }
            else missing += Remaining(weights, 0);
        }
        if (!await ValidAsync(weights, 1, token)) missing += Remaining(weights, 1);
        if (!await ValidAsync(engine, 0, token)) missing += Remaining(engine, 0);
        return new(weights, engine, missing);
    }

    private static long Remaining(ManagedModelArtifactCard card, int index)
    {
        var size = card.Files[index].SizeBytes;
        var path = PathOf(card, index);
        var primary = SegmentedModelFileDownloader.GetPartialStoredBytes(path, size);
        var backup = SegmentedModelFileDownloader.GetPartialStoredBytes(path + ".mirror", size);
        return Math.Max(1L, size - Math.Max(primary, backup));
    }

    internal static async Task<bool> ValidAsync(ManagedModelArtifactCard card, int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var item = card.Files[index];
        var info = new FileInfo(PathOf(card, index));
        if (!info.Exists || info.Length != item.SizeBytes) return false;
        try
        {
            var stamp = $"{card.Revision}/{info.CreationTimeUtc.Ticks}/{info.LastWriteTimeUtc.Ticks}";
            await RuntimeFileAudit.VerifyAsync(card.ModelArtifactId, card.InstallDirectory, stamp,
                [new(item.RelativePath, item.SizeBytes, item.Sha256)], token);
            return true;
        }
        catch (InvalidDataException) { return false; }
        catch (FileNotFoundException) { return false; }
    }
}
