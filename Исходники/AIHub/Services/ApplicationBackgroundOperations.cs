using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

/// <summary>The application host installs the durable controller; isolated runtime tests remain independent.</summary>
public static class ApplicationBackgroundOperations
{
    public static BackgroundOperationController? Current { get; internal set; }
    public static bool PreserveHiddenWork { get; internal set; }
    public static CancellationToken ExitToken { get; internal set; }
    internal static bool IsSuspending(CancellationToken token) => token.IsCancellationRequested
        && (ExitToken.IsCancellationRequested || Current?.State?.Phase is BackgroundOperationPhase.Pausing or BackgroundOperationPhase.Waiting);
    private static readonly object Gate = new();
    private static readonly List<(WeakReference<object> Owner, Func<object, Task> Retire)> Models = [];

    public static void RegisterModel<T>(T owner, Func<T, Task> retire) where T : class
    {
        lock (Gate)
        {
            Models.RemoveAll(model => !model.Owner.TryGetTarget(out _));
            Models.Add((new(owner), value => retire((T)value)));
        }
    }

    public static Task RetireModelsAsync() => RetireModelsExceptAsync(null);
    internal static async Task RetireModelsExceptAsync(object? keep, object? second = null)
    {
        (WeakReference<object> Owner, Func<object, Task> Retire)[] models;
        lock (Gate) { Models.RemoveAll(model => !model.Owner.TryGetTarget(out _)); models = Models.ToArray(); }
        List<Exception> errors = [];
        foreach (var model in models)
            if (model.Owner.TryGetTarget(out var owner) && !ReferenceEquals(owner, keep) && !ReferenceEquals(owner, second))
                try { await model.Retire(owner); } catch (Exception error) { errors.Add(error); }
        if (errors.Count > 0) throw new AggregateException("Model retirement was not confirmed for every backend.", errors);
    }

    public static async Task<T> RunAsync<T>(string kind, string title, string? project, object input,
        Func<CancellationToken, Task<T>> execute, CancellationToken token, BackgroundOperationState? restored = null,
        Func<Task>? releaseModels = null, bool allowIdleQueue = false, string? historyProjectName = null,
        string? plannedMediaOutput = null, bool? notifyOnCompletion = null)
    {
        using var auditOperation = ComponentAudit.CaptureOperation();
        using var storage = ManagedWorkStorage.Current.PinSettings();
        var controller = Current;
        var operation = controller is null ? null : restored ?? new BackgroundOperationState
        {
            Kind = kind, Title = title, Project = project, Input = JsonSerializer.SerializeToElement(input),
            GenerationHistory = historyProjectName is not null || plannedMediaOutput is not null
                ? new(null, historyProjectName, GenerationHistory.MediaPaths([plannedMediaOutput])) : null
        };
        using var report = operation?.Private == true ? null
            : VideoFailureReport.Enter(operation?.Kind ?? kind, operation?.Id ?? Guid.NewGuid().ToString("N"));
        async Task<T> RunWithLease(CancellationToken attempt)
        {
            if (operation != null) Reports.ReportEvents.Measure(Reports.ReportWork.Waiting,operation.Id);
            using var lease = await ModelStorageWorkGate.Current.EnterWorkAsync(attempt);
            if (operation != null) Reports.ReportEvents.Measure(Reports.ReportWork.Begin,operation.Id);
            report?.MarkStarted();
            return await execute(attempt);
        }
        using var lifetime = controller is null ? null : CancellationTokenSource.CreateLinkedTokenSource(token, ExitToken);
        var executionToken = lifetime?.Token ?? token;
        using var voiceOperation = operation is null ? null : VoiceNotifications.VoiceNotificationEvents.Operation(operation.Id, project);
        try
        {
            var result = controller is null ? await RunWithLease(executionToken)
                : await controller.RunAsync(operation!, RunWithLease, releaseModels ?? RetireModelsAsync,
                    executionToken, allowIdleQueue, notifyOnCompletion);
            if (report is not null) await report.SaveAsync();
            return result;
        }
        catch (OperationCanceledException) when (controller is not null && token.IsCancellationRequested && !ExitToken.IsCancellationRequested)
        { controller.DiscardPending(operation!.Id, explicitAction: false); throw; }
        catch (Exception error)
        {
            if (report is not null && !executionToken.IsCancellationRequested) await report.SaveAsync(error);
            ComponentAuditFailures.Report(error);
            throw;
        }
    }
}
