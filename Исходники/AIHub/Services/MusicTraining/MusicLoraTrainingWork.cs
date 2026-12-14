using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

internal static class MusicLoraTrainingWork
{
    internal const string Kind = "music.lora.training";
    private const string Family = "MusicLoraTraining";
    private static readonly ConcurrentDictionary<string, CancellationTokenSource> Active = new();
    internal static event Action<string, MusicLoraTrainingUpdate>? ProgressChanged;

    internal sealed record Settings(string ModelsRoot, MusicLoraTrainingOptions Options);

    internal static async Task StartAsync(string id, Settings settings, CancellationToken token)
    {
        var path = InJob(id, "utility.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(settings);
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            file.Write(bytes);
            file.Flush(flushToDisk: true);
        }
        await RunAsync(id, settings, null, token);
    }

    internal static Task RestoreAsync(BackgroundOperationState state, CancellationToken token)
    {
        var id = state.Project;
        if (state.Kind != Kind || id is null || state.Id != id)
            throw new InvalidDataException("Music.Training.RecoveryFailed");
        return RunAsync(id, ReadSettings(id), state, token);
    }

    internal static Settings ReadSettings(string id) =>
        JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(InJob(id, "utility.json")))
            ?? throw new InvalidDataException("Music.Training.RecoveryFailed");

    internal static async Task CancelAsync(string id, BackgroundOperationController? controller)
    {
        if (Active.TryGetValue(id, out var stop))
        {
            try { await stop.CancelAsync(); }
            catch (ObjectDisposedException) { }
            return;
        }
        if (controller?.HasLiveOperation(id) == false)
            controller.DiscardPending(id);
    }

    internal static MusicLoraTrainingUpdate[] ReadJournal(string id)
    {
        try
        {
            using var stream = new FileStream(InJob(id, "training-journal.jsonl"), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var recent = new Queue<MusicLoraTrainingUpdate>();
            while (reader.ReadLine() is { } line)
            {
                MusicLoraTrainingUpdate? update;
                try { update = JsonSerializer.Deserialize<MusicLoraTrainingUpdate>(line); }
                catch (JsonException) when (reader.EndOfStream) { break; }
                if (update is null) continue;
                recent.Enqueue(update);
                if (recent.Count > 160) recent.Dequeue();
            }
            return recent.ToArray();
        }
        catch (IOException) { return []; }
        catch (JsonException) { return []; }
    }

    private static async Task RunAsync(string id, Settings settings, BackgroundOperationState? restored, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (!Active.TryAdd(id, stop)) throw new InvalidOperationException("Music.Training.Pending");
        try
        {
            var state = restored ?? new BackgroundOperationState
            {
                Id = id, Kind = Kind, Title = settings.Options.Name, Project = id,
                Input = JsonSerializer.SerializeToElement(new { Id = id })
            };
            var session = new MusicLoraTrainingSession(settings.ModelsRoot, settings.Options, id);
            var journal = new Journal(id);
            await ApplicationBackgroundOperations.RunAsync(Kind, state.Title, id, new { Id = id }, async attempt =>
            {
                await session.RunAsync(journal, attempt);
                attempt.ThrowIfCancellationRequested();
                if (session.AdapterPath is null) throw new InvalidDataException("Music.Training.NoAdapter");
                return true;
            }, stop.Token, state, notifyOnCompletion: true);
        }
        finally { Active.TryRemove(id, out _); }
    }

    private static string InJob(string id, string name) =>
        Path.Combine(ManagedWorkStorage.Current.Job(Family, id, temporary: true), name);

    private sealed class Journal(string id) : IProgress<MusicLoraTrainingUpdate>
    {
        private readonly object _gate = new();
        private string? _stage;

        public void Report(MusicLoraTrainingUpdate update)
        {
            var stageOnly = update.Stage == "resources" && string.IsNullOrWhiteSpace(update.Message);
            lock (_gate)
            {
                if (!stageOnly && (_stage != update.Stage || !string.IsNullOrWhiteSpace(update.Message)))
                {
                    try
                    {
                        File.AppendAllText(InJob(id, "training-journal.jsonl"),
                            JsonSerializer.Serialize(update) + Environment.NewLine);
                    }
                    catch (IOException) { }
                    _stage = update.Stage;
                }
            }
            ProgressChanged?.Invoke(id, update);
        }
    }
}
