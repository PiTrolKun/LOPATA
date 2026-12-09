using System.Diagnostics;
using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.SongClip;

namespace AIHub.Services.VideoUpscale;

internal sealed class UpscaleDeno(string vfx, IReadOnlyDictionary<string, ManagedPythonSelection> devices) : IAsyncDisposable
{
    private ResidentPythonWorker? _resident;
    private UpscaleStep? _residentStep;
    private bool _singleShot;

    private static readonly HashSet<string> CudaProfiles = [
        HardwareRuntimeCatalog.PythonCudaId, HardwareRuntimeCatalog.PythonCuda128Id
    ];

    internal static bool SupportsSize(int width, int height) =>
        Math.Max(width, height) <= 3840 && Math.Min(width, height) >= (Math.Max(width, height) > 1920 ? 576 : 288);

    internal static async Task<UpscaleDeno> PrepareAsync(UpscaleStep[] steps, IReadOnlyList<ManagedModelArtifactCard> cards,
        IProgress<UpscaleProgress> progress, CancellationToken token)
    {
        var adapter = H3MontageBinding.AdapterFiles(deno: true);
        await RuntimeFileAudit.VerifyAsync("SongClip.Deno.Adapter", Path.Combine(AppContext.BaseDirectory, "Tools"),
            ApplicationBuildVersion.Value, adapter, token);
        var vfx = cards.Single(card => card.ModelArtifactId == SongClipDenoComponents.VfxId);
        var devices = new Dictionary<string, ManagedPythonSelection>();
        foreach (var policy in steps.Where(s => s.Engine == UpscaleEngine.Deno).Select(s => s.Get("device", "auto")).Distinct())
        {
            try
            {
                devices[policy] = await ManagedPythonRuntime.ResolveAsync(policy == "auto" ? "cuda" : policy, token, CudaProfiles,
                    line => progress.Report(new(0, line)), requireReliableGpuProbe: true);
            }
            catch (PythonHardwareProbeException error)
            {
                throw new IOException("VideoUpscale.DenoGpuRequired", error);
            }
        }
        return new(SongClipDenoComponents.PackageDirectory(vfx), devices);
    }

    internal static bool MatchesAdjacent(UpscaleStep step, UpscaleStep? next) =>
        next?.Engine == UpscaleEngine.Deno && step.Engine == next.Engine
        && step.Width == next.Width && step.Height == next.Height
        && step.Get("device", "auto") == next.Get("device", "auto");

    internal async Task RunAsync(UpscaleStep step, string input, string output, string rate, long frames,
        Action<string> log, CancellationToken token, UpscaleStep? next = null)
    {
        if (_residentStep is not null && !MatchesAdjacent(_residentStep, step)) await DisposeAsync();
        var keepAfter = MatchesAdjacent(step, next);
        var factor = Math.Max(step.Width, step.Height) > 1920 ? 2 : 1;
        var width = step.Width / (2 * factor) * 2;
        var height = step.Height / (2 * factor) * 2;
        var work = output + ".deno";
        var normalized = RuntimeFileAudit.Contained(work, "source.mkv");
        var nativeOutput = RuntimeFileAudit.Contained(work, "deno-finished.mkv");
        var device = devices[step.Get("device", "auto")];
        Lopata.Updates.SafeUpdatePath.RejectLinks(work);
        Directory.CreateDirectory(work);
        try
        {
            await UpscaleMediaTools.Filter(input, normalized, UpscaleMediaTools.ScaleFilter(width, height, step.Algorithm), token);
            SongClipStore.Atomic(RuntimeFileAudit.Contained(work, "worker-result.json"), new
            {
                output = normalized, outputSha256 = await H3MontageBinding.HashAsync(normalized, token), frames
            });
            var request = RuntimeFileAudit.Contained(work, "finish-request.json");
            SongClipStore.Atomic(request, new
            {
                job = work, outputWidth = width, outputHeight = height, preparedSource = true, lossless = true, audio = false, rate,
                deno = new { width = width * factor, height = height * factor, vfx },
                ffmpeg = Path.Combine(UpscaleFfmpeg.DirectoryPath, "ffmpeg.exe"),
                ffprobe = Path.Combine(UpscaleFfmpeg.DirectoryPath, "ffprobe.exe"),
                device = device.Device
            });
            log("VideoUpscale.DenoProcessing");
            if (!_singleShot && (_resident is not null || keepAfter))
            {
                try
                {
                    if (_resident is null)
                    {
                        var info = new ProcessStartInfo(device.Python);
                        ManagedPythonLaunch.ScriptArguments(info, [
                            Path.Combine(AppContext.BaseDirectory, "Tools", SongClipDeno.FinishWorker), "--serve"]);
                        _resident = await ResidentPythonWorker.StartAsync(info, "VideoUpscale.Deno", token, device.Device);
                        _residentStep = step;
                    }
                    var worker = _resident;
                    await worker.RunAsync(request, line => log(line.StartsWith("@motion ", StringComparison.Ordinal)
                        ? line[8..] : line), token);
                    if (!File.Exists(nativeOutput)) throw new InvalidDataException("Deno RTX did not write the fragment.");
                    OwnedProcessRegistry.Log("resident_request_complete", "VideoUpscale.Deno", worker.Pid);
                }
                catch (Exception error) when (!token.IsCancellationRequested
                    && error is IOException or InvalidDataException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    OwnedProcessRegistry.Log("resident_fallback", "VideoUpscale.Deno", detail: error.Message);
                    await DisposeAsync();
                    _singleShot = true;
                }
            }
            if (_resident is null)
                await H3MusicRunner.RunWorkerAsync(device.Python, request, work, (_, line) => log(line), token,
                    montage: true, worker: SongClipDeno.FinishWorker, action: "--finish");
            token.ThrowIfCancellationRequested();
            if ((step.Width, step.Height) == (width * factor, height * factor))
                File.Move(nativeOutput, output, true);
            else
                await UpscaleMediaTools.Filter(nativeOutput, output, UpscaleMediaTools.ScaleFilter(step.Width, step.Height), token);
        }
        catch (IOException error) when (error.Message == "SongClip.DenoGpuRequired")
        {
            throw new IOException("VideoUpscale.DenoGpuRequired", error);
        }
        finally
        {
            if (!keepAfter || token.IsCancellationRequested) await DisposeAsync();
            File.Delete(normalized);
            File.Delete(nativeOutput);
        }
    }

    public async ValueTask DisposeAsync()
    {
        var worker = _resident;
        _resident = null;
        _residentStep = null;
        if (worker is not null) await worker.DisposeAsync();
    }
}
