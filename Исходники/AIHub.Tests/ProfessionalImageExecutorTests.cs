using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.VisualScenario;
using SkiaSharp;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class ProfessionalImageExecutorTests
{
    [TestMethod]
    public void FitKeepsSupportedGridAndProfileLimit()
    {
        Assert.AreEqual((1024, 768), ProfessionalImageExecutor.Fit(VisualComponents.Base, 1040, 790));
        Assert.AreEqual((2048, 1024), ProfessionalImageExecutor.Fit(VisualComponents.Base, 4000, 2000));
        Assert.AreEqual((1040, 784), ProfessionalImageExecutor.Fit(VisualComponents.Realism, 1040, 784));
        Assert.AreEqual((4096, 4096), ProfessionalImageExecutor.Fit(VisualComponents.Realism, 8192, 8192));
        Assert.AreEqual((8192, 2048), ProfessionalImageExecutor.Fit(VisualComponents.Realism, 8192, 2048));
        Assert.ThrowsExactly<ArgumentException>(() => ProfessionalImageExecutor.Fit("z-image", 1024, 1024));
    }

    [TestMethod]
    public async Task RealismAcceptsTwoDirectImagesForCreationAndPreservesTheEditedCanvasAndHistory()
    {
        using var stand = new ExecutorStand();
        var model = ImageGenerationCatalog.Get(VisualComponents.Realism);
        var cards = ImageGenerationCatalog.CreateCards(stand.Project.Folder)
            .Where(card => model.Components.Contains(card.ModelArtifactId)).ToArray();
        var first = Path.Combine(stand.Project.Folder, "object.png");
        var second = Path.Combine(stand.Project.Folder, "appearance.png");
        WriteRaster(first, 72, 48, SKColors.Blue);
        WriteRaster(second, 96, 80, SKColors.Gold);
        var create = new ProfessionalImageJob(Guid.NewGuid().ToString("N"), stand.Project.Id, stand.Project.Folder,
            ProfessionalImageOperation.Generate, model.Id, "A green desk", 272, 256, 27, [first, second],
            EngineSetId: "002", SubmittedAt: DateTimeOffset.UtcNow, ApplyOnCompletion: true);
        stand.Worker.PauseFirstAttempt = true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var work = stand.Executor.RunAsync(create, cards, null, timeout.Token);
        await stand.Worker.Started.Task.WaitAsync(timeout.Token);
        await stand.Controller.PauseAsync().WaitAsync(timeout.Token);
        Assert.AreEqual(BackgroundOperationPhase.Paused, stand.Controller.State!.Phase);
        Assert.AreEqual(model.Id, stand.Controller.State.Input.Deserialize<ProfessionalImageJob>()?.ModelId);
        await stand.Controller.ResumeAsync(timeout.Token);
        var generated = await work.WaitAsync(timeout.Token);
        Assert.IsNotNull(generated.Request);
        Assert.IsNull(generated.Request.Initialization);
        CollectionAssert.AreEqual(new[] { first, second }, generated.Request.ReferenceImages);
        Assert.AreEqual(cards.Single(c => c.Files.Any(f => f.Purpose == "model")).Revision,
            generated.Request.Metadata?.ArtistRevision);
        var project = stand.Store.Open(stand.Project.Folder);
        var source = project.CurrentVersion!;
        Assert.AreEqual((272, 256), (source.Width, source.Height));
        stand.Store.AddPin(project, new(3, 3, 1, 1), "Keep this pixel");
        stand.Worker.OutputColor = SKColors.Green;
        var edit = stand.Job(source, second, new(2, 2, 16, 16)) with
        {
            ModelId = model.Id, Width = 272, ApplyOnCompletion = true, BasisAtSubmissionId = source.Id
        };
        var result = await stand.Executor.RunAsync(edit, cards, null, default);
        Assert.IsNotNull(result.Request);
        CollectionAssert.AreEqual(new[] { stand.Store.GetAssetPath(project, source), second }, result.Request.ReferenceImages);
        Assert.IsNull(result.Request.Initialization);
        Assert.IsNotNull(result.Candidate);
        var facts = result.Candidate.Provenance;
        Assert.AreEqual("ComfyUI", facts.Provider);
        Assert.AreEqual("source", facts.Parameters["referenceRole/0"]);
        Assert.AreEqual("appearance", facts.Parameters["referenceRole/1"]);
        var reopened = stand.Store.Open(project.Folder);
        var version = reopened.CurrentVersion!;
        using var bitmap = SKBitmap.Decode(stand.Store.GetAssetPath(reopened, version));
        Assert.AreEqual(SKColors.Coral, bitmap.GetPixel(0, 0));
        Assert.AreEqual(SKColors.Coral, bitmap.GetPixel(3, 3));
        Assert.AreEqual(SKColors.Green, bitmap.GetPixel(4, 4));
        var output = Path.Combine(Path.GetDirectoryName(reopened.Folder)!, "export.png");
        ProfessionalImageExport.Write(stand.Store, reopened, version, output, null);
        var lineage = PngTextMetadata.Read(output)["LOPATA"];
        StringAssert.Contains(lineage, cards.Single(c => c.Files.Any(f => f.Purpose == "accelerator")).Revision);
        StringAssert.Contains(lineage, "ComfyUI");
        Assert.IsFalse(lineage.Contains("appearance.png", StringComparison.Ordinal));
        await stand.Executor.RunAsync(edit, cards, null, default);
        Assert.AreEqual(3, stand.Worker.Calls);
    }

    [TestMethod]
    [DataRow(true, "ProfessionalImage.IdeogramOpaque")]
    [DataRow(false, "ProfessionalImage.IdeogramReferences")]
    public async Task RealismRejectsUnsupportedProfessionalInputsBeforeGeneration(bool alpha, string expected)
    {
        using var stand = new ExecutorStand();
        var reference = stand.ImportReference();
        var job = stand.Job(stand.ImportSource(), reference) with
        {
            ModelId = VisualComponents.Realism, WithoutBackground = alpha,
            ReferenceImages = alpha ? [reference] : [reference, reference], ReferenceRoles = null
        };
        var error = await Assert.ThrowsExactlyAsync<BackgroundOperationFailedException>(() =>
            stand.Executor.RunAsync(job, stand.Cards, null, default));
        Assert.AreEqual(expected, error.Message);
        Assert.AreEqual(0, stand.Worker.Calls);
    }

    [TestMethod]
    public async Task WithoutBackgroundRequestsNativeAlphaAndPublishesAnIndependentCandidate()
    {
        using var stand = new ExecutorStand();
        var source = stand.ImportSource();
        stand.Worker.TransparentBorder = true;
        var job = stand.Job(source, stand.ImportReference()) with { WithoutBackground = true };

        var result = await stand.Executor.RunAsync(job, stand.Cards, null, default);

        Assert.IsNotNull(result.Candidate);
        Assert.IsTrue(result.Candidate.TransparentLayer);
        Assert.IsNotNull(result.Request);
        StringAssert.StartsWith(result.Request.Prompt, "This is an RGBA image with transparency.");
        StringAssert.Contains(result.Request.Prompt, job.Prompt);
        Assert.AreEqual("true", result.Candidate.Provenance.Parameters["withoutBackground"]);
        Assert.AreEqual(source.Id, stand.Store.Open(stand.Project.Folder, makeCurrent: false).CurrentVersionId);
    }

    [TestMethod]
    public async Task SceneObjectFitsOffCenterAreaWithoutSendingSourceToWorker()
    {
        using var stand = new ExecutorStand();
        var source = stand.ImportSource();
        var area = new ProfessionalImageRegion(6, 1, 6, 8);
        stand.Worker.TransparentBorder = true;
        var job = new ProfessionalImageJob(Guid.NewGuid().ToString("N"), stand.Project.Id, stand.Project.Folder,
            ProfessionalImageOperation.Edit, VisualComponents.Turbo, "A coral ceramic vase", 256, 256, 29, [],
            EngineSetId: "002", SourceVersionId: source.Id, Restriction: area, SubmittedAt: DateTimeOffset.UtcNow,
            EditorPreset: "PlaceOverlay", WithoutBackground: true, FitSceneObjectToArea: true);

        var result = await stand.Executor.RunAsync(job, stand.Cards, null, default);

        Assert.IsNotNull(result.Request);
        Assert.HasCount(0, result.Request.ReferenceImages);
        var reopened = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        Assert.AreEqual(source.Id, reopened.CurrentVersionId);
        var candidate = reopened.Candidates.Single();
        Assert.AreEqual(job.Id, candidate.Id);
        Assert.AreEqual(source.Id, candidate.SourceVersionId);
        Assert.AreEqual(area, candidate.AllowedRegion);
        Assert.AreEqual((area.Width, area.Height), (candidate.Width, candidate.Height));
        Assert.IsTrue(candidate.TransparentLayer);
        using var crop = SKBitmap.Decode(stand.Store.GetAssetPath(reopened, candidate));
        Assert.AreEqual((byte)0, crop.GetPixel(0, 4).Alpha);
        Assert.AreEqual(SKColors.Coral, crop.GetPixel(1, 4));
        Assert.AreEqual(SKColors.Coral, crop.GetPixel(4, 4));
        Assert.AreEqual((byte)0, crop.GetPixel(5, 4).Alpha);

        var preview = stand.Store.PreviewAcceptance(reopened, candidate);
        Assert.AreEqual((source.Width, source.Height), (preview.Bitmap.PixelWidth, preview.Bitmap.PixelHeight));
        Assert.AreEqual(32, preview.ChangedPixels);
        var stride = source.Width * 4;
        var pixels = new byte[stride * source.Height];
        preview.Bitmap.CopyPixels(pixels, stride, 0);
        for (var y = 0; y < source.Height; y++)
            for (var x = 0; x < source.Width; x++)
            {
                var offset = y * stride + x * 4;
                var color = new SKColor(pixels[offset + 2], pixels[offset + 1], pixels[offset], pixels[offset + 3]);
                var expected = x is >= 7 and < 11 && y is >= 1 and < 9 ? SKColors.Coral : SKColors.CadetBlue;
                Assert.AreEqual(expected, color, $"Unexpected preview color at ({x}, {y})");
            }

        var applied = stand.Store.Accept(reopened, candidate);
        var layers = ProfessionalImageStore.LayersFor(applied);
        Assert.HasCount(2, layers);
        Assert.AreEqual(ProfessionalImageStore.LayersFor(source).Single(), layers[1]);
        var added = stand.Store.ReadMoveLayers(reopened, applied).FirstVisible;
        Assert.IsNotNull(added);
        Assert.AreEqual(layers[0], added.Layer);
        Assert.AreEqual(new ProfessionalImageRegion(7, 1, 4, 8), added.Content);
        Assert.IsNull(added.Replace);

        var repeated = await stand.Executor.RunAsync(job, stand.Cards, null, default);
        Assert.AreEqual(candidate.Id, repeated.Candidate?.Id);
        Assert.AreEqual(1, stand.Worker.Calls);
        var afterRetry = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        Assert.HasCount(1, afterRetry.Candidates);
        Assert.AreEqual(applied.Id, afterRetry.CurrentVersionId);
    }

    [TestMethod]
    public async Task ToolResultAppliesOnceAndNeverOverwritesAnUpdatedBasis()
    {
        using var stand = new ExecutorStand();
        var source = stand.ImportSource();
        var reference = stand.ImportReference();
        var job = stand.Job(source, reference, new(1, 1, 5, 6)) with
        {
            ApplyOnCompletion = true, BasisAtSubmissionId = source.Id
        };
        await stand.Executor.RunAsync(job, stand.Cards, null, default);
        var applied = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        Assert.AreEqual(job.Id, applied.CurrentVersion?.CandidateId);
        Assert.AreEqual(source.Id, applied.CurrentVersion?.ParentId);
        Assert.HasCount(1, applied.Candidates);

        stand.Store.Undo(applied);
        await stand.Executor.RunAsync(job, stand.Cards, null, default);
        var undone = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        Assert.AreEqual(source.Id, undone.CurrentVersionId);
        Assert.HasCount(2, undone.Versions);
        Assert.AreEqual(1, stand.Worker.Calls);

        var current = stand.Store.Import(undone, stand.Store.GetAssetPath(undone, source));
        var stale = job with { Id = Guid.NewGuid().ToString("N") };
        await stand.Executor.RunAsync(stale, stand.Cards, null, default);
        var unchanged = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        Assert.AreEqual(current.Id, unchanged.CurrentVersionId);
        Assert.HasCount(2, unchanged.Candidates);
        Assert.HasCount(3, unchanged.Versions);

        var create = job with
        {
            Id = Guid.NewGuid().ToString("N"), Operation = ProfessionalImageOperation.Generate, SourceVersionId = null,
            BasisAtSubmissionId = current.Id, Restriction = null, ReferenceImages = [], ReferenceRoles = []
        };
        await stand.Executor.RunAsync(create, stand.Cards, null, default);
        var newFrame = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        Assert.AreEqual(create.Id, newFrame.CurrentVersion?.CandidateId);
        Assert.IsNull(newFrame.CurrentVersion?.ParentId);
        Assert.AreEqual(current.Id, stand.Store.Undo(newFrame)?.Id);
    }

    [TestMethod]
    public async Task EditUsesSavedSourceRoleAndAttachesOneCandidateWithActualReceipt()
    {
        using var stand = new ExecutorStand();
        var source = stand.ImportSource();
        var reference = stand.ImportReference();
        var restriction = new ProfessionalImageRegion(1, 1, 5, 6);
        var job = stand.Job(source, reference, restriction);
        var result = await stand.Executor.RunAsync(job, stand.Cards, null, default);
        Assert.IsNotNull(result.Request);

        var reopened = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        Assert.AreEqual(source.Id, reopened.CurrentVersionId);
        var candidate = reopened.Candidates.Single();
        Assert.AreEqual(job.Id, candidate.Id);
        Assert.AreEqual(source.Id, candidate.SourceVersionId);
        Assert.AreEqual(restriction, candidate.AllowedRegion);
        Assert.AreEqual((source.Width, source.Height), (candidate.Width, candidate.Height));
        Assert.AreEqual("002", candidate.Provenance.EngineSet);
        Assert.AreEqual("synthetic-engine-revision", candidate.Provenance.EngineRevision);
        Assert.AreEqual("synthetic-model-revision", candidate.Provenance.ModelRevision);
        Assert.AreEqual("synthetic-weight-sha256", candidate.Provenance.Components["synthetic-diffusion/weights.gguf"]);
        Assert.AreEqual("Change the jacket", candidate.Provenance.Parameters["originalPrompt"]);
        Assert.AreEqual(job.Prompt, candidate.Provenance.Prompt);
        Assert.AreEqual("source", candidate.Provenance.Parameters["referenceRole/0"]);
        Assert.AreEqual("appearance", candidate.Provenance.Parameters["referenceRole/1"]);
        Assert.AreEqual(job.Seed, candidate.Provenance.Seed);
        Assert.AreEqual(stand.Store.GetAssetPath(reopened, source), result.Request.ReferenceImages[0]);
        Assert.AreEqual(reference, result.Request.ReferenceImages[1]);
        Assert.IsFalse(Path.IsPathFullyQualified(candidate.Provenance.References[1]));
        Assert.AreEqual(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(reference))),
            candidate.Provenance.Parameters["referenceSha256/1"]);
        Assert.AreEqual(job.Id, stand.Controller.State!.Id);
        Assert.AreEqual(job.Id, stand.Controller.State.Checkpoint!.Value.GetProperty("CandidateId").GetString());
        Assert.AreEqual(BackgroundOperationPhase.Completed, stand.Controller.State.Phase);

        var repeated = await stand.Executor.RunAsync(job, stand.Cards, null, default);
        Assert.IsNotNull(repeated.Candidate);
        Assert.AreEqual(candidate.Id, repeated.Candidate.Id);
        Assert.AreEqual(1, stand.Worker.Calls);
        Assert.HasCount(1, stand.Store.Open(stand.Project.Folder, makeCurrent: false).Candidates);
    }

    [TestMethod]
    public async Task ExpandedEditConditionsOnThePlacedSourceAndAttachesTheExactCanvas()
    {
        using var stand = new ExecutorStand();
        var source = stand.ImportSource();
        var sourceSelection = new ProfessionalImageRegion(-3, 7, 11, 12);
        var expansion = ProfessionalImageExpansion.FromSelection(source.Width, source.Height, sourceSelection)!;
        var restriction = expansion.Place(sourceSelection);
        var job = stand.Job(source, stand.ImportReference(), restriction) with { Expansion = expansion };

        var result = await stand.Executor.RunAsync(job, stand.Cards, null, default);
        Assert.IsNotNull(result.Candidate);
        Assert.IsNotNull(result.Request);
        var reopened = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        Assert.AreEqual(source.Id, reopened.CurrentVersionId);
        Assert.AreEqual((3, 0), (expansion.SourceX, expansion.SourceY));
        Assert.AreEqual((16, 19), (result.Candidate.Width, result.Candidate.Height));
        Assert.AreEqual(restriction, result.Candidate.AllowedRegion);
        Assert.AreEqual(source.Asset.Sha256, result.Candidate.Provenance.Parameters["sourceAssetSha256"]);
        Assert.AreEqual(source.Id, result.Candidate.Provenance.Parameters["sourceVersionId"]);
        using var conditioning = SKBitmap.Decode(result.Request.ReferenceImages[0]);
        Assert.AreEqual((16, 19), (conditioning.Width, conditioning.Height));
        Assert.AreEqual(SKColors.CadetBlue, conditioning.GetPixel(3, 0));
        Assert.AreEqual(SKColors.CadetBlue, conditioning.GetPixel(15, 10));
        Assert.AreNotEqual(SKColors.CadetBlue, conditioning.GetPixel(2, 0));
        Assert.AreNotEqual(SKColors.CadetBlue, conditioning.GetPixel(15, 11));
        Assert.AreNotEqual(stand.Store.GetAssetPath(reopened, source), result.Request.ReferenceImages[0]);

        var repeated = await stand.Executor.RunAsync(job, stand.Cards, null, default);
        Assert.IsNotNull(repeated.Request);
        Assert.AreEqual(result.Request.ReferenceImages[0], repeated.Request.ReferenceImages[0]);
        Assert.IsNotNull(repeated.Candidate);
        Assert.AreEqual(result.Candidate.Id, repeated.Candidate.Id);
        Assert.AreEqual(1, stand.Worker.Calls);
    }

    [TestMethod]
    public async Task RestoringAnObjectMoveResumesAndAppliesBackgroundOnlyToTheExactSourceMask()
    {
        using var stand = new ExecutorStand();
        stand.Worker.PauseFirstAttempt = true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var objectPixels = new Dictionary<(int X, int Y), SKColor>
        {
            [(1, 1)] = SKColors.ForestGreen,
            [(2, 1)] = SKColors.Salmon,
            [(1, 2)] = SKColors.BlueViolet
        };
        var source = stand.ImportSource(bitmap =>
        {
            foreach (var (point, color) in objectPixels) bitmap.SetPixel(point.X, point.Y, color);
            bitmap.SetPixel(2, 2, SKColors.Goldenrod);
            bitmap.SetPixel(8, 6, SKColors.Crimson);
        });
        var selection = stand.Store.SaveMask(stand.Project, source.Width, source.Height,
            LayerMask.Build(source.Width * source.Height, bits =>
            {
                foreach (var (x, y) in objectPixels.Keys) bits[y * source.Width + x] = true;
            }));
        // Both pins are inside bounding rectangles of the move, but outside the actual masks.
        stand.Store.AddPin(stand.Project, new(2, 2, 1, 1));
        stand.Store.AddPin(stand.Project, new(8, 6, 1, 1));
        var move = new ProfessionalImageMove(selection, new(7, 5, 2, 2), "Restored object move", "sam", "2.1");
        var job = stand.MoveJob(source, move);
        var work = stand.Executor.RunAsync(job, stand.Cards, null, timeout.Token);
        await stand.Worker.Started.Task.WaitAsync(timeout.Token);
        await stand.Controller.PauseAsync().WaitAsync(timeout.Token);
        Assert.AreEqual(BackgroundOperationPhase.Paused, stand.Controller.State!.Phase);
        Assert.AreEqual(move, stand.Controller.State.Input.Deserialize<ProfessionalImageJob>()?.ObjectMove);
        Assert.HasCount(1, stand.Controller.State.Checkpoint!.Value.GetProperty("ReferenceHashes").EnumerateArray().ToArray());
        var paused = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        Assert.AreEqual(source.Id, paused.CurrentVersionId);
        Assert.HasCount(1, paused.Versions);
        Assert.HasCount(0, paused.Candidates);

        await stand.Controller.ResumeAsync(timeout.Token);
        var result = await work.WaitAsync(timeout.Token);
        Assert.IsNull(result.Candidate);
        Assert.AreEqual(job.Id, result.MovedVersion?.Id);
        Assert.IsNotNull(result.Request);
        var reopened = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        Assert.HasCount(2, reopened.Versions);
        Assert.HasCount(0, reopened.Candidates);
        Assert.AreEqual(job.Id, reopened.CurrentVersionId);
        var committed = reopened.CurrentVersion!;
        Assert.AreEqual(source.Id, committed.ParentId);
        Assert.AreEqual(move.VersionName, committed.Name);
        Assert.AreEqual(6, committed.ChangedPixels);
        Assert.AreEqual(job.ModelId, committed.Provenance?.ModelId);
        Assert.AreEqual("synthetic-model-revision", committed.Provenance?.ModelRevision);
        Assert.AreEqual("move-object", committed.Provenance?.Operation);

        using var original = SKBitmap.Decode(stand.Store.GetAssetPath(reopened, source));
        using var marked = SKBitmap.Decode(result.Request.ReferenceImages.Single());
        using var resolved = SKBitmap.Decode(stand.Store.GetAssetPath(reopened, committed));
        Assert.AreEqual((original.Width, original.Height), (resolved.Width, resolved.Height));
        Assert.AreEqual((original.Width, original.Height), (marked.Width, marked.Height));
        for (var y = 0; y < original.Height; y++)
            for (var x = 0; x < original.Width; x++)
            {
                var removed = objectPixels.ContainsKey((x, y));
                var sourcePixel = original.GetPixel(x, y);
                Assert.AreEqual(removed ? SKColors.Magenta : sourcePixel, marked.GetPixel(x, y), $"Conditioning pixel {x}, {y}");
                var expected = objectPixels.TryGetValue((x - 6, y - 4), out var movedColor)
                    ? movedColor : removed ? SKColors.Coral : sourcePixel;
                Assert.AreEqual(expected, resolved.GetPixel(x, y), $"Committed pixel {x}, {y}");
            }
        Assert.AreEqual(BackgroundOperationPhase.Completed, stand.Controller.State!.Phase);
        Assert.AreEqual(job.Id, stand.Controller.State.Checkpoint!.Value.GetProperty("MovedVersionId").GetString());
        var repeated = await stand.Executor.RunAsync(job, stand.Cards, null, timeout.Token);
        Assert.AreEqual(job.Id, repeated.MovedVersion?.Id);
        Assert.AreEqual(2, stand.Worker.Calls);
        Assert.HasCount(2, stand.Store.Open(stand.Project.Folder, makeCurrent: false).Versions);
    }

    [TestMethod]
    public async Task RepeatedMaskColorFailsWithoutSavingAnObjectMove()
    {
        using var stand = new ExecutorStand();
        stand.Worker.OutputColor = SKColors.Magenta;
        var source = stand.ImportSource();
        var job = stand.MoveJob(source, new(new(1, 1, 2, 2), new(8, 6, 2, 2), "Invalid move"));
        var error = await Assert.ThrowsExactlyAsync<BackgroundOperationFailedException>(() =>
            stand.Executor.RunAsync(job, stand.Cards, null, default));
        Assert.AreEqual("ProfessionalImage.MoveObjectFillFailed", error.Message);
        Assert.AreEqual(1, stand.Worker.Calls);
        var reopened = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        Assert.AreEqual(source.Id, reopened.CurrentVersionId);
        Assert.HasCount(1, reopened.Versions);
        Assert.HasCount(0, reopened.Candidates);
        Assert.AreEqual(BackgroundOperationPhase.Failed, stand.Controller.State!.Phase);
    }

    [TestMethod]
    public async Task ExpandedEditRejectsCanvasGeometryUnrelatedToTheSelectionBeforeGeneration()
    {
        using var stand = new ExecutorStand();
        var source = stand.ImportSource();
        var restriction = new ProfessionalImageRegion(4, 3, 6, 5);
        var job = stand.Job(source, stand.ImportReference(), restriction) with { Expansion = new(16, 19, 3, 0) };

        var error = await Assert.ThrowsExactlyAsync<BackgroundOperationFailedException>(() =>
            stand.Executor.RunAsync(job, stand.Cards, null, default));
        Assert.AreEqual("Generation.InvalidInput", error.Message);
        Assert.AreEqual(0, stand.Worker.Calls);
        Assert.HasCount(0, stand.Store.Open(stand.Project.Folder, makeCurrent: false).Candidates);
    }

    [TestMethod]
    public async Task ResumingWithChangedReferenceStopsBeforeCallingTheWorkerAgain()
    {
        using var stand = new ExecutorStand();
        stand.Worker.PauseFirstAttempt = true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var source = stand.ImportSource();
        var reference = stand.ImportReference();
        var job = stand.Job(source, reference);
        var work = stand.Executor.RunAsync(job, stand.Cards, null, timeout.Token);
        await stand.Worker.Started.Task.WaitAsync(timeout.Token);
        await stand.Controller.PauseAsync().WaitAsync(timeout.Token);
        Assert.AreEqual(BackgroundOperationPhase.Paused, stand.Controller.State!.Phase);
        Assert.HasCount(2, stand.Controller.State.Checkpoint!.Value.GetProperty("ReferenceHashes").EnumerateArray().ToArray());
        WriteRaster(reference, 12, 10, SKColors.Coral);

        await stand.Controller.ResumeAsync(timeout.Token);
        var error = await Assert.ThrowsExactlyAsync<BackgroundOperationFailedException>(() => work);
        Assert.AreEqual("Generation.ReferenceChanged", error.Message);
        Assert.AreEqual(1, stand.Worker.Calls);
        var reopened = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        Assert.AreEqual(source.Id, reopened.CurrentVersionId);
        Assert.HasCount(0, reopened.Candidates);
    }

    [TestMethod]
    public async Task RestoreRejectsAnOperationWhoseIdentityDoesNotMatchTheSavedInput()
    {
        using var stand = new ExecutorStand();
        var job = stand.Job(stand.ImportSource(), stand.ImportReference());
        var state = new BackgroundOperationState
        {
            Kind = ProfessionalImageExecutor.BackgroundKind, Title = "Professional image", Project = stand.Project.Folder,
            Input = JsonSerializer.SerializeToElement(job)
        };
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => stand.Executor.RestoreAsync(state, default));
        Assert.AreEqual("Generation.InvalidInput", error.Message);
        Assert.AreEqual(0, stand.Worker.Calls);
        Assert.IsNull(stand.Controller.State);
    }

    private static void WriteRaster(string path, int width, int height, SKColor color, Action<SKBitmap>? customize = null)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        customize?.Invoke(bitmap);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, png.ToArray());
    }

    private sealed class ExecutorStand : IDisposable
    {
        private readonly VideoPreparationTests.TestFiles _files = new();
        private readonly BackgroundOperationController? _previous = ApplicationBackgroundOperations.Current;
        private readonly CancellationToken _exit = ApplicationBackgroundOperations.ExitToken;
        private readonly IDisposable _storage;

        public ProfessionalImageStore Store { get; }
        public ProfessionalImageProject Project { get; }
        public ProfessionalImageExecutor Executor { get; }
        public BackgroundOperationController Controller { get; }
        public Worker Worker { get; } = new();
        public IReadOnlyList<ManagedModelArtifactCard> Cards { get; } = [new()
        {
            ModelArtifactId = "synthetic-diffusion", Revision = "catalog-model-revision",
            Files = [new() { Purpose = "diffusion", RelativePath = "weights.gguf", Sha256 = "synthetic-weight-sha256" }]
        }];

        public ExecutorStand()
        {
            Store = new(_files.File("projects"));
            Project = Store.Create("Project", VisualComponents.Base);
            var settings = new StorageSettings();
            _storage = ManagedWorkStorage.Use(new(_files.Root, () => settings.Results));
            Controller = new(new(_files.File("background.json")));
            ApplicationBackgroundOperations.Current = Controller;
            ApplicationBackgroundOperations.ExitToken = default;
            Executor = new(new(settings, 1), Store, Worker);
        }

        public ProfessionalImageVersion ImportSource(Action<SKBitmap>? customize = null)
        {
            var path = _files.File("source.png");
            WriteRaster(path, 13, 11, SKColors.CadetBlue, customize);
            return Store.Import(Project, path);
        }

        public string ImportReference()
        {
            var path = Path.Combine(Project.Folder, "reference.png");
            WriteRaster(path, 12, 10, SKColors.CadetBlue);
            return path;
        }

        public ProfessionalImageJob Job(ProfessionalImageVersion source, string reference, ProfessionalImageRegion? restriction = null) =>
            new(Guid.NewGuid().ToString("N"), Project.Id, Project.Folder, ProfessionalImageOperation.Edit,
                VisualComponents.Turbo, "Change only the jacket in image 1", 256, 256, 29, [reference], EngineSetId: "002",
                SourceVersionId: source.Id, Restriction: restriction, OriginalPrompt: "Change the jacket",
                SubmittedAt: DateTimeOffset.UtcNow, ReferenceRoles: ["appearance"]);

        public ProfessionalImageJob MoveJob(ProfessionalImageVersion source, ProfessionalImageMove move)
        {
            var (width, height) = ProfessionalImageExecutor.Fit(VisualComponents.Turbo, source.Width, source.Height);
            return new(Guid.NewGuid().ToString("N"), Project.Id, Project.Folder, ProfessionalImageOperation.Edit,
                VisualComponents.Turbo, "Restore the background behind the marked object.", width, height, 29, [],
                EngineSetId: "002", SourceVersionId: source.Id, SubmittedAt: DateTimeOffset.UtcNow, ObjectMove: move);
        }

        public void Dispose()
        {
            ApplicationBackgroundOperations.Current = _previous;
            ApplicationBackgroundOperations.ExitToken = _exit;
            _storage.Dispose();
            _files.Dispose();
        }
    }

    private sealed class Worker : IImageGenerationWorker
    {
        public int Calls { get; private set; }
        public bool PauseFirstAttempt { get; set; }
        public bool TransparentBorder { get; set; }
        public SKColor OutputColor { get; set; } = SKColors.Coral;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task GenerateAsync(ImageGenerationRequest request, int index, IReadOnlyList<ManagedModelArtifactCard> cards,
            string promptFile, string output, CancellationToken token)
        {
            Calls++;
            Started.TrySetResult();
            if (PauseFirstAttempt && Calls == 1) await Task.Delay(Timeout.Infinite, token);
            WriteRaster(output, request.Width, request.Height, OutputColor, TransparentBorder ? bitmap =>
            {
                for (int y = 0; y < bitmap.Height; y++)
                    for (int x = bitmap.Width / 2; x < bitmap.Width; x++)
                        bitmap.SetPixel(x, y, SKColors.Transparent);
            } : null);
        }

        public async Task<ImageGenerationRuntimeReceipt?> GenerateWithReceiptAsync(ImageGenerationRequest request, int index,
            IReadOnlyList<ManagedModelArtifactCard> cards, string promptFile, string output, CancellationToken token)
        {
            await GenerateAsync(request, index, cards, promptFile, output, token);
            return new("002", "synthetic-version", "synthetic-engine-revision", "cuda", "synthetic-backend")
            { ArtistRevision = "synthetic-model-revision" };
        }
    }
}
