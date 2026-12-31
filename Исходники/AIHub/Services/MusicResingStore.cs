using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services;

internal sealed record MusicResingSource(string JobId, int Variant);
internal sealed record MusicResingCandidate(int Seed)
{
    public string? DraftReceipt { get; init; }
    public string? RenderReceipt { get; init; }
    public string? RenderHash { get; init; }
    public MusicFlashAssets? FlashAssets { get; init; }
    public MusicStemReceipt? Stems { get; init; }
    public string? AudioHash { get; init; }
    public string? Hardware { get; init; }
    public string? RuntimePack { get; init; }
}

internal sealed record MusicResingDraft(string Id, MusicResingSource Source, MusicResingSpan Span,
    string Lyrics, MusicFtwPrompt Prompt, double? Guidance, MusicResingCandidate[] Candidates)
{
    public string? SourceSha256 { get; init; }
    public bool PreferVulkan { get; init; }
    public MusicStemReceipt? SourceStems { get; init; }
    // A device can become unavailable between two candidates. Keep the prior candidate and its source.
    public MusicStemReceipt? ClassicSourceStems { get; init; }
    internal MusicStemReceipt? SourceFor(MusicStemReceipt candidate) =>
        MusicSeparationRuntime.Classic(candidate) && ClassicSourceStems is not null ? ClassicSourceStems : SourceStems;
    public string? ResultJobId { get; init; }
    public int? ChosenCandidate { get; init; }
}

internal sealed class MusicResingStore(MusicGenerationJobs jobs)
{
    private static readonly JsonSerializerOptions Options = new() { IncludeFields = false };

    internal MusicResingDraft Create(MusicResingSource source, MusicResingSpan span, string lyrics,
        MusicFtwPrompt prompt, double? guidance, int count, int? seed, bool preferVulkan = false)
    {
        if (count is < 1 or > 3 || seed is < 1 or > int.MaxValue - 3)
            throw new InvalidDataException("Music.Resing.RangeInvalid");
        var draft = new MusicResingDraft(Guid.NewGuid().ToString("N"), source, span, lyrics, prompt, guidance,
            Enumerable.Range(0, count).Select(i => new MusicResingCandidate(seed is { } value
                ? value + i : RandomNumberGenerator.GetInt32(1, int.MaxValue))).ToArray()) { PreferVulkan = preferVulkan };
        Save(draft);
        WriteJson(Path.Combine(SourceFolder(source), "latest.json"), draft.Id);
        return draft;
    }

    internal MusicResingDraft? Latest(MusicResingSource source)
    {
        var path = Path.Combine(SourceFolder(source), "latest.json");
        if (!File.Exists(path)) return null;
        var id = JsonSerializer.Deserialize<string>(File.ReadAllText(path), Options);
        return id is null ? null : Load(source, id);
    }

    internal MusicResingDraft Load(MusicResingSource source, string id)
    {
        var draft = JsonSerializer.Deserialize<MusicResingDraft>(File.ReadAllText(Path.Combine(Folder(source, id), "draft.json")), Options);
        if (draft is null || draft.Id != id || draft.Source != source)
            throw new InvalidDataException("Music.Resing.DraftIncomplete");
        Validate(draft);
        return draft;
    }

    internal void Save(MusicResingDraft draft)
    {
        Validate(draft);
        WriteJson(Path.Combine(Folder(draft.Source, draft.Id), "draft.json"), draft);
    }

    internal string Folder(MusicResingSource source, string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("Music.Resing.DraftIncomplete");
        var folder = Path.Combine(SourceFolder(source), id);
        SafeUpdatePath.RejectLinks(folder);
        return folder;
    }

    internal string CandidateAudio(MusicResingDraft draft, int index) =>
        Path.Combine(Folder(draft.Source, draft.Id), $"candidate-{index}.wav");

    private string SourceFolder(MusicResingSource source)
    {
        if (source.Variant is < 0 or > 7) throw new InvalidDataException("Music.Resing.NoRecipe");
        var folder = Path.Combine(jobs.Folder(source.JobId), "resing", source.Variant.ToString(CultureInfo.InvariantCulture));
        SafeUpdatePath.RejectLinks(folder);
        return folder;
    }

    private static void Validate(MusicResingDraft draft)
    {
        draft.Span.Validate(Math.Max(MusicFtwCatalog.MaximumSeconds, MusicFlashCatalog.MaximumDuration) + 0.05);
        if (draft.Candidates is not { Length: >= 1 and <= 3 }
            || draft.Candidates.Any(candidate => candidate is null || candidate.Seed <= 0)
            || draft.Lyrics is not { Length: > 0 and <= 262144 } || draft.Prompt is null
            || draft.Guidance is { } guidance && (!double.IsFinite(guidance) || guidance is < 1 or > 5)
            || (draft.ResultJobId is null) != (draft.ChosenCandidate is null)
            || draft.ResultJobId is { } id && (!Guid.TryParseExact(id, "N", out _) ||
                draft.ChosenCandidate is not { } index || index < 0 || index >= draft.Candidates.Length))
            throw new InvalidDataException("Music.Resing.DraftIncomplete");
        foreach (var candidate in draft.Candidates) candidate.FlashAssets?.Validate();
    }

    private static void WriteJson<T>(string path, T data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        SafeUpdatePath.RejectLinks(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, data, Options);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }
}
