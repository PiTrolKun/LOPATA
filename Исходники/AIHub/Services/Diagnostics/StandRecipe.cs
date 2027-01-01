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
