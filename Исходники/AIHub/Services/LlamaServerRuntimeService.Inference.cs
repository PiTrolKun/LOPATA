using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

public sealed partial class LlamaServerRuntimeService
{
    private readonly SemaphoreSlim _completionGate = new(1, 1);
    private Task _stderrPumpTask = Task.CompletedTask;
    private Task _stdoutPumpTask = Task.CompletedTask;

    private Task<StructuredChatResult> CompleteAsync(DebugModelInfo model, ChatCompletionRequest request,
        Action<string> log, IProgress<ModelStreamChunk>? progress, CancellationToken token) =>
        CompletePayloadAsync(model, JsonSerializer.Serialize(request, _jsonOptions), async (stream, tracked, cancellation) =>
        {
            if (request.Stream) return await OpenAiSseStreamParser.ReadAsync(stream, tracked, cancellation);
            var completion = await JsonSerializer.DeserializeAsync<ChatCompletionResponse>(stream, _jsonOptions, cancellation);
            var choice = completion?.Choices.FirstOrDefault();
            if (choice?.Message is null) throw new InvalidDataException("Model response did not contain a completion.");
            return new StructuredChatResult { Content = choice.Message.Content?.Trim() ?? string.Empty,
                FinishReason = choice.FinishReason ?? string.Empty, ToolCalls = choice.Message.ToolCalls ?? [] };
        }, log, progress, token);

    // Private consumers retain their exact payload, sampling policy and response usage checks.
    internal async Task<string> GeneratePrivateJsonAsync(DebugModelInfo model, string json, CancellationToken token)
    {
        using var privacy = ApplicationInspector.PrivateScope();
        return await CompletePayloadAsync(model, json, async (stream, _, cancellation) =>
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            return await reader.ReadToEndAsync(cancellation);
        }, text => _poetryJournal?.Record("inference", text), null, token);
    }

    internal async Task<StructuredChatResult> GeneratePrivateStreamAsync(DebugModelInfo model, string json,
        Action tokenReceived, CancellationToken token, Action<string>? reasoning = null)
    {
        using var privacy = ApplicationInspector.PrivateScope();
        return await CompletePayloadAsync(model, json,
        (stream, _, cancellation) => OpenAiSseStreamParser.ReadAsync(stream, null, cancellation, tokenReceived,
            retainInterruptedContent: true, reasoningReceived: reasoning),
        text => _poetryJournal?.Record("inference", text), null, token);
    }

    private async Task<T> CompletePayloadAsync<T>(DebugModelInfo model, string json,
        Func<Stream, IProgress<ModelStreamChunk>?, CancellationToken, Task<T>> readResponse,
        Action<string> log, IProgress<ModelStreamChunk>? progress, CancellationToken token)
    {
        using var privacy = _letItOutEnabled ? ApplicationInspector.PrivateScope() : null;
        using var operation = ApplicationInspector.EnsureOperation("local-text");
        await _completionGate.WaitAsync(token);
        try
        {
            await EnsureStartedAsync(model, log, token);
            var visibleOutput = false;
            var trackedProgress = progress is null ? null : new InferenceProgress(chunk =>
            {
                if (chunk.Text.Length != 0) visibleOutput = true;
                progress.Report(chunk);
            });
            async Task<T> Attempt()
                {
                    token.ThrowIfCancellationRequested();
                    _hardwareStartupFailure = false;
                    _nativeFailure = Lopata.Inspector.InspectorOutcome.Unknown;
                    var inspection = await ApplicationInspector.BeginAttemptAsync("llama-server", _selectedRuntime?.Bundle.Backend,
                        _selectedRuntime is { } selected ? selected.Device?.Id ?? "cpu" : null, token, stage: "generating");
                    var requestId = Guid.NewGuid();
                    inspection.LinkRequest(requestId);
                    if (_process is { } process) inspection.Attach(process);
                    try
                    {
                        using var content = new StringContent(json, Encoding.UTF8, "application/json");
                        using var message = new HttpRequestMessage(HttpMethod.Post, $"{Endpoint}/v1/chat/completions") { Content = content };
                        message.Headers.Add("X-LOPATA-Request-Id", requestId.ToString("N"));
                        using var response = await _httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token);
                        await using var stream = await response.Content.ReadAsStreamAsync(token);
                        if (!response.IsSuccessStatusCode)
                        {
                            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                            var buffer = new char[16 * 1024];
                            var length = 0;
                            while (length < buffer.Length)
                            {
                                var read = await reader.ReadAsync(buffer.AsMemory(length), token);
                                if (read == 0) break;
                                length += read;
                            }
                            throw new HttpRequestException($"Model HTTP {(int)response.StatusCode}: {new string(buffer, 0, length)}",
                                null, response.StatusCode);
                        }
                        var result = await readResponse(stream, trackedProgress, token);
                        inspection.Succeed();
                        return result;
                    }
                    catch (Exception error) when (error is IOException or HttpRequestException)
                    {
                        // A native crash may close HTTP before the stderr reader reaches its diagnostic.
                        if (!token.IsCancellationRequested && _process is { HasExited: true })
                        {
                            try { await _stderrPumpTask.WaitAsync(TimeSpan.FromSeconds(2), token); }
                            catch (TimeoutException) { log("Native diagnostics did not drain within the bounded deadline."); }
                        }
                        await inspection.FailAsync(error, token, NativeOutcome(token));
                        throw;
                    }
                    catch (Exception error)
                    {
                        await inspection.FailAsync(error, token);
                        throw;
                    }
                }
            // The scenario preserves a failed private turn for explicit resume; it never repeats a completion automatically.
            if (_letItOutEnabled || _disableAutomaticInferenceRetry) return await Attempt();
            return await NativeInferenceRecovery.ExecuteAsync(Attempt,
                () => _selectedRuntime?.UsesGpu == true, () => _hardwareStartupFailure,
                () => visibleOutput, () => _poetryJournal is null ? ModelProcessRetirement.StopAsync(_process, Stop) : RetirePoetryForRecoveryAsync(),
                () => EnsureStartedAsync(model, log, token, forceCpuFallback: true), log, token,
                _poetryJournal is null ? null : "GPU inference failed. Retrying the same request once through the next placement stage after retirement.");
        }
        finally { _completionGate.Release(); }
    }

    private sealed class InferenceProgress(Action<ModelStreamChunk> report) : IProgress<ModelStreamChunk>
    {
        public void Report(ModelStreamChunk value) => report(value);
    }
}
