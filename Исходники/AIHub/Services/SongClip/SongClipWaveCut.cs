using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;
using AIHub.Services.VideoPreparation;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;

namespace AIHub.Services.SongClip;

internal sealed class SongClipWaveCut(Process worker, HttpClient http, string revision,
    SongClipFilmierOverlay? overlay = null) : IAsyncDisposable
{
    internal const string Id = SongClipWaveCutPackage.Id;
    private const string Alias = "qwen4-ninfer-ud-iq4-xs";
    private const int Capacity = 16384;
    private readonly OutputModelUse _model = overlay is not null ? SongClipFilmier.Model : new(Id, "Qwen4‑35B‑A3B WaveCut IQ4_XS + PLE",
        revision, "song-to-clip semantic planning");
    private readonly object _stopGate = new();
    private Task? _stopping;

    internal static ManagedModelArtifactCard[] Cards(string root) => SongClipWaveCutPackage.NewCards(root);

    internal bool Running
    {
        get { lock (_stopGate) return _stopping is null && !worker.HasExited; }
    }

    internal static async Task<SongClipWaveCut> OpenAsync(string root, CancellationToken token)
    {
        using var operation = ComponentAudit.CaptureOperation();
        await ComponentLicenseGate.EnsureAsync([Id, SongClipWaveCutPackage.EngineId], token);
        var package = await SongClipWaveCutPackage.ResolveAsync(root, token);
        if (package.MissingBytes != 0) throw new InvalidDataException("SongClip.WaveCutIncomplete");
        return await StartAsync(package, null, token);
    }

    internal static async Task<SongClipWaveCut> StartAsync(SongClipWaveCutPackage package,
        SongClipFilmierOverlay? overlay, CancellationToken token)
    {
        var owner = overlay is null ? Id : SongClipFilmier.Id;
        var executable = await Task.Run(() => UnpackAsync(package, token), token);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var info = new ProcessStartInfo(NativePath(executable))
        { WorkingDirectory = NativePath(Path.GetDirectoryName(executable)!), UseShellExecute = false };
        foreach (var argument in new[] { NativePath(SongClipWaveCutPackage.PathOf(package.Weights)), "--ngram-table",
            NativePath(SongClipWaveCutPackage.PathOf(package.Weights, 1)),
            "--ngram-residency", "disk", "--host", "127.0.0.1", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--model-id", Alias, "--max-context", Capacity.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--max-concurrency", "1", "--spec", "none", "--expert-residency", "host", "--kv-resident", "auto",
            "--expert-cache-mib", "6144", "--structured-output" })
            info.ArgumentList.Add(argument);
        if (overlay is not null)
            AddLoopArguments(info, overlay.FileName);
        var log = Path.Combine(OwnedProcessRegistry.LogDirectory, $"songclip-wavecut-{Guid.NewGuid():N}.log");
        Directory.CreateDirectory(OwnedProcessRegistry.LogDirectory);
        token.ThrowIfCancellationRequested();
        var process = OwnedProcessRegistry.Shared.StartConsole(info, owner, log);
        var result = new SongClipWaveCut(process, new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = Timeout.InfiniteTimeSpan }, package.Identity, overlay);
        ApplicationBackgroundOperations.RegisterModel(result, model => model.DisposeAsync().AsTask());
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            while (result.Running)
            {
                try
                {
                    using var response = await result.Client.GetAsync("health", deadline.Token);
                    if (response.IsSuccessStatusCode)
                    {
                        using var modelsResponse = await result.Client.GetAsync("v1/models", deadline.Token);
                        modelsResponse.EnsureSuccessStatusCode();
                        using var models = JsonDocument.Parse(await modelsResponse.Content.ReadAsStringAsync(deadline.Token));
                        if (models.RootElement.GetProperty("data").EnumerateArray().Any(item => item.GetProperty("id").GetString() == Alias))
                            return result;
                    }
                }
                catch (HttpRequestException) { }
                await Task.Delay(350, deadline.Token);
            }
            throw new IOException(overlay is null ? "SongClip.WaveCutStartupFailed" : SongClipFilmier.StartupFailed, new IOException(log));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            await result.DisposeAsync();
            throw new TimeoutException("VideoPrep.AiTimeout");
        }
        catch { await result.DisposeAsync(); throw; }
    }

    private HttpClient Client => http;

    internal static void AddLoopArguments(ProcessStartInfo info, string path)
    {
        info.ArgumentList.Add("--loop-adapter");
        info.ArgumentList.Add(NativePath(path));
        info.ArgumentList.Add("--loop-passes");
        info.ArgumentList.Add(SongClipFilmier.Passes);
    }

    // NInfer opens model files through CreateFileW, including on machines without longPathAware.
    internal static string NativePath(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.Length < 248 || full.StartsWith(@"\\?\", StringComparison.Ordinal)) return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    internal static string RuntimeDirectory(string directory, SongClipWaveCutPackage.Build build)
    {
        var path = RuntimeFileAudit.Contained(directory, "runtime-" + build.Revision);
        if (Path.Combine(path, build.Folder, "backends", "cuda13", "ninfer_kernels.dll").Length < 248)
            return path;
        return RuntimeFileAudit.Contained(AppDataPaths.ComponentRuntimesDirectory, "ninfer/" + build.Revision);
    }

    private static async Task<string> UnpackAsync(SongClipWaveCutPackage package, CancellationToken token)
    {
        var build = package.Runtime;
        // CreateProcessW rejects both an overlong working directory (267) and image path
        // (206) even with an extended prefix. Only the extracted runtime needs a short home.
        var installed = RuntimeDirectory(package.Engine.InstallDirectory, build);
        var folder = RuntimeFileAudit.Contained(installed, build.Folder);
        var path = RuntimeFileAudit.Contained(folder, "ninfer-serve.exe");
        var marker = RuntimeFileAudit.Contained(installed, "archive.sha256");
        if (File.Exists(marker) && File.ReadAllText(marker) == build.ArchiveHash &&
            await VerifyRuntimeAsync(folder, build, token)) return path;

        using var stream = File.OpenRead(SongClipWaveCutPackage.PathOf(package.Engine));
        if (Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token)) != build.ArchiveHash)
            throw new InvalidDataException("SongClip.WaveCutArchiveInvalid");
        stream.Position = 0;
        Directory.CreateDirectory(installed);
        ComponentAudit.Invalidate(installed);
        File.Delete(marker);
        using var archive = SevenZipArchive.Open(stream);
        using var reader = archive.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            token.ThrowIfCancellationRequested();
            if (reader.Entry.IsDirectory) continue;
            var destination = RuntimeFileAudit.Contained(installed, reader.Entry.Key ?? "");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var output = File.Create(destination);
            reader.WriteEntryTo(output);
        }
        if (!await VerifyRuntimeAsync(folder, build, token))
            throw new InvalidDataException("SongClip.WaveCutArchiveInvalid");
        File.WriteAllText(marker, build.ArchiveHash);
        return path;
    }

    internal static async Task<bool> VerifyRuntimeAsync(string folder, SongClipWaveCutPackage.Build build,
        CancellationToken token)
    {
        // Authenticate the small inventory before using any path from it. The common audit
        // checks the binaries on first use, after replacement and when full audit is enabled.
        var sums = RuntimeFileAudit.Contained(folder, "SHA256SUMS.txt");
        if (!File.Exists(sums) || new FileInfo(sums).Length > 1024 * 1024) return false;
        var bytes = await File.ReadAllBytesAsync(sums, token);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != build.InventoryHash) return false;
        var pins = new List<PinnedTreeFile>();
        var stamp = new StringBuilder(build.InventoryHash);
        using var lines = new StringReader(Encoding.UTF8.GetString(bytes));
        while (lines.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            if (line.Length <= 66) return false;
            var relative = line[66..];
            var info = new FileInfo(RuntimeFileAudit.Contained(folder, relative));
            if (!info.Exists) return false;
            stamp.Append('/').Append(info.CreationTimeUtc.Ticks).Append('/').Append(info.LastWriteTimeUtc.Ticks);
            pins.Add(new(relative, info.Length, line[..64]));
        }
        if (!pins.Any(p => p.Path == "ninfer-serve.exe" && p.Sha256 == build.ServerHash)) return false;
        try
        {
            await RuntimeFileAudit.VerifyAsync(SongClipWaveCutPackage.EngineId, folder, stamp.ToString(), pins, token);
            return true;
        }
        catch (InvalidDataException) { return false; }
        catch (FileNotFoundException) { return false; }
    }

    internal async Task<VideoStructuredAnswer> GenerateAsync(string system, string input, object schema, int maxTokens,
        CancellationToken token, Action<string>? reasoning, bool think = false)
    {
        var format = JsonSerializer.SerializeToNode(schema);
        AdaptGrammar(format);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(4));
        try
        {
            using var countResponse = await http.PostAsync("v1/responses/input_tokens",
                new StringContent(JsonSerializer.Serialize(new
                    { model = Alias, instructions = system, input, chat_template_kwargs = new { enable_thinking = think } }),
                    Encoding.UTF8, "application/json"), deadline.Token);
            var counted = await countResponse.Content.ReadAsStringAsync(deadline.Token);
            if (!countResponse.IsSuccessStatusCode)
            {
                if (counted.Contains("context_length_exceeded", StringComparison.Ordinal))
                    throw new VideoStructuredContextException(Capacity, maxTokens, Capacity);
                throw new IOException(SongClipMontageProtocol.InvalidReply);
            }
            using var countDocument = JsonDocument.Parse(counted);
            var used = countDocument.RootElement.GetProperty("input_tokens").GetInt32();
            if ((long)used + maxTokens + 256 > Capacity)
                throw new VideoStructuredContextException(used, maxTokens, Capacity);
            using var request = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions")
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    model = Alias, messages = new[] { new { role = "system", content = system }, new { role = "user", content = input } },
                    max_tokens = maxTokens, temperature = .35, top_p = .9, top_k = 40, seed = 42,
                    chat_template_kwargs = new { enable_thinking = think },
                    thinking_budget = think ? SongClipScreenwriterModel.ReasoningBudget : (int?)null,
                    stream = true, response_format = format
                }), Encoding.UTF8, "application/json")
            };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            if (!response.IsSuccessStatusCode)
            {
                var detail = await response.Content.ReadAsStringAsync(deadline.Token);
                if (detail.Contains("context", StringComparison.OrdinalIgnoreCase) && (int)response.StatusCode is 400 or 422)
                    throw new VideoStructuredContextException(used, maxTokens, Capacity);
                OwnedProcessRegistry.Log("wavecut_http_error", _model.Id, detail: response.StatusCode.ToString());
                throw new IOException(SongClipMontageProtocol.InvalidReply);
            }
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            var answer = await OpenAiSseStreamParser.ReadAsync(stream, null, deadline.Token,
                () => deadline.CancelAfter(TimeSpan.FromMinutes(2)), retainInterruptedContent: true, reasoningReceived: reasoning);
            if (answer.ToolCalls.Count != 0 || string.IsNullOrWhiteSpace(answer.Content)
                || answer.FinishReason is not ("stop" or "length" or "interrupted"))
                throw new InvalidDataException(SongClipMontageProtocol.InvalidReply);
            return new(answer.Content, _model, answer.FinishReason != "stop");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new TimeoutException("VideoPrep.AiTimeout"); }
    }

    private static void AdaptGrammar(JsonNode? node)
    {
        if (node is JsonArray array)
            foreach (var item in array) AdaptGrammar(item);
        if (node is not JsonObject obj) return;
        if (obj.ContainsKey("enum")) { obj.Remove("minLength"); obj.Remove("maxLength"); }
        foreach (var property in obj) AdaptGrammar(property.Value);
    }

    public ValueTask DisposeAsync()
    {
        lock (_stopGate) return new(_stopping ??= StopAsync());
    }

    private async Task StopAsync()
    {
        await OwnedProcessRegistry.Shared.StopAndWaitAsync(worker.Id);
        await worker.WaitForExitAsync();
        http.Dispose();
        worker.Dispose();
        overlay?.Dispose();
    }
}
