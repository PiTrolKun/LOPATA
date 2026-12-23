using System.IO;
using System.Security.Cryptography;

namespace AIHub.Services.SongClip;

internal static class SongClipImport
{
    internal static async Task<SongClipProject> AddSongAsync(SongClipStore store,SongClipProject current,string source,CancellationToken token)
    {
        using var input=File.OpenRead(source);
        var hash=Convert.ToHexStringLower(await SHA256.HashDataAsync(input,token));
        // In the desktop store, sources/*.json identifies a path, not the audio bytes.
        // Compare with the original import even when that file has been replaced in place.
        var same = current.Song.Length > 0 && (current.Song.StartsWith("sources/", StringComparison.Ordinal)
            ? current.ImportedSongSha256 == hash
            : Path.GetFileNameWithoutExtension(current.Song) == hash);
        var next = current;
        if (current.Song.Length > 0 && !same)
        {
            next = SongClipProject.CreateDraft();
            if (SongClipVariantCatalog.CanGenerateModel(current.Model, current.Settings.Motion.Mode))
            {
                next.Model = current.Model;
                next.Settings = current.Settings with { Prompt = new SongClipSettings().Prompt };
                next.NewDirection = next.Model == H3MusicRunner.ModelId && next.Settings.Motion.Mode == SongClipDeno.Mode;
                next.LegacyModel = current.LegacyModel;
                next.LegacySettings = current.LegacySettings is { } legacy ? legacy with { Prompt = next.Settings.Prompt } : null;
                next.UltraSettings = current.UltraSettings;
            }
        }
        var owned=await store.ImportAsync(next.Id,source,token);
        token.ThrowIfCancellationRequested();
        next.Song=owned;
        if (owned.StartsWith("sources/", StringComparison.Ordinal))
            next.ImportedSongSha256 = hash;
        next.SongFileName=Path.GetFileName(source);
        if(next.Name.Length==0)next.Name=Path.GetFileNameWithoutExtension(source);
        return next;
    }
}
