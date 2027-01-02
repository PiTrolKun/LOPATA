using System.IO;
using AIHub.Models;
using AIHub.Services.VisualScenario;

namespace AIHub.Services.CharacterCards;

internal sealed partial class CardEngine(VisualComponents components)
{
    private readonly VisualAdvisor _advisor = new();
    private readonly ImageGenerationResident _artist = new();

    internal string Root => components.Root;
    internal bool ForceCpu { get; set; }
    internal bool Standalone { get; set; }
    internal OutputModelUse AdvisorUse => components.AdvisorUse(VisualComponents.Gemma) with { Role = "character-cards/inspection" };

    internal Task RetireAsync() => Task.WhenAll(_advisor.RetireAsync(), _artist.RetireAsync());

    internal async Task<bool> WarmAsync(bool draw, CancellationToken token)
    {
        using var operation = ComponentAudit.CaptureOperation();
        token.ThrowIfCancellationRequested();
        if (!draw)
        {
            await _artist.RetireAsync();
            if (!components.AdvisorPresent(VisualComponents.Gemma)) return false;
            await PrepareAdvisorAsync(true, token);
            return true;
        }

        await _advisor.RetireAsync();
        const string model = VisualComponents.Realism;
        if (!components.ArtistPresent(model) || Standalone) return false;
        await ApplicationBackgroundOperations.RetireModelsExceptAsync(_artist);
        var cards = await components.PrepareArtistAsync(model, true, false, null, token);
        if (cards is null) return false;
        var id = Guid.NewGuid().ToString("N");
        var folder = ManagedWorkStorage.Current.Job("CharacterCards", id, temporary: true);
        Directory.CreateDirectory(folder);
        var request = new ImageGenerationRequest(id, model, "Wardrobe", 2048, 1152, [1], components.Root, folder)
        {
            EngineSetId = EngineSetSelection.ActiveId
        };
        // Same resident as DrawAsync. Ideogram's warm operation loads weights without rendering a sheet.
        return await new ImageGenerationRuntime(new ImageGenerationNativeWorker(null, _artist))
            .WarmAsync(request, cards, token);
    }

    private async Task<VisualPreparedAdvisor> PrepareAdvisorAsync(bool images, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = await components.PrepareAdvisorAsync(VisualComponents.Gemma, false, null, token)
            ?? throw new BackgroundOperationFailedException("Generation.DownloadRequired");
        return await _advisor.PrepareAsync(path, true, images, token, ForceCpu);
    }

    internal Task<string> DrawViewAsync(CardProject project, int index, string input, string outputFolder,
        int seed, IProgress<int> progress, CancellationToken token, string? description = null, bool fromApprovedFront = false)
    {
        var prompt = index == 1 && fromApprovedFront
            ? CardPrompts.SideFromFront(project)
            : CardPrompts.View(project, index, description);
        return DrawAsync(prompt, [input], 768, 1296, outputFolder, seed, progress, token);
    }

    internal Task<string> DressAsync(CardDressReferences references, string prompt, string outputFolder,
        int seed, IProgress<int> progress, CancellationToken token) =>
        DrawAsync(prompt, references.Images, 2048, 1152, outputFolder, seed, progress, token);

    private async Task<string> DrawAsync(string prompt, string[] references, int width, int height,
        string outputFolder, int seed, IProgress<int> progress, CancellationToken token, bool poseReferences = false,
        OutputModelUse? poseAdvisor = null)
    {
        using var operation = ComponentAudit.CaptureOperation();
        token.ThrowIfCancellationRequested();
        IdeogramReferences.Validate(references, poseReferences);
        const string model = VisualComponents.Realism;
        ImageGenerationSessionStore.EnsureInitialized(outputFolder, Guid.NewGuid().ToString("N"));
        var session = ImageGenerationSessionStore.Load(outputFolder);
        var previous = session.Turns.SingleOrDefault()?.Request;
        var request = new ImageGenerationRequest(session.Id, model, prompt, width, height, [seed], components.Root, outputFolder)
        {
            EngineSetId = previous?.EngineSetId ?? EngineSetSelection.ActiveId,
            SubmittedAt = previous?.SubmittedAt ?? DateTimeOffset.Now,
            ReferenceImages = references,
            PoseReferences = poseReferences
        };
        ImageGenerationCatalog.Validate(request);
        // Each checkpoint owns its own session. Never reuse paths supplied by deserialized session data.
        if (previous is not null && !SameDraw(previous, request))
            throw new BackgroundOperationFailedException("Visual.InvalidProject");

        var cards = await components.PrepareArtistAsync(model, true, false, null, token)
            ?? throw new BackgroundOperationFailedException("Generation.DownloadRequired");
        request = request with
        {
            Metadata = new(ImageGenerationMetadata.Author(null),
                poseAdvisor == null ? "image-generation/character-cards" : "character_3d/stylized")
            {
                AdditionalModels = poseAdvisor == null ? [] : [poseAdvisor],
                ArtistRevision = VisualComponents.ArtistRevision(model, cards)
            }
        };
        var resident = Standalone ? null : _artist;
        await ApplicationBackgroundOperations.RetireModelsExceptAsync(resident);
        var steps = ImageGenerationCatalog.Get(model).Steps;
        var worker = new ImageGenerationNativeWorker(null, resident,
            ideogramProgress: (_, step) => progress.Report(100 * step / steps));
        // The enclosing character operation owns its multi-stage checkpoint.
        var turn = await new ImageGenerationRuntime(worker).RunAsync(request, cards, null, token, recordBackgroundCheckpoint: false);
        var result = turn.Results.Single();
        if ((result.ProcessingError ?? result.ExportError) is { } error)
            throw new BackgroundOperationFailedException(error);
        return ImageGenerationSessionStore.ResultPath(request, result.Index);
    }

    internal static bool SameDraw(ImageGenerationRequest a, ImageGenerationRequest b) =>
        a.Id == b.Id && a.ModelId == b.ModelId && a.Prompt == b.Prompt && a.Width == b.Width && a.Height == b.Height
        && a.Seeds.SequenceEqual(b.Seeds) && a.ReferenceImages.SequenceEqual(b.ReferenceImages, StringComparer.OrdinalIgnoreCase)
        && string.Equals(a.SessionDirectory, b.SessionDirectory, StringComparison.OrdinalIgnoreCase);
}
