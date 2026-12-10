using System.IO;
using AIHub.Models;

namespace AIHub.Services;

public enum MusicFtwDecoder { X3V1, X3V2, X3V31, X3V32 }

internal sealed record MusicFtwDecoderInfo(MusicFtwDecoder Kind, string Id, string Version, string Revision, string Hash)
{
    internal string FileName => $"YuE2-VAE-RS-x3_{Version}-F32.gguf";
    public string DisplayName => $"VAE-RS x3 {Version}";
}

internal static class MusicFtwDecoders
{
    internal const string Revision = "17a032554c7b449c40a5566d1d414eccce884d0a";
    internal static IReadOnlyList<MusicFtwDecoderInfo> Profiles { get; } =
    [
        new(MusicFtwDecoder.X3V1, MusicFtwCatalog.DecoderId, "v1", MusicFtwCatalog.VaeRevision,
            "368a91278f0b25e67bc14b1a894f9e8c341c5fccb70afa880fbc1de6afdb4959"),
        new(MusicFtwDecoder.X3V2, "music-yue2-ftw-vae-v2", "v2", Revision,
            "93de6e8a18246670f4cf49d5f4f193aece95dda48463eda13a303e7f0d313f97"),
        new(MusicFtwDecoder.X3V31, "music-yue2-ftw-vae-v3-1", "v3.1", Revision,
            "6d7f2716e8eda567f65de7cf6566f7ba44a8545603cb33fc7b93cd744f9e8873"),
        new(MusicFtwDecoder.X3V32, "music-yue2-ftw-vae-v3-2", "v3.2", Revision,
            "887015e218fbaa7b028059f2f2ca148629e6a1a488670a3303485a029378977c")
    ];

    internal static MusicFtwDecoderInfo Get(MusicFtwDecoder decoder) =>
        Profiles.FirstOrDefault(profile => profile.Kind == decoder) ?? throw new InvalidDataException("Music.Ftw.InvalidSettings");

    internal static ManagedModelArtifactCard Card(string root, MusicFtwDecoder decoder)
    {
        var profile = Get(decoder);
        return MusicFtwCatalog.Cards(root, MusicFtwCatalog.Q8, decoder: decoder).Single(card => card.ModelArtifactId == profile.Id);
    }

    internal static string PathFor(string root, MusicFtwDecoder decoder)
    {
        var card = Card(root, decoder);
        return Path.Combine(card.InstallDirectory, card.Files.Single().RelativePath);
    }

    internal static async Task PrepareAsync(string root, MusicFtwDecoder decoder, Action<string> log, CancellationToken token)
    {
        if (decoder == MusicFtwDecoder.X3V1) return;
        var card = Card(root, decoder);
        await ComponentLicenseGate.EnsureAsync(card.ModelArtifactId, token);
        var library = new ManagedModelLibraryStore();
        card = library.Upsert(card);
        using var acquisition = new ManagedModelAcquisitionService(library);
        var verified = await acquisition.VerifyAsync(card.ModelArtifactId, null, token);
        if (verified.Status == ManagedModelStatuses.Installed) return;
        log("[VAE] " + card.DisplayName + " · 803 MB");
        var downloaded = await acquisition.DownloadAsync(card.ModelArtifactId, null, token);
        if (downloaded.Status != ManagedModelStatuses.Installed) throw new IOException("Music.Ftw.RuntimePackage");
    }
}
