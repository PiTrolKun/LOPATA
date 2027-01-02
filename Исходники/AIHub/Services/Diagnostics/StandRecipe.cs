using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace AIHub.Services.Diagnostics;

internal static class StandRecipe
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static Dictionary<string, string> Inputs(string code) => code switch
    {
        StopStand.Code => new() { ["stop"] = StopStand.FixtureHash },
        ReportsStand.Code => new() { ["reports"] = ReportsStand.FixtureHash },
        MusicKaraokeStand.Code => new() { ["wav"] = AudioStand.WaveHash, ["pcm"] = AudioStand.PcmHash },
        CharacterStand.Code => new() { ["shape"] = CharacterStand.ShapeHash, ["frame"] = CharacterStand.FrameHash },
        CharacterFitStand.Code => new() { ["rgba"] = CharacterFitStand.SheetHash },
        CharacterPoseStand.Code => new() { ["pose"] = CharacterPoseStand.FixtureHash },
        CharacterSketchStand.Code => new() { ["sketch"] = CharacterSketchStand.FixtureHash },
        CharacterContactsStand.Code => new() { ["contacts"] = CharacterContactsStand.FixtureHash },
        CharacterFormStand.Code => new() { ["form"] = CharacterFormStand.FixtureHash },
        CharacterAdvisorStand.Code => new() { ["advisor"] = CharacterAdvisorStand.FixtureHash },
        "AUDIO-01@1" => new() { ["wav"] = AudioStand.WaveHash, ["pcm"] = AudioStand.PcmHash,
            ["cover"] = AudioStand.CoverHash, ["manifest"] = AudioStand.ManifestHash },
        "CLIP-01@1" => new() { ["audio"] = "814459FFD1E8A4E2F65F2ABA9B59D84A0A973445708641F6316C3EDA51751845",
            ["reference"] = "9AF2CB2F042DF2FE1057948504BEEEFECFBF8F218C6229746C0CB2B772C0EAA1",
            ["plan"] = "748AE50EE58B2FCF7969ECAA202BF1B55765469C7543F184943B571B97D03BAE",
            ["manifest"] = "65E0FB12D14BA8DA260D5C50E98E63DEF424F930AD73040AA82415B4B0BFDE07" },
        "CLIP-02@1" => new() { ["audio"] = "814459FFD1E8A4E2F65F2ABA9B59D84A0A973445708641F6316C3EDA51751845",
            ["reference"] = "9AF2CB2F042DF2FE1057948504BEEEFECFBF8F218C6229746C0CB2B772C0EAA1",
            ["plan"] = "748AE50EE58B2FCF7969ECAA202BF1B55765469C7543F184943B571B97D03BAE",
            ["materials"] = "805F84E12973052638F243A436EC49413E410643CF90C2EADAA2830F377AEB12" },
        _ => throw new StandFailure("Mismatch", true)
    };

    internal static bool MatchesInputs(string code, Dictionary<string, string> actual) =>
        Inputs(code).All(p => actual.TryGetValue(p.Key, out var value) && value == p.Value);

    private static string Description(string code) => code switch
    {
        StopStand.Code => "Four parked jobs. Stop twice, drain isolated worker tree, reopen, start new work, manually resume one. No model or network.",
        MusicKaraokeStand.Code => "Synthetic PCM16 48000 stereo frames at 48000 Hz. Native exit codes 0 and 5. "
            + "Two jobs with one line 'Test' at 100-800 ms. Alignment exit 1, then success or exit 1 again. "
            + "Hidden until ready or unavailable. One delivery each, no PCM changes. No models or network.",
        ReportsStand.Code => "Synthetic reports v2. Test 64 choices x 2 languages x 2 aliases, pause, recovery, duplicate and private data suppression, local retry, revocation, reminders. No network.",
        CharacterFormStand.Code => "Three.js form panel, 120 controls, drag to +2, check both edges, belly curve, restore, left hand at 1.25, firmness and base clothing.",
        CharacterAdvisorStand.Code => "Replay a fixed Gemma sketch analysis with 3D geometry. Check the rear view "
            + "and visible inverted face in the original and retry prompts. Reject a conflicting view. "
            + "No models, rendering or image quality assessment.",
        CharacterContactsStand.Code => "Local Three.js. Female template bent forward 90 +/- 1 degrees. "
            + "One palm on the knee, the other on the back of the opposite thigh. Each surface gap 0-20 mm, foot drift 0-1 mm. "
            + "Pose protection blocks a trial edit and permits it after release. "
            + "Two sample variants, cancel and retry, compare with source, export selection. No model or disk export. 60 s.",
        CharacterSketchStand.Code => "Local Three.js. Female template bent 90 degrees, one unshaded 1024x1024 target and two distinct views of this pose from other angles. "
            + "1000-120000 ink pixels, white ratio 0.6-0.999, contour overlap 0.6-1 with the source view and pose. "
            + "Masked edits retain the original input. No image generation or art quality assessment. 60 s.",
        CharacterPoseStand.Code => "Local Three.js. Female template. Rotation rings on at least 14 pose points, three axes each. "
            + "Waist bend 55 +/- 0.1 degrees, foot drift 0-1 mm, head drops 100-2000 mm. "
            + "Check lower lip coverage and a gradient on both lips. 60 s.",
        CharacterFitStand.Code => "Local Three.js. Black 900x560 RGBA sheet, front/profile/back, 500 px tall, 1 px wrist gap, front cuff touches left edge. "
            + "Shoulders/chest/waist/hips 142/100/92/130 px, chest/belly depth 96/82 px, tolerance 4 px. "
            + "At least two sections move by 5 mm or more and total absolute ratio error decreases. 60 s.",
        CharacterStand.Code => "Local Three.js. Waist drift up to 1 mm, depth increase at least 10 mm. Branch and reopen. "
            + "Jacket with one shortened sleeve. Check cancellation, 1-50 mm drop, stale and restored mesh. "
            + "Blender 4.5.18 CPU, 12 samples, RGBA 244x196. Check two materials, orientation, alpha and metadata. 180 s.",
        "AUDIO-01@1" => "Synthetic PCM 48000 stereo frames at 48000 Hz, 16 bit. FLAC with cover. Decode to PCM, 0 mismatches. 60 s.",
        "CLIP-02@1" => "Isolated lightPRO draft. Reopen saved plan, revisit materials, verify bindings and accepted scenes.",
        "CLIP-01@1" => "Engine set 003. Synthetic WAV and 512x512 reference. RV91 3840x2160 24 fps 105/107 frames, seed 1704396213. "
            + "SOL auto grouping, 10+3, enhanced lips, live preview, 1 retry per stage. Duration +/-100 ms. Resume without recompute. 180 min.",
        _ => throw new StandFailure("Mismatch", true)
    };

    internal static (string Hash, byte[] Manifest, bool Verified) Create(string code, StandCase[] tests)
    {
        var cases = tests.Select(c => new { c.Code, c.Steps, inputs = Inputs(c.Code), recipe = Description(c.Code) }).ToArray();
        var conditions = new { runner = 1, repeats = 1, freshFolder = true, warmup = false, cache = "existing",
            clock = "monotonic-ms", automaticDownload = false };
        var jobHash = Hash(JsonSerializer.SerializeToUtf8Bytes(new { code, cases, conditions }, Json));
        var reference = (code, jobHash) switch
        {
            (MusicKaraokeStand.Code, "500C717D8FB7644CA2AA2BFA2849D06A8DD4DABF13642EC35923BA1CA7C39F59") =>
                new { runId = "8858548201cb4b1492ef93243789c26d", build = "0.11.84-dev", gpu = "RTX 4090", elapsedMs = 491L, status = "passed" },
            (ReportsStand.Code, "631DDB13C9DA4C9428F49636A0CF7062053002E26AADAF8E8E923ED62687D988") =>
                new { runId = "c5ed6d31ba26402eba171e108e295e4e", build = "0.11.80-dev", gpu = "RTX 4090", elapsedMs = 159L, status = "passed" },
            (StopStand.Code, "8B5D7B3EA04FA7BBB88003BD69AD005EEEBB24CF347E5911BF14C014A5CAB2A7") =>
                new { runId = "0ad957525bc04eca9e393266c091e05d", build = "0.11.80-dev", gpu = "RTX 4090", elapsedMs = 615L, status = "passed" },
            (CharacterFormStand.Code, "FAD832CA7FEE7380CF5662759884682FCA1D32E3B288FD00BC1A0EC482B75FC0") =>
                new { runId = "8f6f7f9473f048f5876d77fbf637ede0", build = "0.11.79-dev", gpu = "RTX 4090", elapsedMs = 5317L, status = "passed" },
            (CharacterAdvisorStand.Code, "9180FEC53DC976D0BF6C41765D7EB26F207733622DEEEAC752477D19E00B387F") =>
                new { runId = "eddcb809dd114657b228e7e0212e304b", build = "0.11.78-dev", gpu = "RTX 4090", elapsedMs = 120L, status = "passed" },
            (CharacterContactsStand.Code, "BEFC9467B37087FF51C8343DD861C930CF77B35A18A692D72C505B7202B863C3") =>
                new { runId = "98ef0c92ab304027bb7ca652044c781a", build = "0.11.77-dev", gpu = "RTX 4090", elapsedMs = 5266L, status = "passed" },
            (CharacterSketchStand.Code, "76D54896C4CA91BC12DB3479CAF0C7AD12E18FE02740FD3833DBA965C52C0C3A") =>
                new { runId = "62112b33880c404085d8b384a7ebf238", build = "0.11.76-dev", gpu = "RTX 4090", elapsedMs = 5256L, status = "passed" },
            (CharacterPoseStand.Code, "A8EF4A85B8A0776759E03C1FBD6C0DC32DAF380D5CFDE15A30DF1FA5E76CFEFA") =>
                new { runId = "fe1c249edd6e4724afc7e8bb4e0c69c4", build = "0.11.75-dev", gpu = "RTX 4090", elapsedMs = 6181L, status = "passed" },
            (CharacterFitStand.Code, "4255901B4D3DA6436327B67692A9F15F5F750390DADAC444D1BD865DB3BA9281") =>
                new { runId = "c1240339c60f41f083d6f2b3f48e742d", build = "0.11.74-dev", gpu = "RTX 4090", elapsedMs = 5224L, status = "passed" },
            (CharacterStand.Code, "4C7DC086C9F9520E77855CEFAAFE8152261084FC76557108307199757FEBD795") =>
                new { runId = "2963ada82eab4a10a044f4b0c5eec6c5", build = "0.11.73-dev", gpu = "RTX 4090", elapsedMs = 11457L, status = "passed" },
            ("AUDIO-01@1", "4F64003055F3A3A832AE9F1D9CCA71E8D20B7640C5BF23F1978C31915DB36EF3") =>
                new { runId = "01d479f4018c470998712d1c92b046f1", build = "0.11.72-dev", gpu = "RTX 4090", elapsedMs = 610L, status = "passed" },
            ("CLIP-02@1", "7D6BAF1E7A6675F4E8F5F3BEB92243B85C0004B99239FC223DEEA2DD443B2221") =>
                new { runId = "c9b3a7414bb04a22af49469bb9bf0177", build = "0.11.72-dev", gpu = "RTX 4090", elapsedMs = 312L, status = "passed" },
            ("ALL@1", "F7089CA3931B16C70BF426D95DB061439C919CBD2D5BB7819E23DC6367F46D1C") =>
                new { runId = "e8c8c723d3974002a8ebf0f31f6289db", build = "0.11.72-dev", gpu = "RTX 4090", elapsedMs = 437886L, status = "passed" },
            ("CLIP-01@1", "9E46DDF684AAC39C23BE1A1ED86A37A17F63F4EC5DBBA7BCA45AD33AEF6B5135") =>
                new { runId = "e8c8c723d3974002a8ebf0f31f6289db", build = "0.11.72-dev", gpu = "RTX 4090", elapsedMs = 437090L, status = "passed" },
            _ => null
        };
        return (jobHash, JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 1, code, jobHash, cases,
            conditions, reference }, Json), reference != null);
    }

    internal static async Task<byte[]> EnvironmentAsync()
    {
        object? gpu = null;
        var path = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (File.Exists(path))
        {
            try
            {
                var info = new ProcessStartInfo(path, "--query-gpu=name,driver_version,memory.total,memory.free --format=csv,noheader,nounits")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using var process = OwnedProcessRegistry.Shared.Start(info, "Stand inventory");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                try
                {
                    var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
                    var errors = process.StandardError.ReadToEndAsync(timeout.Token);
                    await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                    var lines = (await output).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    await errors;
                    var devices = new List<object>();
                    foreach (var line in lines)
                    {
                        var f = line.Split(',', StringSplitOptions.TrimEntries);
                        if (f.Length == 4 && int.TryParse(f[2], out var total) && int.TryParse(f[3], out var free))
                            devices.Add(new { name = f[0], driver = f[1], vramMiB = total, freeMiB = free });
                    }
                    if (devices.Count > 0) gpu = devices;
                }
                catch (OperationCanceledException) { if (!process.HasExited) process.Kill(true); }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        var cpu = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string;
        return JsonSerializer.SerializeToUtf8Bytes(new { app = ApplicationBuildVersion.Value, runner = 1, engineSet = EngineSetSelection.ActiveId,
            os = Environment.OSVersion.Version.ToString(), cpu = cpu?.Trim(), logicalProcessors = Environment.ProcessorCount,
            ramBytes = new Microsoft.VisualBasic.Devices.ComputerInfo().TotalPhysicalMemory,
            gpu, gpuMissingReason = gpu == null ? "inventory-unavailable" : null, components = "events.jsonl" }, Json);
    }
}
