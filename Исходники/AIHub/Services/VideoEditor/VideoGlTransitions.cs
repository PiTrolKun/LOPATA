using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace AIHub.Services.VideoEditor;

public sealed record VideoGlTransitionDraft(string Preset, double AtSeconds, double Duration)
{
    internal void Validate()
    {
        if (!VideoGlTransitions.Presets.Contains(Preset) || !double.IsFinite(AtSeconds) || AtSeconds <= 0
            || !double.IsFinite(Duration) || Duration is < .2 or > 3)
            throw new InvalidDataException("VideoEditor.GlSettingsInvalid");
    }
}

public sealed record VideoGlTransition(string Preset, string LeftId, string RightId,
    string LeftContent, string RightContent, double Before, double After, int Width, int Height);

internal sealed record VideoCut(VideoTrack Track, VideoClip Left, VideoClip Right)
{
    internal double At => Right.Start;
}

internal static class VideoGlTransitions
{
    internal const string Id = "runtime.video.gl-transitions";
    internal const string Version = "3.7.0";
    private const double Epsilon = 1e-5;
    internal static readonly string[] Presets = ["Fade", "FlashFade", "WaterDrop", VideoMotionSmoothing.Preset];
    private static readonly ComponentManager Components = new();
    private static readonly PinnedTreeFile[] Files =
    [
        new("package/glsl3/Fade.glsl", 339, "73EAB74A602CC3DE167F99B5C7D5F2AEFDB6B8F9BA070784492DF6F3CFFB673D"),
        new("package/glsl3/FlashFade.glsl", 522, "C7BFF3BAC5D2765376F3632C8A47A824B107396A379647803AB58C5931A8DF58"),
        new("package/glsl3/WaterDrop.glsl", 3107, "079374E30A977E8561E86D0C4C36DFD0FB3BA8174AEC8E95CDFB76996D32C665"),
        new("package/LICENSE", -1, "0DB684E0150546743AE96D8ECF083BE716786D834AF7DBF8170EE8B6C247978D")
    ];

    internal static string InstallPath => Components.GetInstallDirectory(ComponentCatalog.Find(Id)!);
    internal static bool IsInstalled => Components.GetStatus().Any(s => s.Entry.Id == Id && s.IsAvailable)
        && Files.All(file => File.Exists(Path.Combine(InstallPath, file.Path)));

    internal static async Task<string> ShaderAsync(string preset, CancellationToken token)
    {
        if (!Presets.Contains(preset) || preset == VideoMotionSmoothing.Preset)
            throw new InvalidDataException("VideoEditor.GlSettingsInvalid");
        if (!IsInstalled)
            await Components.DownloadAndInstallAsync(Id, null, token, forceReinstall: true);
        await ComponentLicenseGate.EnsureAsync([Id, "viewer.webview2", "nuget.Microsoft.Web.WebView2"], token);
        await RuntimeFileAudit.VerifyAsync(Id, InstallPath, Version, Files, token);
        await WebView2ComponentAudit.VerifyAsync(token);
        return RuntimeFileAudit.Contained(InstallPath, $"package/glsl3/{preset}.glsl");
    }

    internal static IEnumerable<VideoCut> Cuts(VideoProject project, bool includeHidden = false)
    {
        foreach (var track in project.Tracks.Where(track => track.Kind == "video" && !track.OverlayLayer &&
            (includeHidden || !track.Hidden && !track.Muted)))
        {
            var clips = track.Clips.OrderBy(clip => clip.Start).ToArray();
            for (var index = 1; index < clips.Length; index++)
            {
                var left = clips[index - 1];
                var right = clips[index];
                if (Math.Abs(left.Start + left.Duration - right.Start) <= Epsilon && Source(left) && Source(right))
                    yield return new(track, left, right);
            }
        }
        bool Source(VideoClip clip) => clip.AssetId is { } id &&
            project.Assets.Any(asset => asset.Id == id && asset is { Kind: "video", HasAlpha: false, GlTransitionPreset: null });
    }

    internal static VideoCut Resolve(VideoProject project, VideoGlTransitionDraft request, string? leftId = null, string? rightId = null)
    {
        request.Validate();
        var cuts = Cuts(project).Where(cut => Math.Abs(request.AtSeconds - cut.At) <= Math.Max(1 / project.Fps, .05) &&
            (leftId is null || cut.Left.Id == leftId) && (rightId is null || cut.Right.Id == rightId)).ToArray();
        return cuts.Length == 1 ? cuts[0] : throw new InvalidOperationException("VideoEditor.GlSelectCut");
    }

    internal static VideoGlTransition Attach(VideoProject project, VideoCut cut, string preset, double before, double after) =>
        new(preset, cut.Left.Id, cut.Right.Id, Fingerprint(project, cut.Left), Fingerprint(project, cut.Right),
            before, after, project.Width, project.Height);

    internal static int Reconcile(VideoProject project)
    {
        if (!project.Tracks.Any(track => track.Clips.Any(clip => clip.GlTransition is not null))) return 0;
        var cuts = Cuts(project, includeHidden: true).ToDictionary(cut => (cut.Left.Id, cut.Right.Id));
        var removed = 0;
        var orphaned = new HashSet<string>();
        var accepted = new HashSet<(string, string)>();
        foreach (var track in project.Tracks.ToArray())
        {
            var changed = false;
            foreach (var clip in track.Clips.Where(clip => clip.GlTransition is not null).ToArray())
            {
                var transition = clip.GlTransition!;
                var pair = (transition.LeftId, transition.RightId);
                if (cuts.TryGetValue(pair, out var cut) &&
                    transition.Width == project.Width && transition.Height == project.Height &&
                    transition.LeftContent == Fingerprint(project, cut.Left) && transition.RightContent == Fingerprint(project, cut.Right)
                    && accepted.Add(pair))
                {
                    clip.Start = cut.At - transition.Before;
                    clip.Duration = transition.Before + transition.After;
                    clip.SourceIn = 0;
                    clip.Speed = 1;
                    continue;
                }
                track.Clips.Remove(clip);
                if (clip.AssetId is { } id) orphaned.Add(id);
                removed++;
                changed = true;
            }
            if (changed && track.OverlayLayer && track.Clips.Count == 0) project.Tracks.Remove(track);
        }
        var referenced = project.Tracks.SelectMany(track => track.Clips).Select(clip => clip.AssetId).ToHashSet();
        project.Assets.RemoveAll(asset => orphaned.Contains(asset.Id) && !referenced.Contains(asset.Id));
        return removed;
    }

    private static string Fingerprint(VideoProject project, VideoClip clip)
    {
        var asset = project.Asset(clip.AssetId!);
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            asset.Id, asset.Length, asset.LastWriteUtc, clip.Duration, clip.SourceIn, clip.Speed, clip.Freeze,
            clip.X, clip.Y, clip.Scale, clip.Rotation, clip.Opacity, clip.Brightness, clip.Contrast, clip.Saturation,
            clip.CropLeft, clip.CropTop, clip.CropRight, clip.CropBottom, clip.FadeIn, clip.FadeOut
        })));
    }
}
