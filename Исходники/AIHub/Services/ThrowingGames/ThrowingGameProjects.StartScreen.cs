using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameStartFrame(double X, double Y, double Width, double Height)
{
    internal bool IsValid => X is >= -8 and <= 1 && Y is >= -8 and <= 1
        && Width is > 0 and <= 8 && Height is > 0 and <= 8 && X + Width > 0 && Y + Height > 0;
}

internal sealed record ThrowingGameStartSettings(ThrowingGameStartFrame? Frame, bool LockProportions,
    string? Logo, string?[] Links)
{
    internal const int LinkCount = 6;
    internal const int MaxLinkLabelLength = 48;
    internal static ThrowingGameStartSettings Default => new(null, true, null, new string?[LinkCount]);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string?[]? LinkLabels { get; init; }

    internal static bool ValidLinkLabel(string? label) => label is null ||
        label.Length is > 0 and <= MaxLinkLabelLength && !string.IsNullOrWhiteSpace(label) && !label.Any(char.IsControl);

    internal static bool TryGetLink(string text, [NotNullWhen(true)] out Uri? address)
    {
        address = null;
        if (text.Length > 2048 || text.Any(char.IsControl) ||
            !Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            string.IsNullOrEmpty(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo)) return false;
        address = uri;
        return true;
    }

    internal bool IsValid => (Frame is null || Frame.IsValid)
        && (Logo is null || Regex.IsMatch(Logo, ThrowingGameProjects.StartImagePattern))
        && Links is { Length: LinkCount } && Links.All(link => link is null || TryGetLink(link, out _))
        && (LinkLabels is null || LinkLabels.Length == LinkCount && LinkLabels.All(ValidLinkLabel));
}

internal sealed record ThrowingGameScore(string Player, long Score);

internal sealed record ThrowingGameRanking(string Player, ThrowingGameScore[] Scores)
{
    internal const int MaxNameLength = 48;
    internal static string WindowsName => ValidName(Environment.UserName.Trim()) ? Environment.UserName.Trim() : "Player";
    internal static bool ValidName(string? name) => name is { Length: > 0 and <= MaxNameLength }
        && !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl);

    internal static IReadOnlyList<ThrowingGameScore> Leaders { get; } = Array.AsReadOnly<ThrowingGameScore>(
        [new("ЛОПАТА", 999999), new("Кодекс", 999998), new("Кот из за угла", 666666)]);

    internal IEnumerable<ThrowingGameScore> OrderedScores => Leaders.Concat(Scores.OrderByDescending(row => row.Score));
    internal bool IsValid => ValidName(Player)
        && Scores is not null && Scores.All(row => row is not null && ValidName(row.Player) && row.Score >= 0);
}

internal sealed partial class ThrowingGameProjects
{
    internal const string StartImagePattern = @"\A[0-9a-f]{64}\.(png|jpg|bmp|tif|gif)\z";
    private const string StartKey = "startScreen";
    private const string StartImages = "start-images";

    internal ThrowingGameStartSettings LoadStartScreen(string projectId) => ReadStartScreen(Load(projectId));

    private static ThrowingGameStartSettings ReadStartScreen(ThrowingGameProject project)
    {
        if (project.Scene[StartKey] is not { } settings) return ThrowingGameStartSettings.Default;
        return settings.Deserialize<ThrowingGameStartSettings>(Json) is { IsValid: true } value
            ? value : throw new InvalidDataException("ThrowingGames.StartScreen.ReadFailed");
    }

    internal ThrowingGameStartSettings ChangeStartScreen(string projectId,
        Func<ThrowingGameStartSettings, ThrowingGameStartSettings> change, string? logoSource = null) =>
        WithStartProject(projectId, manifest =>
        {
            var project = ReadProject(projectId, manifest);
            var value = change(ReadStartScreen(project));
            if (!value.IsValid) throw new InvalidDataException("ThrowingGames.StartScreen.SaveFailed");
            if (logoSource is not null) value = value with { Logo = StoreWorldImage(manifest, logoSource, StartImages) };
            var updated = project with { Scene = (JsonObject)project.Scene.DeepClone() };
            updated.Scene[StartKey] = JsonSerializer.SerializeToNode(value, Json);
            SaveManifest(manifest, updated, overwrite: true);
            return value;
        });

    internal string? StartLogoPath(string projectId, ThrowingGameStartSettings settings)
    {
        if (settings.Logo is null) return null;
        if (!Regex.IsMatch(settings.Logo, StartImagePattern)) throw new InvalidDataException();
        var path = WorldImagePath(FindProjectFile(storage ?? ManagedWorkStorage.Current, projectId), StartImages, settings.Logo);
        SafeUpdatePath.RejectLinks(path);
        return path;
    }

    internal ThrowingGameRanking LoadRanking(string projectId) =>
        ReadRanking(RankingPath(FindProjectFile(storage ?? ManagedWorkStorage.Current, projectId)));

    internal ThrowingGameRanking RenamePlayer(string projectId, string name) =>
        ChangeRanking(projectId, value => value with { Player = name.Trim() });

    internal void RecordGameScore(string projectId, string player, long score) =>
        ChangeRanking(projectId, value => value with { Scores = [.. value.Scores, new(player, score)] });

    internal string? ExportRankingDirectory { get; init; }

    private string RankingPath(string manifest)
    {
        var projectDirectory = Path.GetDirectoryName(manifest)!;
        var path = ExportRankingDirectory is { } folder
            ? Path.Combine(folder, Path.GetFileName(projectDirectory) + ".json")
            : Path.Combine(projectDirectory, "local-ranking.json");
        SafeUpdatePath.RejectLinks(path);
        return path;
    }

    private static ThrowingGameRanking ReadRanking(string path)
    {
        using var input = OpenCollisionDocument(path);
        if (input is null) return new(ThrowingGameRanking.WindowsName, []);
        return JsonSerializer.Deserialize<ThrowingGameRanking>(input, Json) is { IsValid: true } ranking
            ? ranking : throw new InvalidDataException("ThrowingGames.StartScreen.RankingFailed");
    }

    private ThrowingGameRanking ChangeRanking(string projectId, Func<ThrowingGameRanking, ThrowingGameRanking> change) =>
        WithStartProject(projectId, manifest =>
        {
            var path = RankingPath(manifest);
            var ranking = change(ReadRanking(path));
            if (!ranking.IsValid) throw new InvalidDataException("ThrowingGames.StartScreen.RankingFailed");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            WriteAtomic(path, file => JsonSerializer.Serialize(file, ranking, Json), overwrite: true);
            return ranking;
        });

    private T WithStartProject<T>(string projectId, Func<string, T> action)
    {
        var manifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, projectId);
        using var mutex = new Mutex(false, @"Local\LOPATA-ThrowingGameProject-" + projectId);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException("ThrowingGames.StartScreen.SaveFailed");
        }
        catch (AbandonedMutexException) { /* Windows transferred ownership. */ }
        try { return action(manifest); }
        finally { mutex.ReleaseMutex(); }
    }
}
