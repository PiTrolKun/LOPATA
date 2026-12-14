using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services.MusicLora;
using Lopata.Network;
using Lopata.Updates;

namespace AIHub.Services;

/// <summary>One isolated Ruach synthesis job on the pinned backend selected by FTW.</summary>
internal static class MusicFtwLoraServer
{
    internal sealed record Rendered(string Audio, string Receipt, long? ScoreSeed);

    internal static async Task<JsonArray> StageAsync(string modelsRoot, string variation, string adapters,
        IReadOnlyList<MusicLoraUse> uses, CancellationToken token)
    {
        MusicLoraCatalog.Validate(uses, variation);
        Directory.CreateDirectory(adapters);
        var selected = new JsonArray();
        for (var index = 0; index < uses.Count; index++)
        {
            var use = uses[index];
            var path = await MusicLocalLoraCatalog.VerifiedPathAsync(modelsRoot, use, variation, token);
            var slot = "a" + (index + 1).ToString(CultureInfo.InvariantCulture);
            var directory = Path.Combine(adapters, slot);
            Directory.CreateDirectory(directory);
            const string filename = "adapter.safetensors";
            await using var source = File.OpenRead(path);
            await using var destination = new FileStream(Path.Combine(directory, filename), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 64 * 1024, true);
            await source.CopyToAsync(destination, token);
            selected.Add(new JsonObject { ["id"] = slot + "/" + filename, ["ar"] = 0, ["nar"] = use.Strength });
        }
        return selected;
    }

    internal static async Task<Rendered> RenderAsync(string stage, string model, string decoder, string backend,
        string device, JsonObject request, bool forceSeparation, Action<string> log, CancellationToken token)
    {
        var outputs = Path.Combine(stage, "takes");
        Directory.CreateDirectory(outputs);
        var port = EphemeralPort();
        var info = MusicFtwWorker.CreateStartInfo(stage, "yue-server.exe");
        foreach (var argument in new[] { "--model", model, "--vae", decoder, "--device", device,
            "--loras", Path.Combine(stage, "loras"), "--outputs", outputs, "--host", IPAddress.Loopback.ToString(),
            "--port", port.ToString(CultureInfo.InvariantCulture), "--max-seq",
            MusicTextBudget.ContextSize.ToString(CultureInfo.InvariantCulture), "--vae-halo", "60" })
            info.ArgumentList.Add(argument);

        using var http = new HttpClient(NetworkHttp.CreateHandler(new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false
        }))
        {
            BaseAddress = new UriBuilder("http", IPAddress.Loopback.ToString(), port).Uri,
            Timeout = TimeSpan.FromSeconds(20),
            MaxResponseContentBufferSize = 1024 * 1024
        };
        using var process = await ApplicationInspector.StartWorkerAsync(info, "Music.FTW", token, backend, device);
        var diagnostics = new ConcurrentQueue<string>();
        var appliedIds = new HashSet<string>(StringComparer.Ordinal);
        var merged = false;
        var bindingLine = "[Server] Listening on " + http.BaseAddress!.GetLeftPart(UriPartial.Authority);
        var boundByWorker = 0;
        var lostSeparation = 0;
        long? scoreSeed = null;
        var stdout = DrainAsync(process.StandardOutput, false);
        var stderr = DrainAsync(process.StandardError, true);
        try
        {
            string take;
            long? responseScoreSeed = null;
            try
            {
                var startup = Stopwatch.StartNew();
                while (true)
                {
                    CheckWorker();
                    if (Volatile.Read(ref boundByWorker) != 0)
                    {
                        try
                        {
                            using var health = await http.GetAsync("health", token);
                            if (health.IsSuccessStatusCode) break;
                        }
                        catch (HttpRequestException) { }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                    }
                    if (startup.Elapsed > TimeSpan.FromMinutes(3))
                        throw new TimeoutException("Music.Lora.Local.ServerFailed");
                    await Task.Delay(250, token);
                }

                using var body = new StringContent(request.ToJsonString(), Encoding.UTF8, "application/json");
                using var submitted = await http.PostAsync("synth", body, token);
                using var initial = await ReadAsync(submitted, token);
                var job = SafeId(initial.RootElement, "id");
                while (true)
                {
                    CheckWorker();
                    using var response = await http.GetAsync("job?id=" + job, token);
                    using var state = await ReadAsync(response, token);
                    var root = state.RootElement;
                    var status = root.TryGetProperty("status", out var value) && value.ValueKind == JsonValueKind.String
                        ? value.GetString() : null;
                    if (status == "done")
                    {
                        if (!root.TryGetProperty("takes", out var takes) || takes.ValueKind != JsonValueKind.Array ||
                            takes.GetArrayLength() != 1) throw Failure();
                        take = SafeId(takes[0]);
                        if (root.TryGetProperty("abc_seed", out var seed) && seed.ValueKind == JsonValueKind.Number &&
                            seed.TryGetInt64(out var number) && number >= 0) responseScoreSeed = number;
                        break;
                    }
                    if (status is not ("queued" or "running")) throw Failure();
                    await Task.Delay(400, token);
                }
            }
            finally
            {
                if (!process.HasExited)
                    try { process.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync(CancellationToken.None);
                await Task.WhenAll(stdout, stderr);
            }

            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref lostSeparation) != 0)
                throw new InvalidOperationException("Music.Ftw.SeparationDoesNotFit");
            if (!merged || !request["loras"]!.AsArray().All(adapter => appliedIds.Contains(adapter!["id"]!.GetValue<string>())))
                throw new InvalidDataException("Music.Lora.Local.NotApplied");
            var directory = Path.Combine(outputs, take);
            var audio = Path.Combine(directory, "audio.wav");
            var receipt = Path.Combine(directory, "request.json");
            var meta = Path.Combine(directory, "meta.json");
            foreach (var path in new[] { audio, receipt, meta }) SafeUpdatePath.RejectLinks(path);
            if (!File.Exists(meta) || !File.Exists(audio) || !File.Exists(receipt) ||
                new FileInfo(receipt).Length is <= 0 or > 1_048_576) throw Failure();
            ApplicationInspector.WorkerFinished(process);
            return new(audio, receipt, scoreSeed ?? responseScoreSeed);
        }
        catch (Exception ex)
        {
            await ApplicationInspector.WorkerFailedAsync(process, ex, token, string.Join(Environment.NewLine, diagnostics));
            throw;
        }

        void CheckWorker()
        {
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref lostSeparation) != 0)
                throw new InvalidOperationException("Music.Ftw.SeparationDoesNotFit");
            if (process.HasExited) throw Failure();
        }

        async Task DrainAsync(StreamReader stream, bool isError)
        {
            var inRequest = false;
            while (await stream.ReadLineAsync() is { } line)
            {
                if (line.StartsWith("[Server] Job ", StringComparison.Ordinal) && line.EndsWith('{'))
                {
                    inRequest = true;
                    continue;
                }
                if (inRequest)
                {
                    if (line == "}") inRequest = false;
                    continue;
                }
                log(line);
                if (line.TrimEnd('/') == bindingLine) Interlocked.Exchange(ref boundByWorker, 1);
                if (!isError) continue;
                diagnostics.Enqueue(line[..Math.Min(line.Length, 4096)]);
                if (diagnostics.Count > 12) diagnostics.TryDequeue(out _);
                const string prefix = "[LoRA] ";
                var scales = line.IndexOf(": music ", StringComparison.Ordinal);
                if (scales > prefix.Length && line.StartsWith(prefix, StringComparison.Ordinal))
                    appliedIds.Add(line[prefix.Length..scales]);
                if (line.StartsWith("[LoRA] Merged while loading", StringComparison.Ordinal)) merged = true;
                scoreSeed = MusicFtwWorker.ParseSeed(line, "[Pipeline] the score of song 0 came whole on score seed ")
                    ?? MusicFtwWorker.ParseSeed(line, "[Pipeline] The score drawn on seed ") ?? scoreSeed;
                if (forceSeparation && line.StartsWith("[LM-KV] The lyrics sung at the guidance", StringComparison.Ordinal))
                    Interlocked.Exchange(ref lostSeparation, 1);
            }
        }
    }

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (!response.IsSuccessStatusCode) throw Failure();
        var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
        if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
        document.Dispose();
        throw Failure();
    }

    private static string SafeId(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value) ? SafeId(value) : throw Failure();

    private static string SafeId(JsonElement value)
    {
        var id = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (id is null || id.Length is < 1 or > 128 ||
            id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))) throw Failure();
        return id;
    }

    private static int EphemeralPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }

    private static InvalidDataException Failure() => new("Music.Lora.Local.ServerFailed");
}
