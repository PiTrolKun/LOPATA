using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;

namespace AIHub.Services.LivingArcade;

public sealed partial class LivingArcadeGeneration
{
    private const int ArcadeContextTokens = 16384;

    private async Task<LlamaServerRuntimeService> PrepareModelAsync(LivingArcadeModelPaths paths, bool artist, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_plannedPaths != paths)
        {
            await RetireAsync();
            _plannedPaths = paths;
            await PlanArtistAsync(paths, token);
        }
        var path = artist ? paths.Artist : paths.Main;
        if (_artistRuntime is { } artistRuntime)
        {
            var target = artist ? artistRuntime : _runtime;
            try
            {
                if (target.PoetrySession is null)
                {
                    Status("Loading");
                    await ApplicationBackgroundOperations.RetireModelsExceptAsync(_runtime, artistRuntime);
                    await target.PreparePoetryAsync(Model(paths, artist), token, requestedContextTokens: ArcadeContextTokens,
                        reasoningOptions: MusicPoetryReasoningOptions.Disabled,
                        requiredPlacement: artist ? _artistPlacement : LlamaPlacementMode.Gpu);
                    _lastRuntime = target;
                    StatusChanged?.Invoke(_logicalStage);
                }
                return _lastRuntime = target;
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is
                (IOException or InvalidDataException or TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception))
            {
                OwnedProcessRegistry.Log("resident-fallback", "LivingArcade", detail: error.Message);
                await CloseArtistAsync();
                await _runtime.RetirePoetryAsync();
            }
        }
        if (_preparedPath == path && _runtime.PoetrySession is not null) return _lastRuntime = _runtime;
        Status("Loading");
        await ApplicationBackgroundOperations.RetireModelsExceptAsync(_runtime);
        await _runtime.PreparePoetryAsync(Model(paths, artist), token,
            requestedContextTokens: ArcadeContextTokens,
            reasoningOptions: MusicPoetryReasoningOptions.Disabled,
            gpuAdmission: (admission, ct) => {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(admission.Reason == "cpu_fallback" ? LlamaGpuDecision.Cpu : LlamaGpuDecision.Hybrid);
            });
        _preparedPath = path;
        _lastRuntime = _runtime;
        StatusChanged?.Invoke(_logicalStage);
        return _runtime;
    }

    private async Task PlanArtistAsync(LivingArcadeModelPaths paths, CancellationToken token)
    {
        await ApplicationBackgroundOperations.RetireModelsExceptAsync(_runtime);
        try
        {
            var main = LiteraryModelMemoryMetadata.Read(paths.Main);
            var artist = LiteraryModelMemoryMetadata.Read(paths.Artist);
            var mainBytes = LlamaDenseMemoryPolicy.GpuRequired(main, Math.Min(main.ModelContextTokens, ArcadeContextTokens));
            var artistBytes = LlamaDenseMemoryPolicy.GpuRequired(artist, Math.Min(artist.ModelContextTokens, ArcadeContextTokens));
            void Log(string message) => OwnedProcessRegistry.Log("resident-plan", "LivingArcade", detail: message);
            var devices = await LlamaRuntimeSelector.SelectAsync(mainBytes, false, Log, token);
            if (devices.Device is not { } gpu || !LlamaGpuAdmissionPolicy.FitsFree(mainBytes, gpu)) return;
            if (LlamaGpuAdmissionPolicy.FitsFree(mainBytes + artistBytes, gpu) &&
                ImageAnalysisHeavyResourcePlanningService.HasResidentHostBudget(4 * LlamaDenseMemoryPolicy.GiB))
                _artistPlacement = LlamaPlacementMode.Gpu;
            else if (ImageAnalysisHeavyResourcePlanningService.HasResidentHostBudget(artistBytes + 4 * LlamaDenseMemoryPolicy.GiB))
                _artistPlacement = LlamaPlacementMode.Cpu;
            else return;
            Log($"main=GPU; artist={_artistPlacement}; device={gpu.Id}; free={gpu.FreeBytes}");
            _artistRuntime = new(_userContext, forceCpu: _artistPlacement == LlamaPlacementMode.Cpu);
            _artistRuntime.ConfigurePrivateNoRetry();
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is
            (IOException or InvalidDataException or TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception))
        {
            OwnedProcessRegistry.Log("resident-fallback", "LivingArcade", detail: error.Message);
        }
    }

    private static DebugModelInfo Model(LivingArcadeModelPaths paths, bool artist) => new() {
        Name = artist ? "Qwen2.5-Coder 3B Instruct" : "Qwen2.5-Coder 7B Instruct",
        Path = artist ? paths.Artist : paths.Main, Format = "gguf",
        SizeBytes = artist ? LivingArcadeModels.ArtistBytes : LivingArcadeModels.MainBytes,
        Role = artist ? "living_arcade_artist" : "living_arcade_designer" };

    private async Task<T> AskAsync<T>(LivingArcadeModelPaths paths, bool artist, string system,
        string input, int outputTokens, Func<string, T> parse, CancellationToken token, int repairs = 2,
        object? responseFormat = null, Func<Exception, T>? invalidContentFallback = null)
    {
        var runtime = await PrepareModelAsync(paths, artist, token);
        return await ReadContentWithRepairsAsync(RequestAsync, parse, repairs, token, invalidContentFallback);

        async Task<string> RequestAsync(string correction, int attempt)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(runtime.PoetrySession?.Mode == "Gpu" ? 8 : 30));
            var payload = JsonSerializer.Serialize(new {
                messages = new[] { new { role = "system", content = system }, new { role = "user", content = input + correction } },
                temperature = artist ? .8 : .7, top_p = .8, top_k = 20, repeat_penalty = 1.08,
                max_tokens = outputTokens, stream = false,
                response_format = responseFormat ?? new { type = "json_object" },
                chat_template_kwargs = new { enable_thinking = false }
            });
            // Native/process failures leave this method immediately. Only completed but invalid content can be repaired.
            string raw;
            var clock = Stopwatch.StartNew();
            try
            {
                var answer = await runtime.GenerateBoundedPrivateJsonAsync(Model(paths, artist), payload,
                    outputTokens, _ => { }, deadline.Token);
                if (answer is null && CompactRewardHistory(input) is { } compact)
                {
                    input = compact;
                    var request = JsonNode.Parse(payload)!.AsObject();
                    request["messages"]![1]!["content"] = input + correction;
                    payload = request.ToJsonString();
                    answer = await runtime.GenerateBoundedPrivateJsonAsync(Model(paths, artist), payload,
                        outputTokens, _ => { }, deadline.Token);
                }
                raw = answer ?? throw new InvalidDataException("Arcade.Ai.ContextTooSmall");
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
            { throw new TimeoutException("Arcade.Ai.TimedOut"); }
            InferenceTrace?.Invoke(new(artist ? LivingArcadeModels.ArtistArtifactId : LivingArcadeModels.MainArtifactId,
                _logicalStage, attempt, payload, raw));
            using (var receipt = JsonDocument.Parse(raw))
            {
                int? prompt = null, completion = null;
                if (receipt.RootElement.TryGetProperty("usage", out var usage))
                {
                    if (usage.TryGetProperty("prompt_tokens", out var p) && p.TryGetInt32(out var pn)) prompt = pn;
                    if (usage.TryGetProperty("completion_tokens", out var c) && c.TryGetInt32(out var cn)) completion = cn;
                }
                InferenceCompleted?.Invoke(new(artist ? LivingArcadeModels.ArtistArtifactId : LivingArcadeModels.MainArtifactId,
                    _logicalStage, clock.Elapsed.TotalSeconds, prompt, completion));
            }
            return raw;
        }
    }

    internal static async Task<T> ReadContentWithRepairsAsync<T>(Func<string, int, Task<string>> request,
        Func<string, T> parse, int repairs, CancellationToken token, Func<Exception, T>? invalidContentFallback = null)
    {
        var correction = "";
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            var raw = await request(correction, attempt);
            token.ThrowIfCancellationRequested();
            try { return parse(ReadCompletion(raw)); }
            catch (Exception error) when (error is JsonException or InvalidDataException)
            {
                if (attempt >= repairs)
                {
                    if (invalidContentFallback is null) throw;
                    token.ThrowIfCancellationRequested();
                    return invalidContentFallback(error);
                }
                var detail = error.Data["ValidationDetail"] as string ?? error.Message;
                correction = "\nYour last completed JSON failed validation. Return a new corrected object matching the schema and ranges exactly. " +
                    "Validation: " + detail[..Math.Min(detail.Length, 900)];
            }
        }
    }

    private static string? CompactRewardHistory(string input)
    {
        if (!input.Contains("\"previousRewards\"", StringComparison.Ordinal)) return null;
        if (JsonNode.Parse(input) is not JsonObject context || context["previousRewards"] is not JsonArray rewards || rewards.Count <= 3)
            return null;
        var old = new JsonArray(rewards.Take(rewards.Count - 3).Select(reward => (JsonNode)new JsonArray(
            reward?["sourceLevel"]?.DeepClone(), reward?["titleEn"]?.DeepClone(), reward?["shotPattern"]?.DeepClone())).ToArray());
        context["olderRewardsBySourceLevelTitleAndShotPattern"] = old;
        context["previousRewards"] = new JsonArray(rewards.TakeLast(3).Select(reward => reward?.DeepClone()).ToArray());
        return context.ToJsonString();
    }

    internal static string ReadCompletion(string raw)
    {
        if (raw.Length > 300_000) throw new InvalidDataException("Arcade.Ai.InvalidOutput");
        using var response = JsonDocument.Parse(raw);
        var choices = response.RootElement.GetProperty("choices");
        if (choices.GetArrayLength() != 1 || choices[0].GetProperty("finish_reason").GetString() != "stop")
            throw new InvalidDataException("Arcade.Ai.IncompleteOutput");
        var message = choices[0].GetProperty("message");
        if (message.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array && calls.GetArrayLength() != 0)
            throw new InvalidDataException("Arcade.Ai.InvalidOutput");
        var content = message.GetProperty("content").GetString();
        if (string.IsNullOrWhiteSpace(content)) throw new InvalidDataException("Arcade.Ai.InvalidOutput");
        return content;
    }
}
