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

internal sealed class SongClipWaveCut(Process worker, HttpClient http) : IAsyncDisposable
{
    internal const string Id = "songclip-qwen4-wavecut";
    private const string EngineRevision = "758baa4a944d";
    private const string EngineRelease = "2026-12-08.1";
    private const string EngineArchive = "ninfer-windows-x64-cuda13.4-sm75-80-86-89-120a-" + EngineRevision + ".7z.001";
    private const string EngineSha = "5e47750bd7cce3b02632b95b560ce3b457c14002175f3d215147e5b75ccdd872";
    private const string ExecutableSha = "150e5292dcb5c9d11f0936cbda2ae021ef6177f165cc8552f2772259bddcaa1f";
    private const string MainFile = "Qwen4-35B-A3B-UD-IQ4_XS-ninfer-v3.ninfer";
    private const string PleFile = "Qwen4-35B-A3B-ngram-table-IQ4_NL-ninfer-v3.ninfer";
    private const string ModelRevision = "c305be005f039fcd1bff7cac9021576d4dc73551";
    private const string PleRevision = "92204f96be61cf515011bebe002f70685f4e0f5c";
    private const string Alias = "qwen4-ninfer-ud-iq4-xs";
    private const int Capacity = 16384;
    private const string Releases = "https://github.com/iamwavecut/ninfer-all/releases";
    private static readonly OutputModelUse Model = new(Id, "Qwen4‑35B‑A3B WaveCut IQ4_XS + PLE",
        ModelRevision + "/" + PleRevision + "/" + EngineRevision, "song-to-clip semantic planning");
    private readonly object _stopGate = new();
    private Task? _stopping;

    private static string InstallDirectory(string root) => Path.Combine(root, "SongClip", "Qwen4-WaveCut");
    private static string EngineDirectory(string root) => Path.Combine(InstallDirectory(root), "engine-package");

    internal static ManagedModelArtifactCard[] Cards(string root)
    {
        const string modelRepo = "WaveCut/Qwen4-35B-A3B-UD-IQ4_XS-NInfer-v3";
        const string pleRepo = "WaveCut/Qwen4-35B-A3B-ngram-table-NInfer-v3";
        var folder = InstallDirectory(root);
        return
        [
            Card(Id, "Qwen4‑35B‑A3B WaveCut", "Hugging Face", modelRepo, ModelRevision,
                "https://huggingface.co/" + modelRepo, folder, root,
                File(MainFile, $"https://huggingface.co/{modelRepo}/resolve/{ModelRevision}/{MainFile}",
                    21638727424, "459e95f6b2699530268a5c631b23ed636c5d1dfffd725198303f581694ac9edd"),
                File(PleFile, $"https://huggingface.co/{pleRepo}/resolve/{PleRevision}/{PleFile}",
                    11520262144, "3e80ff27db61a06ada8e8357b68be81318159396b86e38254c9fa235d56c7c24")),
            Card(Id + "-engine", "NInfer · Windows CUDA", "GitHub", "iamwavecut/ninfer-all", EngineRevision,
                $"{Releases}/tag/{EngineRelease}", EngineDirectory(root), root,
                File(EngineArchive, $"{Releases}/download/{EngineRelease}/{EngineArchive}", 780327683, EngineSha))
        ];
    }

    private static ManagedModelArtifactCard Card(string id, string name, string provider, string repo, string revision,
        string source, string folder, string root, params ManagedModelArtifactFile[] files) => new()
    {
        ModelArtifactId = id, Family = name, DisplayName = name, Role = ManagedModelRoles.Tool,
        Provider = provider, RepositoryId = repo, Revision = revision, SourcePage = source,
        License = "Apache-2.0", Format = "NInfer", RuntimeBackend = "NInfer / CUDA",
        InstallDirectory = folder, ModelsRoot = root, IsManaged = true, CanRemoveFiles = true,
        Origin = ManagedModelOrigins.PredefinedScenario, Files = [.. files]
    };

    private static ManagedModelArtifactFile File(string path, string url, long size, string sha) => new()
    { RelativePath = path, SourceUrl = url, SizeBytes = size, Sha256 = sha, Purpose = "screenwriter" };

    internal bool Running
    {
        get { lock (_stopGate) return _stopping is null && !worker.HasExited; }
    }

    internal static async Task<SongClipWaveCut> OpenAsync(string root, CancellationToken token)
    {
        var folder = InstallDirectory(root);
        var executable = await Task.Run(() => Unpack(EngineDirectory(root), token), token);
        await RuntimeFileAudit.VerifyAsync(Id, folder, ModelRevision + "/" + PleRevision,
            Cards(root)[0].Files.Select(file => new PinnedTreeFile(file.RelativePath, file.SizeBytes, file.Sha256)).ToArray(), token);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var info = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        foreach (var argument in new[] { Path.Combine(folder, MainFile), "--ngram-table", Path.Combine(folder, PleFile),
            "--ngram-residency", "disk", "--host", "127.0.0.1", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--model-id", Alias, "--max-context", Capacity.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--max-concurrency", "1", "--spec", "none", "--expert-residency", "host", "--kv-resident", "auto",
            "--expert-cache-mib", "6144", "--structured-output" })
            info.ArgumentList.Add(argument);
        var log = Path.Combine(OwnedProcessRegistry.LogDirectory, $"songclip-wavecut-{Guid.NewGuid():N}.log");
        Directory.CreateDirectory(OwnedProcessRegistry.LogDirectory);
        var process = OwnedProcessRegistry.Shared.StartConsole(info, Id, log);
        var result = new SongClipWaveCut(process, new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = Timeout.InfiniteTimeSpan });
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
            throw new IOException("SongClip.WaveCutStartupFailed", new IOException(log));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            await result.DisposeAsync();
            throw new TimeoutException("VideoPrep.AiTimeout");
        }
        catch { await result.DisposeAsync(); throw; }
    }

    private HttpClient Client => http;

    private static string Unpack(string folder, CancellationToken token)
    {
        var installed = Path.Combine(folder, "runtime-" + EngineRevision);
        var engineFolder = EngineArchive[..^7];
        var path = Path.Combine(installed, engineFolder, "ninfer-serve.exe");
        var marker = Path.Combine(installed, "archive.sha256");
        if (System.IO.File.Exists(path) && System.IO.File.Exists(marker) && System.IO.File.ReadAllText(marker) == EngineSha
            && HasHash(path, ExecutableSha))
            return path;
        if (System.IO.File.Exists(marker)) System.IO.File.Delete(marker);
        using var stream = System.IO.File.OpenRead(Path.Combine(folder, EngineArchive));
        if (!Convert.ToHexStringLower(SHA256.HashData(stream)).Equals(EngineSha, StringComparison.Ordinal))
            throw new InvalidDataException("SongClip.WaveCutArchiveInvalid");
        stream.Position = 0;
        Directory.CreateDirectory(installed);
        // A canceled extraction has no marker and is safely overwritten on retry.
        using var archive = SevenZipArchive.Open(stream);
        using var reader = archive.ExtractAllEntries();
        while (reader.MoveToNextEntry())
        {
            token.ThrowIfCancellationRequested();
            if (reader.Entry.IsDirectory) continue;
            var destination = RuntimeFileAudit.Contained(installed, reader.Entry.Key ?? "");
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var output = System.IO.File.Create(destination);
            reader.WriteEntryTo(output);
        }
        if (!HasHash(path, ExecutableSha))
            throw new FileNotFoundException("SongClip.WaveCutArchiveInvalid");
        System.IO.File.WriteAllText(marker, EngineSha);
        return path;

        static bool HasHash(string file, string sha)
        {
            if (!System.IO.File.Exists(file)) return false;
            using var input = System.IO.File.OpenRead(file);
            return Convert.ToHexStringLower(SHA256.HashData(input)) == sha;
        }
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
                OwnedProcessRegistry.Log("wavecut_http_error", Id, detail: response.StatusCode.ToString());
                throw new IOException(SongClipMontageProtocol.InvalidReply);
            }
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            var answer = await OpenAiSseStreamParser.ReadAsync(stream, null, deadline.Token,
                () => deadline.CancelAfter(TimeSpan.FromMinutes(2)), retainInterruptedContent: true, reasoningReceived: reasoning);
            if (answer.ToolCalls.Count != 0 || string.IsNullOrWhiteSpace(answer.Content)
                || answer.FinishReason is not ("stop" or "length" or "interrupted"))
                throw new InvalidDataException(SongClipMontageProtocol.InvalidReply);
            return new(answer.Content, Model, answer.FinishReason != "stop");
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
    }
}
