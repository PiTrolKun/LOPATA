using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using AIHub.Models;
using AIHub.Services.SongClip;

namespace AIHub.Services.VideoPreparation;

internal sealed record VideoH3DenoProfile(bool Accelerate)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Output { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Turbo { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DenoQuality Quality { get; init; }
    internal bool UsesAcceleration => Accelerate || Turbo;
    internal int Width => 288;
    internal int Height => 512;
    internal int Steps => Turbo ? TurboSteps : 30;
    internal const int TurboSteps = 11;
    internal const int LegacyTurboSteps = 12;
    // The applied settings are frozen in a job, including description-based Shorts.
    // Manual Deno jobs can also have 11 or 12 steps, so check the profile first.
    internal bool DirectTurbo(VideoH3Settings settings) => Turbo && settings.Steps == TurboSteps;
    internal bool RaisedGrid => Accelerate && !Turbo && Quality.HasFlag(DenoQuality.Background);
    internal const string Worker = "h3_deno.py";
    internal const string Resource = "AIHub.H3Deno";

    internal static VideoH3DenoProfile? FromSettings(VideoH3Settings settings) => settings.DenoOutput == 0 ? null
        : new(settings.DenoAccelerate) { Output = settings.DenoQuality == DenoQuality.None ? settings.DenoOutput : 2160,
            Turbo = settings.DenoTurbo, Quality = settings.DenoQuality };

    internal VideoH3DenoPass[] Passes(VideoH3Settings settings)
    {
        if (Quality.HasFlag(DenoQuality.Background | DenoQuality.LightDetail))
            throw new InvalidDataException("VideoPrep.H3SettingsInvalid");
        var (wide, high) = settings.Aspect == "9:16" ? (false, true) : (settings.Aspect == "16:9", false);
        if (DirectTurbo(settings)) return [Pass(8, 512, 288), Pass(3, 1024, 576)];
        var total = settings.Steps;
        if (Turbo && total != LegacyTurboSteps) throw new InvalidDataException("VideoPrep.H3SettingsInvalid");
        var (first, third) = total == 30 ? (20, 5)
            : (Math.Clamp((int)Math.Round(total * 2 / 3d), 1, total - 2), Math.Max(1, total / 6));
        var second = total - first - third;
        if (RaisedGrid) return [Pass(first, 768, 432), Pass(second, 1024, 576), Pass(third, 1536, 864)];
        return [Pass(first, 512, 288), Pass(second, 768, 448), Pass(third, 1024, 576)];

        VideoH3DenoPass Pass(int count, int w, int h)
        {
            if (wide || high) return high ? new(count, h, w) : new(count, w, h);
            var size = new VideoH3Settings { Aspect = settings.Aspect };
            VideoH3WorkspaceState.Resolution(size, w * h / 1048576d);
            return new(count, size.Width, size.Height);
        }
    }

    internal object WorkerOptions(VideoH3Settings settings, SongClipDenoRuntime runtime, string? kjNodes) => new
    {
        torch = runtime.AcceleratedTorch, kjNodes,
        libraries = runtime.Attention.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries),
        passes = Passes(settings), turbo = Turbo, directTurbo = DirectTurbo(settings),
        primary = Quality.HasFlag(DenoQuality.Primary),
        motion = Quality.HasFlag(DenoQuality.Motion),
        background = Quality.HasFlag(DenoQuality.Background),
        denseFinish = Quality.HasFlag(DenoQuality.DenseFinish),
        lightDetail = Quality.HasFlag(DenoQuality.LightDetail)
    };

    internal void Apply(VideoH3Settings settings)
    {
        settings.Steps = Turbo || settings.DenoSteps == 0 ? Steps : settings.DenoSteps;
        var first = Passes(settings)[0];
        settings.Width = first.Width;
        settings.Height = first.Height;
        settings.Upscale = false;
        settings.Attention = "pytorch";
        settings.Spectrum = false;
        settings.Turbo = "off";
        settings.ContentLoraFile = "";
        settings.OutputHeight = 0; // The assembled source goes to the RTX finisher once.
        if (UsesAcceleration) settings.VramReserveGb = Math.Max(4, settings.VramReserveGb);
    }

    internal static ManagedModelArtifactCard LatentCard(string root) =>
        VideoH3Catalog.Cards(root).Single(card => card.ModelArtifactId == "video-h3-upscale-model");

    internal ManagedModelArtifactCard[] AdditionalCards(string root, bool lite) => lite
        ? [LatentCard(root), .. SongClipDenoComponents.Cards(root, UsesAcceleration)]
        : SongClipDenoComponents.Cards(root, UsesAcceleration);

    internal static PinnedTreeFile Pin()
    {
        using var script = typeof(VideoH3DenoProfile).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidDataException("VideoPrep.H3FilesRequired");
        return new(Worker, script.Length, Convert.ToHexString(SHA256.HashData(script)));
    }
}

internal sealed record VideoH3DenoPass(int Steps, int Width, int Height);
