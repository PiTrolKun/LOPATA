using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.SongClip;

// CLIP-01@1 is a fixed synthetic load, not a reconstruction of a user's song.
internal static class ClipStandFixture
{
    internal const int Frames = 105, RawFrames = 107, Rate = 24, Seed = 1704396213;
    internal const double Seconds = Frames / (double)Rate;
    private const string Audio = "pulse.wav", Picture = "soloist.png";
    private const string Role = "The copper stage puppet with a teal collar is the only singer.";

    internal static async Task<SongClipAttempt> CreateAsync(SongClipStore store, string modelsRoot,
        int connections, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var id = Guid.NewGuid().ToString("N");
        var folder = store.Folder(id);
        Lopata.Updates.SafeUpdatePath.RejectLinks(folder);
        if (Directory.Exists(folder)) throw new IOException("ClipStand.WorkspaceBusy");
        Directory.CreateDirectory(folder);
        SongClipUltraBenchmark.WriteBacking(store.Resolve(id, Audio));
        WritePortrait(store.Resolve(id, Picture));
        var attempt = CreateAttempt(id, modelsRoot, connections);
        return await BindAsync(store, attempt, token);
    }

    // License review uses this same recipe without creating a project or writing test inputs.
    internal static SongClipAttempt CreateAttempt(string id, string modelsRoot, int connections)
    {
        var reference = SongClipDirectionReference.Create(Picture, Role, new SongClipDirectionCard
        {
            EntityId = "61b78c85f5dd49e8ba1e3009e441d1c1", Role = "leadVocal", Lead = true
        });
        var settings = SongClipProject.DefaultDenoSettings() with
        {
            Deno = SongClipUltra.Create("RV91", 3840, 2160, SongClipLipSync.Enhanced),
            Seed = Seed, Prompt = "One continuous shot of a singing stage puppet under warm theatre lights."
        };
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), id, Audio, Picture, "CLIP-01", "", "",
            settings, modelsRoot, connections)
        {
            Model = H3MusicRunner.ModelId, References = [reference], NewDirection = true,
            PlanningVersion = 1, DenoRevision = 1, UltraMotionRevision = 0, UltraImprovementRevision = 1,
            MaintenanceComfy = VideoH3RuntimeCatalog.UsesMaintenanceComfy
        };
        H3MontageRunner.ValidateSettings(attempt);
        return attempt;
    }

    private static async Task<SongClipAttempt> BindAsync(SongClipStore store, SongClipAttempt attempt, CancellationToken token)
    {
        var analysis = new SongClipMontageAnalysis
        {
            AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision, DurationSeconds = Seconds,
            Slots = [new(1, 0, Seconds)]
        };
        var plan = new SongClipMontagePlan
        {
            InputHash = SongClipMontageProtocol.InputHash(attempt, analysis),
            GlobalStyle = "Soft amber light and turquoise shadows on a dark stage, hand-painted wood grain.",
            ReferenceRoles = [new(1, "performer", Role)],
            Shots = [new(1, 0, Seconds,
                "The camera moves slowly toward <Subject 1> singing on a dark stage. The puppet tilts its head and opens its mouth in rhythm.",
                [], "fresh", true, [1], "close_up", "eye_level")],
            Assistants = [new("lopata-clip-stand", "CLIP-01", "1", "fixed synthetic storyboard")]
        };
        plan = SongClipMontageProtocol.Validate(plan, attempt, analysis, allowEditedPrompts: true);
        // Compute the binding without loading a model. The real worker route still
        // reopens the audio and validates its duration and every input hash.
        var binding = await SongClipPortableCheckpoint.SourceBindingAsync(attempt, store, analysis, token);
        return attempt with { ApprovedScript = new(analysis, plan, binding, []) };
    }

    // Integer coordinates only. No font rendering, personal photo or random seed.
    private static void WritePortrait(string file)
    {
        const int size = 512;
        var pixels = new byte[size * size * 3];
        for (int y = 0; y < size; ++y)
        for (int x = 0; x < size; ++x)
        {
            int dx = x - size / 2, mirror = Math.Abs(dx);
            bool Oval(int cx, int cy, int a, int b) =>
                (long)(mirror - cx) * (mirror - cx) * b * b + (long)(y - cy) * (y - cy) * a * a <= (long)a * a * b * b;
            int color = 0x112036;
            if (Oval(0, 245, 204, 213)) color = 0x28455a;
            if (Oval(0, 532, 190, 122)) color = 0x137a80;
            if (mirror < 52 && y is > 355 and < 438) color = 0xa15135;
            if (Oval(0, 421, 111, 32)) color = 0x46c9bd;
            if (Oval(148, 236, 28, 44)) color = 0xe9a64a;
            if (Oval(0, 221, 149, 181)) color = 0xc36a3c;
            if (Oval(0, 229, 134, 156)) color = 0xf4ad68;
            if (Oval(0, 119, 111, 44)) color = 0x603837;
            if (Oval(0, 103, 106, 34)) color = 0x137a80;
            if (Oval(59, 219, 40, 35)) color = 0xfff0c4;
            if (Oval(56, 221, 20, 26)) color = 0x112036;
            if (Oval(49, 211, 6, 6)) color = 0xffffff;
            if (Oval(0, 266, 20, 15)) color = 0xd57343;
            if (Oval(0, 316, 44, 25)) color = 0x622932;
            if (Oval(0, 328, 26, 8)) color = 0xe77962;
            int offset = (y * size + x) * 3;
            pixels[offset] = (byte)(color >> 16);
            pixels[offset + 1] = (byte)(color >> 8);
            pixels[offset + 2] = (byte)color;
        }
        var source = BitmapSource.Create(size, size, 96, 96, PixelFormats.Rgb24, null, pixels, size * 3);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
        encoder.Save(output);
    }
}
