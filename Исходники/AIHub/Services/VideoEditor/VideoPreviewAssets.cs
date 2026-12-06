using System.IO;

namespace AIHub.Services.VideoEditor;

internal static class VideoPreviewAssets
{
    internal const string VideoProxySuffix = "-source-timing.mp4";
    private const string AlphaProxySuffix = "-source-timing.webm";
    public static string DirectoryFor(VideoProject p) => p.PreviewDirectory ?? Path.Combine(VideoProjectStore.Work(p.Id), "Preview");
    internal static string VideoSuffix(VideoAsset a) => a.HasAlpha ? AlphaProxySuffix : VideoProxySuffix;
    internal static string ProxyPath(VideoProject p, VideoAsset a) => Path.Combine(DirectoryFor(p), a.Id + (a.Kind == "audio" ? ".wav" : VideoSuffix(a)));
    internal static bool HasSourceTiming(VideoAsset a) =>
        string.Equals(Path.GetFileName(a.Proxy), a.Id + VideoSuffix(a), StringComparison.OrdinalIgnoreCase);
    internal static string AudioPath(VideoProject p, VideoAsset a) => Path.Combine(DirectoryFor(p), a.Id + ".audio.m4a");
    public static async Task PrepareAsync(VideoProject p, VideoAsset a, CancellationToken token)
    {
        var directory = DirectoryFor(p); Directory.CreateDirectory(directory);
        if (a.Kind is "image" or "svg") { a.Proxy = a.Path; return; }
        if (a.Kind == "video" && a.AudioStream >= 0) await PrepareAudioAsync(p, a, token);
        if (a.Proxy is {} prepared && File.Exists(prepared) && (a.Kind == "audio" || HasSourceTiming(a))) return;
        var destination = ProxyPath(p, a);
        if (File.Exists(destination)) { a.Proxy = destination; return; }
        var temporary = Path.Combine(directory, a.Id + "." + Guid.NewGuid().ToString("N") + ".partial" + Path.GetExtension(destination));
        var args = new List<string> { "-v", "warning", "-nostdin", "-n", "-i", a.Path };
        if (a.Kind == "video" && a.HasAlpha)
            args.AddRange(["-map", "0:" + a.VideoStream, "-vf",
                "format=rgba,scale=960:540:force_original_aspect_ratio=decrease:force_divisible_by=2,setsar=1,format=yuva420p",
                "-c:v", "libvpx-vp9", "-pix_fmt", "yuva420p", "-auto-alt-ref", "0", "-threads", "2", "-b:v", "0", "-crf", "20",
                "-fps_mode", "passthrough", "-enc_time_base", "demux", "-g", "30"]);
        else if (a.Kind == "video")
            args.AddRange(["-map", "0:" + a.VideoStream, "-vf", "scale=960:540:force_original_aspect_ratio=decrease,setsar=1",
                "-c:v", "libopenh264", "-b:v", "2500k", "-fps_mode", "passthrough", "-enc_time_base", "demux",
                "-g", "30", "-force_key_frames", "expr:gte(t,n_forced*1)"]);
        else args.Add("-vn");
        if (a.AudioStream >= 0 && !a.HasAlpha) args.AddRange(["-map", "0:" + a.AudioStream, "-ar", "48000", "-ac", "2", "-c:a", a.Kind == "audio" ? "pcm_s16le" : "aac"]);
        else args.Add("-an");
        if (a.Kind == "video" && !a.HasAlpha) args.AddRange(["-movflags", "+faststart"]);
        args.Add(temporary);
        try
        {
            await VideoRuntime.RunAsync(false, args, token);
            token.ThrowIfCancellationRequested();
            try { File.Move(temporary, destination); }
            catch (IOException) when (File.Exists(destination)) { }
            a.Proxy = destination;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    internal static async Task PrepareAudioAsync(VideoProject p, VideoAsset a, CancellationToken token)
    {
        var path = AudioPath(p, a); if (File.Exists(path)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); var temporary = path + ".partial.m4a";
        if (File.Exists(temporary)) File.Delete(temporary);
        try {
            await VideoRuntime.RunAsync(false, ["-v", "warning", "-nostdin", "-n", "-i", a.Path, "-map", "0:" + a.AudioStream, "-vn", "-ar", "48000", "-ac", "2", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", "-f", "mp4", temporary], token);
            token.ThrowIfCancellationRequested(); File.Move(temporary, path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public static Task<VideoWaveform> WaveformAsync(VideoAsset a, string work, CancellationToken token) => VideoWaveform.LoadAsync(a, work, token);
}
