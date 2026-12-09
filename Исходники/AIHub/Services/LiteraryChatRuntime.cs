using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;

namespace AIHub.Services;

/// <summary>One text-only model and one slot; each logical role rebuilds its own messages.</summary>
public sealed partial class LiteraryChatRuntime : IDisposable, ILiteraryStudioRequests
{
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _queueLock = new();
    private CancellationTokenSource _queueCancellation = new();
    private CancellationTokenSource QueueRequest(CancellationToken token)
    {
        lock(_queueLock)
        {
            ObjectDisposedException.ThrowIf(_disposed,this);
            return CancellationTokenSource.CreateLinkedTokenSource(token,_queueCancellation.Token);
        }
    }
    private Process? _process;
    private int _port, _busy;
    private volatile bool _disposed;
    private volatile bool _suppressBackendLog;
    private bool _privateSlot;
    public bool IsFreeChatBusy { get; private set; }
    private CancellationTokenSource? _active;
    private readonly object _logGate = new();
    private readonly string _logPath;
    private LiteraryProjectLayout? _layout;
    private readonly string? _preparationRoot;
    private LiteraryRequestDiagnostics? _diagnostics;
    private readonly Dictionary<LiteraryChatProfile, string> _anchors = [];
    public void ResetAnchor(LiteraryChatProfile role) => _anchors.Remove(role);
    public bool IsBusy => Volatile.Read(ref _busy) != 0;
    public event Action? BusyChanged;
    private readonly bool _forceCpu;
    public LiteraryChatRuntime(string? projectDirectory = null, bool preparing = false) : this(projectDirectory, preparing, false) { }
    internal LiteraryChatRuntime(string? projectDirectory, bool preparing, bool forceCpu)
    {
        _http = new HttpClient(new LiteraryModelHistory.Requests(() => _layout?.Root ?? _preparationRoot)) { Timeout = Timeout.InfiniteTimeSpan };
        _forceCpu = forceCpu;
        ApplicationBackgroundOperations.RegisterModel(this, async runtime =>
        { runtime.Stop(); await runtime.AwaitProcessRetirementAsync(CancellationToken.None); });
        _preparationRoot = preparing ? projectDirectory ?? throw new ArgumentNullException(nameof(projectDirectory)) : null;
        _layout = projectDirectory is null || preparing ? null : new LiteraryProjectLayout(projectDirectory);
        var folder = _layout?.EnsureFolder("Diagnostics/LiteraryShared") ?? Path.Combine(_preparationRoot ?? AppDataPaths.BaseDirectory, "Diagnostics", "LiteraryShared");
        if (_preparationRoot is not null) ValidatePreparation();
        Directory.CreateDirectory(folder);
        _logPath = Path.Combine(folder, DateTime.UtcNow.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N") + ".log");
    }
    private void ValidatePreparation()
    {
        if (_preparationRoot is null) return;
        LiteraryProjectLayout.CheckTreePath(_preparationRoot);
        if (!Directory.Exists(_preparationRoot) || (!File.Exists(Path.Combine(_preparationRoot, ".creation")) && !File.Exists(Path.Combine(_preparationRoot, "project.json"))))
            throw new IOException("Project preparation is no longer available.");
    }
    public void CompletePreparation(string root)
    {
        if (IsBusy || !string.Equals(Path.GetFullPath(root), _preparationRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException();
        _layout = new LiteraryProjectLayout(root);
    }
    public static string[] Arguments(string model, int port, int fitMarginMiB = 1024, int gpuLayers = 99,
        string deviceId = "none", int contextCapacity = 0) =>
    ["-m", model, "--host", IPAddress.Loopback.ToString(), "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
        "-c", contextCapacity.ToString(System.Globalization.CultureInfo.InvariantCulture), "-np", LiteraryModelPolicy.SlotCount.ToString(),
        "-ngl", gpuLayers.ToString(System.Globalization.CultureInfo.InvariantCulture), "--device", deviceId, "--fit", deviceId == "none" ? "off" : "on", "--fit-target", fitMarginMiB.ToString(), "--fit-ctx", "1024", "--cache-ram", "0", "--no-context-shift",
        "--offline", "--jinja", "--slots", "--reasoning-format", "deepseek", "-fa", "auto", "-n", "-1",
        "-t", Math.Clamp(Environment.ProcessorCount / 2, 1, 8).ToString(), "-tb", Math.Clamp(Environment.ProcessorCount / 2, 1, 8).ToString()];
    private Uri Server => new($"http://{IPAddress.Loopback}:{_port}/");
    internal Uri Endpoint => Server;

    public async Task<string> SendAsync(LiteraryChatProfile role, IReadOnlyList<ImageAnalysisHiddenMessage> history,
        string draft, LiteraryProject project, IProgress<ModelStreamChunk>? progress, CancellationToken token,
        Func<Task>? onRecovery = null, LiteraryEditorSnapshot? editor = null, Action<string>? activity = null)
    {
        using var queued = QueueRequest(token);
        await _gate.WaitAsync(queued.Token);
        BeginBudgetOperation();
        using var active = CancellationTokenSource.CreateLinkedTokenSource(queued.Token);
        _active = active;
        Interlocked.Exchange(ref _busy, 1); BusyChanged?.Invoke();
        using var diagnostics = new LiteraryRequestDiagnostics("Literary" + role, Log, _layout?.EnsureFolder("Diagnostics/LiteraryDetailed"));
        _diagnostics = diagnostics;
        var requested = false;
        try
        {
            var ct = active.Token;
            _layout?.EnsurePresent();
            if (editor is not null && (editor.ProjectId != project.Id || editor.Text != draft))
                throw new InvalidDataException("Editor snapshot does not match the request.");
            LiteraryPlotAnchor? anchor = null;
            try { if (_layout is not null) anchor = new LiteraryPlotAnchorStore(_layout, role).Load(); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            { throw new LiteraryPlotAnchorException(ex); }
            diagnostics.Write("plot_anchor", new { role, anchor?.Revision, anchor?.UpdatedAt, characters = anchor?.Text.Length ?? 0 });
            var messages = LiteraryModelPolicy.Messages(role, history, draft, project, includeDraft: editor is null, plotAnchor: anchor?.Context ?? "");
            diagnostics.Write("input", messages);
            await PrepareAsync(ct).ConfigureAwait(false);
            diagnostics.Write("process_ready", new { pid = _process!.Id, role, slot = LiteraryModelPolicy.Slot(role), arguments = _process.StartInfo.ArgumentList.ToArray() });
            diagnostics.Watch(_process);
            if (history.Count > 2 && NeedsAutomaticCompaction(await MemoryInputTokensAsync(messages, ct)))
            {
                var prefix = history.Take(history.Count - 2).TakeWhile(message => message.Role is "user" or "assistant").ToArray();
                var older = prefix.Select((message, index) => new StudioContextItem($"turn/{index}", message.Role, message.Content)).ToArray();
                if (await CompactOlderContextAsync(older, role, ct) is { } summary)
                    messages = LiteraryModelPolicy.Messages(role,
                        [new() { Role = "assistant", Content = "Автоматическая выжимка предыдущей беседы, сверяй её с последними указаниями автора.\n" + summary },
                            .. history.Skip(prefix.Length)],
                        draft, project, includeDraft: editor is null, plotAnchor: anchor?.Context ?? "");
            }
            var draftTokens = await TokenCountAsync(draft, false, ct);
            LiteraryReadingSession? reading = null;
            if (editor is not null)
            {
                diagnostics.Write("editor_anchor", new { role, revision = editor.Revision,
                    changed = !_anchors.TryGetValue(role, out var old) || old != editor.Revision,
                    fullTextIncluded = true, editor.ActiveId, editor.Unsaved });
                _anchors[role] = editor.Revision;
                activity?.Invoke("Literary.Context.Checking");
                var jelly = _layout is null ? null : await Task.Run(() => new LiteraryJellyContext(_layout, editor,
                    history.LastOrDefault()?.Content + " " + draft, (kind, data) => diagnostics.Write(kind, data)), ct);
                reading = new LiteraryReadingSession(new LiteraryProjectReader(editor), FitsAsync, (kind, data) =>
                {
                    diagnostics.Write(kind, data);
                    if (kind == "read_plan") Log("Read action: " + JsonSerializer.Serialize(data));
                    else if (kind == "source_evicted") Log("Source block evicted for context budget.");
                }, role, _layout is null ? null : new LiteraryRagReader(editor), anchor?.Context ?? "", jelly);
                messages = await reading.PrepareAsync(messages, (input, _) => InferAsync(input, true, reading.StepResponseFormat()), activity, ct,
                    (input, _) => InferAsync(input, true, LiteraryReadRouting.ResponseFormat(editor)));
            }
            if (!await FitsAsync(messages, ct)) throw new ImageAnalysisContextExhaustedException("Mandatory context exceeds the role budget.");
            activity?.Invoke("Literary.Writer.Working");
            var answer = await InferAsync(messages, false);
            if (reading?.Limited == true) activity?.Invoke("Literary.Context.Limited");
            return answer;

            async Task<bool> FitsAsync(IReadOnlyList<ImageAnalysisHiddenMessage> input, CancellationToken cancellation)
            {
                using var applied = await PostJsonAsync("apply-template", new { messages = input.Select(m => new { role = m.Role, content = m.Content }), add_generation_prompt = true }, cancellation);
                var promptTokens = await TokenCountAsync(applied.RootElement.GetProperty("prompt").GetString()!, true, cancellation);
                try { await AvailableReplyAsync(promptTokens, cancellation); return true; }
                catch (ImageAnalysisContextExhaustedException) { return false; }
            }

            Task<string> InferAsync(IReadOnlyList<ImageAnalysisHiddenMessage> input, bool planning, JsonObject? format = null) => LiteraryLoopRecovery.RunAsync(async recovery =>
            {
                ct.ThrowIfCancellationRequested();
                // AwaitIdle can retire a server that did not acknowledge cancellation.
                await PrepareAsync(ct).ConfigureAwait(false);
                var body = LiteraryModelPolicy.Request(role, input, recovery);
                if (planning)
                {
                    var json = JsonNode.Parse(body)!.AsObject();
                    json["temperature"] = 0;
                    json["chat_template_kwargs"] = JsonSerializer.SerializeToNode(LiteraryModelPolicy.Thinking(false));
                    json["response_format"] = format ?? LiteraryReadingSession.ResponseFormat(); body = json.ToJsonString();
                }
                var requestBody = JsonNode.Parse(body)!.AsObject();
                using var applied = await PostJsonAsync("apply-template", new { messages = input.Select(m => new { role = m.Role, content = m.Content }),
                    add_generation_prompt = true, chat_template_kwargs = LiteraryModelPolicy.Thinking(!planning) }, ct);
                var inputTokens = await TokenCountAsync(applied.RootElement.GetProperty("prompt").GetString()!, true, ct);
                requestBody["max_tokens"] = await AvailableReplyAsync(inputTokens, ct);
                body = requestBody.ToJsonString();
                diagnostics.Write("attempt", new { attempt = recovery ? 2 : 1, recovery, planning });
                diagnostics.Write("request", new { endpoint = Server, json = body });
                using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Server, "v1/chat/completions"))
                { Content = new StringContent(body, Encoding.UTF8, "application/json") };
                requested = true;
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                diagnostics.Write("http", new { status = (int)response.StatusCode, headers = response.Headers.ToString() });
                if (!response.IsSuccessStatusCode) diagnostics.Write("http_error_body", await response.Content.ReadAsStringAsync(ct));
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                var result = await LiteraryLoopStream.ReadAsync(stream, new DiagnosticProgress(planning ? null : progress, diagnostics),
                    line => diagnostics.Write("sse", line), ct).ConfigureAwait(false);
                diagnostics.Write("attempt_complete", new { recovery });
                diagnostics.Write("result", result);
                return planning ? LiteraryStructuredReply.Json(result) : result;
            }, async evidence =>
            {
                Log("Loop detected; one clean retry: " + evidence);
                diagnostics.Write("loop_recovery", evidence);
                // The failed attempt's using scopes have disposed the HTTP response before this callback.
                await AwaitIdleAsync().ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (!planning && onRecovery is not null) await onRecovery().ConfigureAwait(false);
            }, ct);
        }
        catch (Exception ex)
        {
            if (ex is LiteraryLoopException loop) { diagnostics.Write("loop_stopped", loop.Evidence); Log("Loop stopped: " + loop.Evidence); }
            diagnostics.Write("failure", new { exception = ex.ToString(), userCancelled = token.IsCancellationRequested });
            Log("request failed: " + ex.GetType().Name + ": " + ex.Message);
            throw;
        }
        finally
        {
            // Disposing the streaming response cancels generation; preserve the other slot.
            try { if (requested) await AwaitIdleAsync().ConfigureAwait(false); }
            finally
            {
                _diagnostics = null; _active = null;
                Interlocked.Exchange(ref _busy, 0); _gate.Release(); BusyChanged?.Invoke();
            }
        }
    }
    private async Task<JsonDocument> PostJsonAsync(string path, object body, CancellationToken token)
    {
        using var response = await _http.PostAsync(new Uri(Server, path), new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"), token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) _diagnostics?.Write("preflight_error", new { path, status = (int)response.StatusCode, body = await response.Content.ReadAsStringAsync(token) });
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
    }
    private async Task<int> TokenCountAsync(string content, bool addSpecial, CancellationToken token)
    {
        using var result = await PostJsonAsync("tokenize", new { content, add_special = addSpecial }, token);
        return result.RootElement.GetProperty("tokens").GetArrayLength();
    }
    private async Task AwaitIdleAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            while (_process is { HasExited: false })
            {
                using var response = await _http.GetAsync(new Uri(Server, "slots"), timeout.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
                if (json.RootElement.EnumerateArray().All(s => !s.GetProperty("is_processing").GetBoolean())) return;
                await Task.Delay(100, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException or JsonException)
        { Log("Could not confirm idle; restarting on next request: " + ex.Message); StopProcess(); }
    }
    internal async Task PrepareAsync(CancellationToken token, bool forceCpu = false)
    {
        using var auditOperation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(Log);
        forceCpu |= _forceCpu;
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_process is { HasExited: false } && _loadedUsesRamReserve != _runtimeOptions.UseRamReserve) StopProcess();
        await AwaitProcessRetirementAsync(token).ConfigureAwait(false);
        if (_process is { HasExited: false }) await CheckLoadedMemoryAsync(token).ConfigureAwait(false);
        if (_process is { HasExited: false }) return;
        StopProcess();
        await AwaitProcessRetirementAsync(token).ConfigureAwait(false);
        var trace = new LiteraryStartupDiagnostics(Log, (kind, data) => _diagnostics?.Write(kind, data));
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
        Process? process = null;
        var gpuAllocationFailed = 0;
        var outputEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errorEnded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            trace.EnvironmentInfo();
            trace.Stage("license_check");
            await ComponentLicenseGate.EnsureAsync(ManagedModelCatalog.OmniGammaArtifactId, token).ConfigureAwait(false);
            trace.Stage("model_resolution");
            var model = await LiteraryModelLocation.ResolveAsync(token).ConfigureAwait(false);
            var modelInfo = new FileInfo(model);
            trace.Record("model", new { path = model, bytes = modelInfo.Length, writtenUtc = modelInfo.LastWriteTimeUtc,
                nonAsciiPath = model.Any(c => c > 127) });
            trace.Stage("memory_placement");
            var gpuLayers = await PreparePlacementAsync(model, trace, token).ConfigureAwait(false);
            _selectedRuntime = await LlamaRuntimeSelector.SelectAsync(LlamaDenseMemoryPolicy.GpuRequired(_modelMemoryMetadata!, 1024),
                forceCpu, Log, token).ConfigureAwait(false);
            var cpuContext = _selectedRuntime.UsesGpu ? 0 : LlamaDenseMemoryPolicy.MaximumCpuContext(_modelMemoryMetadata!);
            if (!_selectedRuntime.UsesGpu) gpuLayers = 0;
            trace.Stage("backend_check");
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(); _port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
            var info = new ProcessStartInfo(_selectedRuntime.Bundle.Server)
            {
                WorkingDirectory = _selectedRuntime.Bundle.Directory, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            RuntimeDeviceProbe.ClearBackendOverrides(info);
            trace.Stage("gpu_inventory");
            var spare = _selectedRuntime.Device is { } device ? Math.Max(1024 * LiteraryAutomaticBudget.MiB, device.FreeBytes / 10) : 0;
            Volatile.Write(ref _recommendedGpuSpare, spare);
            var fitMargin = (int)Math.Max(1024, spare / LiteraryAutomaticBudget.MiB);
            trace.Record("gpu_budget", new { fitMarginMiB = fitMargin });
            foreach (var arg in Arguments(model, _port, fitMargin, gpuLayers, _selectedRuntime.DeviceId, cpuContext)) info.ArgumentList.Add(arg);
            trace.Stage("cache_preparation");
            if (_layout is not null || _preparationRoot is not null)
            {
                ValidatePreparation();
                var cacheRoot = _layout?.EnsureFolder("Dialogs/RuntimeCache") ?? Path.Combine(_preparationRoot!, "Dialogs", "RuntimeCache");
                var cacheFolder = NativeRuntimeCacheDirectory.ForLlama(cacheRoot, _selectedRuntime.Bundle);
                LiteraryProjectLayout.CheckTreePath(cacheFolder); Directory.CreateDirectory(cacheFolder);
                info.ArgumentList.Add("--slot-save-path"); info.ArgumentList.Add(cacheFolder);
            }
            process = new Process { StartInfo = info };
            _process = process;
            _loadedUsesRamReserve = _runtimeOptions.UseRamReserve;
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not { } line) { outputEnded.TrySetResult(); return; }
                if (NativeHardwareFailure.IsRecoverable(line)) Interlocked.Exchange(ref gpuAllocationFailed, 1);
                trace.Capture("stdout", line);
                if (!_suppressBackendLog) { Log(line); _diagnostics?.Write("stdout", line); }
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not { } line) { errorEnded.TrySetResult(); return; }
                if (NativeHardwareFailure.IsRecoverable(line)) Interlocked.Exchange(ref gpuAllocationFailed, 1);
                trace.Capture("stderr", line);
                if (!_suppressBackendLog) { Log(line); _diagnostics?.Write("stderr", line); }
            };
            var launch = new { executable = info.FileName, workingDirectory = info.WorkingDirectory, arguments = info.ArgumentList.ToArray(),
                model, modelBytes = modelInfo.Length, engineSet = _selectedRuntime.Bundle.EngineSetId,
                runtimeVersion = _selectedRuntime.Bundle.Version, runtimeRevision = _selectedRuntime.Bundle.Revision,
                backend = FileVersionInfo.GetVersionInfo(info.FileName).FileVersion };
            trace.Stage("process_start");
            trace.Record("launch", launch);
            _diagnostics?.Write("launch", launch);
            token.ThrowIfCancellationRequested();
            if (!OwnedProcessRegistry.Shared.Start(process, "LiteraryChatRuntime")) throw new InvalidOperationException("Literary runtime did not start.");
            process.BeginOutputReadLine(); process.BeginErrorReadLine();
            trace.Record("process_started", new { pid = process.Id });
            Log(RuntimeResourceDiagnostics.DescribeLaunch("LiteraryShared", process,
                $"Qwen text-only; automatic context; gpuLayers={gpuLayers}; temporaryRamReserve={_runtimeOptions.UseRamReserve}; slots=1; sequential", model));
            startup.CancelAfter(TimeSpan.FromMinutes(_selectedRuntime.UsesGpu ? 2 : 10));
            trace.Stage("health_check");
            int? lastHealthStatus = null;
            while (true)
            {
                startup.Token.ThrowIfCancellationRequested();
                if (process.HasExited) throw new InvalidOperationException("Literary runtime exited: " + process.ExitCode);
                try
                {
                    using var response = await _http.GetAsync(new Uri(Server, "health"), startup.Token).ConfigureAwait(false);
                    var status = (int)response.StatusCode;
                    if (status != lastHealthStatus) { trace.Record("health_status", new { status }); lastHealthStatus = status; }
                    if (response.IsSuccessStatusCode) break;
                }
                catch (HttpRequestException) { }
                await Task.Delay(250, startup.Token).ConfigureAwait(false);
            }
            trace.Stage("capacity_read");
            await ReadCapacityAsync(startup.Token).ConfigureAwait(false);
            _resourcesChecked = true;
            Log(RuntimeResourceDiagnostics.DescribeSnapshot("LiteraryShared", process, "loaded"));
            trace.Ready(process, ContextCapacity);
        }
        catch (Exception ex)
        {
            // Drain asynchronous output after a native exit before capturing its last error lines.
            if (process is not null)
            {
                try { if (process.HasExited) await Task.WhenAny(Task.WhenAll(outputEnded.Task, errorEnded.Task), Task.Delay(500)).ConfigureAwait(false); }
                catch (Exception probe) when (probe is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            trace.Failure(ex, process, token.IsCancellationRequested, startup.IsCancellationRequested && !token.IsCancellationRequested);
            try { StopProcess(); }
            catch (Exception cleanup) when (cleanup is InvalidOperationException or System.ComponentModel.Win32Exception)
            { trace.Record("cleanup_failure", new { exception = cleanup.ToString() }); }
            if (!forceCpu && _selectedRuntime?.UsesGpu == true && Volatile.Read(ref gpuAllocationFailed) != 0
                && !token.IsCancellationRequested && ex is not OperationCanceledException)
            {
                await AwaitProcessRetirementAsync(token).ConfigureAwait(false);
                Log("GPU hardware failure; one clean CPU startup retry.");
                await PrepareAsync(token, forceCpu: true).ConfigureAwait(false);
                return;
            }
            throw;
        }
    }
    private void Log(string line)
    {
        try { lock (_logGate) File.AppendAllText(_logPath, DateTime.UtcNow.ToString("O") + " " + line + Environment.NewLine); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    public void Stop()
    {
        lock(_queueLock)
        {
            var previous=_queueCancellation; _queueCancellation=new(); previous.Cancel(); previous.Dispose();
        }
        _active?.Cancel(); StopProcess();
        if (_layout?.Root is { } root) _ = RetireEmbeddingsAsync(root);
    }

    private static async Task RetireEmbeddingsAsync(string root)
    {
        try { await LiteraryEmbeddingWorker.Shared.RetireAsync(root); }
        catch (Exception error) when (error is IOException or TimeoutException or System.ComponentModel.Win32Exception)
        { OwnedProcessRegistry.Log("resident_retire_failed", "Literary.Giga", detail: error.Message); }
    }
    private void StopProcess()
    {
        var process = Interlocked.Exchange(ref _process, null);
        if (process is null) return;
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch
        {
            Interlocked.CompareExchange(ref _process, process, null);
            throw;
        }
        Volatile.Write(ref _contextCapacity, 0);
        Volatile.Write(ref _recommendedGpuSpare, 0);
        lock (_retirementGate) _processRetirement = Task.WhenAll(_processRetirement, RetireProcessAsync(process));
    }
    public void Dispose() { _disposed = true; Stop(); _http.Dispose(); }
    private sealed class DiagnosticProgress(IProgress<ModelStreamChunk>? target, LiteraryRequestDiagnostics diagnostics) : IProgress<ModelStreamChunk>
    {
        public void Report(ModelStreamChunk value) { diagnostics.Write("visible_chunk", value); target?.Report(value); }
    }
}
