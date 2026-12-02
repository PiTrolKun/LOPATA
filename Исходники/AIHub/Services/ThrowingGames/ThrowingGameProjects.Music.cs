using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

[JsonConverter(typeof(JsonStringEnumConverter<ThrowingGameMusicEra>))]
internal enum ThrowingGameMusicEra { Bit8, Bit16, Early3D, TwoThousands, Modern }

internal sealed record ThrowingGameMusicTrack(Guid Id, string Title, bool Enabled = false,
    ThrowingGameMusicEra? Era = null, string? Prompt = null)
{
    internal bool IsValid => Id != Guid.Empty && !string.IsNullOrWhiteSpace(Title)
        && Title.Length <= ThrowingGameProjects.MaxTitleLength && !Title.Any(char.IsControl)
        && (Era is { } era ? Enum.IsDefined(era) && Prompt is { Length: > 0 and <= 600 } && !Prompt.Any(char.IsControl) : Prompt is null);
}

internal sealed record ThrowingGameMusic(int Volume, ThrowingGameMusicEra Era, ThrowingGameMusicTrack[] Tracks)
{
    internal static ThrowingGameMusic Empty { get; } = new(25, ThrowingGameMusicEra.Bit16, []);
    internal bool IsValid => Volume is >= 0 and <= 100 && Enum.IsDefined(Era)
        && Tracks is not null && Tracks.All(track => track is { IsValid: true })
        && Tracks.Select(track => track.Id).Distinct().Count() == Tracks.Length;
}

internal sealed record ThrowingGameMusicPlaylist(int Volume, string[] Paths);

internal sealed partial class ThrowingGameProjects
{
    private const string MusicKey = "music";
    private const string AddingTrack = ".adding";
    private const string RemovingTrack = ".removing";

    internal static ThrowingGameMusic ReadMusic(ThrowingGameProject project)
    {
        if (project.Scene[MusicKey] is not { } settings) return ThrowingGameMusic.Empty;
        return settings.Deserialize<ThrowingGameMusic>(Json) is { IsValid: true } playlist
            ? playlist : throw new InvalidDataException("ThrowingGames.Music.ReadFailed");
    }

    internal ThrowingGameMusic LoadMusic(string projectId) =>
        WithMusic(projectId, (_, _, music, _) => music);

    internal ThrowingGameMusicPlaylist MusicPlaylist(string projectId, IReadOnlySet<Guid>? excluded = null) =>
        WithMusic(projectId, (_, _, music, folder) => new ThrowingGameMusicPlaylist(music.Volume,
            music.Tracks.Where(track => track.Enabled && excluded?.Contains(track.Id) != true)
                .Select(track => MusicPath(folder, track.Id)).ToArray()));

    internal string GetMusicPath(string projectId, Guid trackId) =>
        WithMusic(projectId, (_, _, music, folder) =>
            music.Tracks.Any(track => track.Id == trackId) ? MusicPath(folder, trackId) : throw new FileNotFoundException());

    internal ThrowingGameMusic SetMusicOptions(string projectId, int? volume = null, ThrowingGameMusicEra? era = null) =>
        WithMusic(projectId, (project, manifest, music, _) => CommitMusic(project, manifest,
            music with { Volume = volume ?? music.Volume, Era = era ?? music.Era }));

    internal ThrowingGameMusic EnableMusicTrack(string projectId, Guid trackId, bool enabled) =>
        WithMusic(projectId, (project, manifest, music, _) => CommitMusic(project, manifest,
            music with { Tracks = music.Tracks.Select(track => track.Id == trackId ? track with { Enabled = enabled } : track).ToArray() }));

    internal ThrowingGameMusic AddMusicTrack(string projectId, string source, string title,
        ThrowingGameMusicEra? era, string? prompt, CancellationToken token)
    {
        title = new string(title.Where(character => !char.IsControl(character)).Take(MaxTitleLength).ToArray()).Trim();
        var track = new ThrowingGameMusicTrack(Guid.NewGuid(), string.IsNullOrWhiteSpace(title) ? "Audio" : title, Era: era, Prompt: prompt);
        _ = MusicWaveFile.ReadDuration(source);
        return WithMusic(projectId, (project, manifest, music, folder) =>
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folder);
            var staged = MusicPath(folder, track.Id, AddingTrack);
            var updated = music with { Tracks = [.. music.Tracks, track] };
            WriteAtomic(staged, output =>
            {
                using var input = File.OpenRead(source);
                input.CopyTo(output);
                token.ThrowIfCancellationRequested();
            });
            try { CommitMusic(project, manifest, updated); }
            catch { File.Delete(staged); throw; }
            File.Move(staged, MusicPath(folder, track.Id));
            return updated;
        });
    }

    internal ThrowingGameMusic DeleteMusicTracks(string projectId, IReadOnlySet<Guid> marked) =>
        WithMusic(projectId, (project, manifest, music, folder) =>
        {
            var selected = music.Tracks.Where(track => marked.Contains(track.Id)).ToArray();
            if (selected.Length == 0) return music;
            var stagedFiles = new List<(string Source, string Staged)>();
            var updated = music with { Tracks = music.Tracks.Where(track => !marked.Contains(track.Id)).ToArray() };
            try
            {
                foreach (var track in selected)
                {
                    var source = MusicPath(folder, track.Id);
                    if (!File.Exists(source)) continue;
                    var staged = MusicPath(folder, track.Id, RemovingTrack);
                    File.Move(source, staged);
                    stagedFiles.Add((source, staged));
                }
                CommitMusic(project, manifest, updated);
            }
            catch
            {
                foreach (var (source, staged) in stagedFiles) File.Move(staged, source);
                throw;
            }
            foreach (var (_, staged) in stagedFiles) File.Delete(staged);
            return updated;
        });

    private T WithMusic<T>(string projectId, Func<ThrowingGameProject, string, ThrowingGameMusic, string, T> action)
    {
        var manifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, projectId);
        using var mutex = new Mutex(false, @"Local\LOPATA-ThrowingGameProject-" + projectId);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException("ThrowingGames.Music.ProjectBusy");
        }
        catch (AbandonedMutexException) { /* Windows transferred ownership. */ }
        try
        {
            var project = ReadProject(projectId, manifest);
            var music = ReadMusic(project);
            var folder = Path.Combine(Path.GetDirectoryName(manifest)!, "music");
            SafeUpdatePath.RejectLinks(folder);
            RecoverMusic(folder, music);
            return action(project, manifest, music, folder);
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static void RecoverMusic(string folder, ThrowingGameMusic music)
    {
        if (!Directory.Exists(folder)) return;
        var tracks = music.Tracks.Select(track => track.Id).ToHashSet();
        // The atomic manifest determines which side of an interrupted add/delete to keep.
        foreach (var suffix in new[] { AddingTrack, RemovingTrack })
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.wav" + suffix))
            {
                var name = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(path));
                if (!IsProjectId(name)) continue;
                var id = Guid.ParseExact(name, "N");
                var staged = MusicPath(folder, id, suffix);
                var target = MusicPath(folder, id);
                if (tracks.Contains(id) && !File.Exists(target)) File.Move(staged, target);
                else File.Delete(staged);
            }
        }
    }

    private static ThrowingGameMusic CommitMusic(ThrowingGameProject project, string manifest, ThrowingGameMusic music)
    {
        if (!music.IsValid) throw new InvalidDataException("ThrowingGames.Music.ReadFailed");
        var updated = project with { Scene = (JsonObject)project.Scene.DeepClone() };
        updated.Scene[MusicKey] = JsonSerializer.SerializeToNode(music, Json);
        SaveManifest(manifest, updated, overwrite: true);
        return music;
    }

    private static string MusicPath(string folder, Guid id, string suffix = "")
    {
        var path = Path.Combine(folder, id.ToString("N") + ".wav" + suffix);
        SafeUpdatePath.RejectLinks(path);
        return path;
    }
}
