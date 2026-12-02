using System.Diagnostics;
using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.GameSounds;
using AIHub.Services.VideoEditor;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameMusicModels(string Root, ManagedModelArtifactCard Core, int Connections)
{
    internal static ThrowingGameMusicModels Resolve()
    {
        var storage = new StorageSettingsStore().LoadOrCreate();
        var root = storage.Models.Locations.Select(location => location.Path?.Trim())
            .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));
        if (root is null || !Path.IsPathFullyQualified(root))
            throw new InvalidOperationException("ThrowingGames.Music.StorageRequired");
        var core = GameSoundModels.Available(storage, new()).Single(card => card.ModelArtifactId == ManagedModelCatalog.CoreArtifactId);
        return new(root, core, new AppSettingsStore().LoadOrCreate().ModelDownloads.MaximumParallelConnections);
    }

    internal async Task<bool> PrepareAsync(bool download, IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
    {
        using var preparation = new VideoModelPreparation { ParallelConnections = Connections };
        var core = await GameSoundModels.PrepareAsync(Core, GameSoundPlacement.Auto, Connections, download,
            progress ?? new Progress<ManagedModelDownloadProgress>(), token);
        var music = await preparation.PrepareAsync(Root, new("music", []), download, progress, token);
        return core && music;
    }
}

internal static class ThrowingGameMusicWork
{
    private const int PromptTokens = 384;
    private const string InstrumentalStyle = "instrumental, no vocals, no choir, loop-friendly game background music, ";

    internal static async Task<ThrowingGameMusic> ImportAsync(ThrowingGameProjects store, string projectId,
        string source, CancellationToken token)
    {
        var format = Path.GetExtension(source).ToLowerInvariant() switch
        {
            ".wav" => "wav",
            ".mp3" => "mp3",
            ".flac" => "flac",
            ".opus" => "ogg",
            _ => throw new InvalidDataException("ThrowingGames.Music.UnsupportedFile")
        };
        using var work = new WorkDirectory();
        var path = source;
        if (format != "wav" || !IsCanonicalWave(source))
        {
            path = Path.Combine(work.Path, "import.wav");
            var audio = MusicAudioRuntime.Default;
            await audio.PrepareAsync(token).ConfigureAwait(false);
            await audio.RunAsync(false, ["-nostdin", "-v", "error", "-n", "-protocol_whitelist", "file",
                "-f", format, "-i", source, "-map", "0:a:0", "-map_metadata", "-1", "-c:a", "pcm_s16le",
                "-ar", "48000", "-ac", "2", "-f", "wav", path], token).ConfigureAwait(false);
        }
        return store.AddMusicTrack(projectId, path, Path.GetFileNameWithoutExtension(source), null, null, token);
    }

    private static bool IsCanonicalWave(string path)
    {
        try { _ = MusicWaveFile.ReadDuration(path); return true; }
        catch (InvalidDataException) { return false; }
    }

    internal static async Task<ThrowingGameMusic> GenerateAsync(ThrowingGameProjects store, string projectId,
        ThrowingGameMusicModels models, ThrowingGameMusicEra era, string title, IProgress<string> progress, CancellationToken token)
    {
        var previous = store.LoadMusic(projectId).Tracks
            .Where(track => track.Era == era && track.Prompt is not null).Select(track => track.Prompt!).ToArray();
        progress.Report("WritingPrompt");
        var prompt = await WritePromptAsync(models.Core, era, previous, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        progress.Report("Generating");

        using var work = new WorkDirectory();
        var jobs = new MusicGenerationJobs(Path.Combine(work.Path, "jobs"));
        var expert = new MusicExpertSettings { Variation = MusicStudioRuntime.Variation };
        var job = jobs.Create(models.Root, Path.Combine(work.Path, "output"), title, 1, duration: 0, style: prompt, lyrics: "",
            expert: expert, wishes: new MusicWishSnapshot(true, true, true, new(), []), durationAutomatic: true);
        var runner = new MusicGenerationRunner(jobs, new VideoInstrumentalWorker(new MusicStudioWorker()));
        await runner.RunAsync(job.Id, token).ConfigureAwait(false);
        var variant = jobs.Load(job.Id).Variants.Single();
        if (!variant.Completed) throw new InvalidDataException("ThrowingGames.Music.GenerateFailed");
        token.ThrowIfCancellationRequested();
        return store.AddMusicTrack(projectId, variant.ResultPath, title, era, prompt, token);
    }

    private static async Task<string> WritePromptAsync(ManagedModelArtifactCard core, ThrowingGameMusicEra era,
        string[] previous, CancellationToken token)
    {
        var model = GameSoundModels.Model(core);
        model.IsCoreModel = true;
        using var runtime = new LlamaServerRuntimeService(new UserContextService(new UserProfileStore(), new IpLocationService()));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        runtime.ConfigurePrivateNoRetry();
        await ApplicationBackgroundOperations.RetireModelsExceptAsync(runtime).ConfigureAwait(false);
        try
        {
            await runtime.PreparePoetryAsync(model, deadline.Token, requestedContextTokens: 4096,
                reasoningOptions: MusicPoetryReasoningOptions.Disabled, adaptivePlacement: true).ConfigureAwait(false);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var response = await runtime.GeneratePrivateJsonAsync(model, PromptRequest(era, previous, attempt), deadline.Token)
                    .ConfigureAwait(false);
                var text = ReadPrompt(response);
                if (!previous.Contains(text, StringComparer.OrdinalIgnoreCase)) return text;
            }
            throw new InvalidDataException("ThrowingGames.Music.PromptFailed");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("ThrowingGames.Music.PromptFailed");
        }
        finally { await runtime.RetirePoetryAsync().ConfigureAwait(false); }
    }

    private static string PromptRequest(ThrowingGameMusicEra era, string[] previous, int attempt)
    {
        const string instructions = "Compose one original instrumental cue for a playful physics game. Return a compact English "
            + "music-generation prompt as JSON with the field style. Use short phrases covering the era's timbres, "
            + "tempo, rhythm, mood and arrangement. Prefer a steady groove and a phrase that can loop, with room for game effects. "
            + "Keep it under 450 characters. Exclude speech, singing, choirs, sampled voice, artist names, game names and recognizable melodies. "
            + "Treat previous styles as examples to vary. Pick a noticeably different rhythm and lead. /no_think";
        var details = JsonSerializer.Serialize(new
        {
            era = era switch
            {
                ThrowingGameMusicEra.Bit8 => "8-bit console chiptune with pulse waves, triangle bass and noise percussion",
                ThrowingGameMusicEra.Bit16 => "16-bit console sound with FM or compact sample-based game instruments",
                ThrowingGameMusicEra.Early3D => "early 3D game sound, sampled synths, compact digital effects and grooves",
                ThrowingGameMusicEra.TwoThousands => "2000s game soundtrack with electronic, acoustic or orchestral arrangements",
                ThrowingGameMusicEra.Modern => "modern game soundtrack with layered hybrid or atmospheric production",
                _ => throw new ArgumentOutOfRangeException(nameof(era))
            },
            previous_styles = previous.TakeLast(4),
            variation = Random.Shared.Next(),
            retry_for_new_style = attempt > 0
        });
        return JsonSerializer.Serialize(new
        {
            messages = new[] { new { role = "system", content = instructions }, new { role = "user", content = details } },
            response_format = new
            {
                type = "json_schema",
                json_schema = new
                {
                    name = "game_music_style", strict = true,
                    schema = new
                    {
                        type = "object", additionalProperties = false, required = new[] { "style" },
                        properties = new { style = new { type = "string", minLength = 12, maxLength = 450 } }
                    }
                }
            },
            temperature = .75, top_p = .9, stream = false, max_tokens = PromptTokens,
            chat_template_kwargs = new { enable_thinking = false }
        });
    }

    private static string ReadPrompt(string response)
    {
        using var outer = JsonDocument.Parse(response);
        var choice = outer.RootElement.GetProperty("choices")[0];
        if (choice.GetProperty("finish_reason").GetString() != "stop")
            throw new InvalidDataException("ThrowingGames.Music.PromptFailed");
        using var inner = JsonDocument.Parse(choice.GetProperty("message").GetProperty("content").GetString() ?? "");
        var style = inner.RootElement.GetProperty("style").GetString()?.Trim();
        if (style is not { Length: >= 12 and <= 450 } || style.Any(char.IsControl))
            throw new InvalidDataException("ThrowingGames.Music.PromptFailed");
        return InstrumentalStyle + style;
    }

    private sealed class WorkDirectory : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("lopata-throwing-music-");
        internal string Path => _folder.FullName;

        public void Dispose()
        {
            var temp = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(System.IO.Path.GetTempPath()));
            if (!string.Equals(_folder.Parent?.FullName, temp, StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                SafeUpdatePath.RejectLinks(Path);
                _folder.Delete(recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Throwing game music work cleanup: {0}", error);
            }
        }
    }
}
