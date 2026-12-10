using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.SongClip;

internal static class GlitchframeComponents
{
    internal const string RetiredSourceId = "song-clip-glitch-source";
    internal sealed record Part(string Id, string Name, string Repository, string Revision, string License, ManagedModelArtifactFile[] Files);
    internal static T Read<T>(string resource)
    {
        using var stream = typeof(GlitchframeComponents).Assembly.GetManifestResourceStream("AIHub.SongClip." + resource) ?? throw new InvalidDataException("Glitchframe manifest missing.");
        return JsonSerializer.Deserialize<T>(stream)!;
    }
    internal static Part[] Parts { get; } = Read<Part[]>("Components");
    internal static ManagedModelArtifactCard[] Cards(string root)
    {
        if (!Path.IsPathFullyQualified(root)) throw new InvalidDataException("Model storage must be selected.");
        return Parts.Where(p => p.Id != RetiredSourceId).Select(p => Card(root, p)).ToArray();
    }

    internal static ManagedModelArtifactCard RetiredSource(string root) =>
        Card(root, Parts.Single(p => p.Id == RetiredSourceId));

    private static ManagedModelArtifactCard Card(string root, Part p) => new()
    {
            ModelArtifactId=p.Id, Family="Glitchframe", DisplayName=p.Name, Role=ManagedModelRoles.Tool,
            RepositoryId=p.Repository, Revision=p.Revision, License=p.License,
            SourcePage=p.Id.EndsWith("sdxl", StringComparison.Ordinal) ? "https://huggingface.co/"+p.Repository : "https://github.com/OlaProeis/Glitchframe",
            IsManaged=true, IsPinned=true, Origin=ManagedModelOrigins.PredefinedScenario, ModelsRoot=root,
            InstallDirectory=Path.Combine(root,"Video","SongClip",p.Id,p.Revision), Files=p.Files.ToList(),
            Consumers=[new(){Id="song_clip",DisplayName="Glitchframe",Kind="scenario"}]
    };
    internal static async Task<string> InstallTreeAsync(ManagedModelArtifactCard card,PinnedTreeFile[] inventory,string target,bool wheels,CancellationToken token,bool repair)
    {
        target=Path.GetFullPath(target);Lopata.Updates.SafeUpdatePath.RejectLinks(target);
        if(Directory.Exists(target)) {
            try {await PinnedFileTreeVerifier.VerifyAsync(target,inventory,token,pythonCacheQuarantineDirectory:target+".bytecode");return target;}
            catch(Exception error) when(repair&&error is IOException or InvalidDataException) {
                // Only derived files are moved; downloaded originals and user media are untouched.
                token.ThrowIfCancellationRequested();Directory.Move(target,target+".quarantine-"+Guid.NewGuid().ToString("N"));ComponentAudit.Invalidate(target);
            }
        }
        var staging=target+"."+Guid.NewGuid().ToString("N")+".installing";Directory.CreateDirectory(staging);
        try {
            foreach(var f in card.Files)await PythonWheelExtractor.ExtractAsync(new(card.ModelArtifactId,card.Revision,f.RelativePath,f.SizeBytes,f.Sha256,new(f.SourceUrl)),Path.Combine(card.InstallDirectory,f.RelativePath),staging,token,wheels);
            await PinnedFileTreeVerifier.VerifyAsync(staging,inventory,token);token.ThrowIfCancellationRequested();Directory.Move(staging,target);ComponentAudit.Invalidate(target);
        } finally {if(Directory.Exists(staging))Directory.Delete(staging,true);}
        await PinnedFileTreeVerifier.VerifyAsync(target,inventory,token);return target;
    }
}
