using System.IO;
using AIHub.Models;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.SongClip;

internal sealed record SongClipScreenwriterChoice(string Id, string Name, string TimeRu, string TimeEn,
    string FindingRu, string FindingEn)
{
    internal static readonly SongClipScreenwriterChoice[] All =
    [
        new(ManagedModelCatalog.LetItOutArtifactId, "Gemma 4 26B", "33 с", "33 s",
            "Быстрый набросок · однообразное вступление", "Quick draft · less varied opening"),
        new("executor", "Qwen3.6‑27B Q4_K_M", "2 мин 14 с", "2 min 14 s",
            "Точнее по сюжету · меньше связок между сценами", "Follows the story more closely · fewer links between scenes"),
        new(SongClipWaveCut.Id, "Qwen4‑35B‑A3B WaveCut", "1 мин 59 с", "1 min 59 s",
            "Связнее сцены · вольно трактует сюжет", "More cohesive scenes · takes liberties with the story")
    ];

    internal ManagedModelArtifactCard[] Cards(string root) => Id switch
    {
        "executor" => [ManagedModelCatalog.CreateQwen36Executor(root)],
        SongClipWaveCut.Id => SongClipWaveCut.Cards(root),
        _ => [ManagedModelCatalog.CreateLetItOut(root)]
    };

    internal async Task<bool> IsReadyAsync(SongClipAttempt attempt, CancellationToken token)
    {
        if (Id == SongClipWaveCut.Id)
            return Cards(attempt.ModelsRoot).All(card => card.Files.All(file =>
                new FileInfo(RuntimeFileAudit.Contained(card.InstallDirectory, file.RelativePath)) is { Exists: true } info
                && info.Length == file.SizeBytes));
        try
        {
            var request = await SongClipPlannerModel.ResolveAsync(attempt, token, Id);
            return new FileInfo(request.ModelPath).Length == Cards(attempt.ModelsRoot)[0].Files.Single(file => file.IsRequired).SizeBytes;
        }
        catch (FileNotFoundException) { return false; }
    }

    internal static SongClipScreenwriterChoice For(string? id) => All.FirstOrDefault(choice => choice.Id == id) ?? All[0];
}

internal sealed class SongClipScreenwriterModel : IAsyncDisposable
{
    internal const int ReasoningBudget = 1024;
    private SongClipPlannerSession? _planner;
    private SongClipWaveCut? _waveCut;

    internal string? Id { get; private set; }
    internal LlamaGpuIssue? CpuFallback => _planner?.CpuFallback;

    internal async Task WarmAsync(SongClipAttempt attempt, string id, CancellationToken token)
    {
        if (id == Id && (_planner is not null || _waveCut?.Running == true))
        {
            if (_planner is not null) await _planner.WarmAsync(token);
            return;
        }
        await DisposeAsync();
        await ApplicationBackgroundOperations.RetireModelsAsync();
        try
        {
            if (id == SongClipWaveCut.Id)
                _waveCut = await SongClipWaveCut.OpenAsync(attempt.ModelsRoot, token);
            else
            {
                _planner = await SongClipPlannerModel.OpenAsync(attempt, token, id);
                await _planner.WarmAsync(token);
            }
            Id = id;
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    internal Action<string>? Reasoning { get; set; }

    internal Task<VideoStructuredAnswer> GenerateAsync(string system, string body, object schema, int reserve,
        CancellationToken token, bool think = false)
    {
        var maxTokens = think ? reserve + ReasoningBudget : reserve;
        var stream = think ? Reasoning : null;
        return _planner is { } planner ? planner.GenerateAsync(system, body, schema, maxTokens, token, stream, think)
            : (_waveCut ?? throw new InvalidOperationException("SongClip.PlannerModelMissing"))
                .GenerateAsync(system, body, schema, maxTokens, token, stream, think);
    }

    internal Task<SongClipSceneRevision> TranslateAsync(string source, bool toRussian, CancellationToken token) =>
        SongClipScreenwriterTranslation.TranslateAsync(source, toRussian,
            (system, body, schema, reserve, ct) => GenerateAsync(system, body, schema, reserve, ct), token);

    public async ValueTask DisposeAsync()
    {
        if (_planner is { } planner)
        {
            await planner.DisposeAsync();
            _planner = null;
        }
        if (_waveCut is { } waveCut)
        {
            await waveCut.DisposeAsync();
            _waveCut = null;
        }
        Id = null;
    }
}
