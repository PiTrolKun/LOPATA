using System.Text.Json;
using AIHub.Services;
using AIHub.Services.PhotoNarrator;
using AIHub.Services.VideoPreparation;
using AIHub.Services.VideoRepair;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class VideoRepairComponentTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SelectionOnlyOffersDownloadsForMissingProfileFiles(bool lite)
    {
        using var f = new VideoPreparationTests.TestFiles();
        var cards = VideoRepairCatalog.Cards(f.File("models"), lite, true);
        var control = cards.Single(c => c.ModelArtifactId == VideoRepairCatalog.ControlId);
        var withoutControl = cards.Except([control]).ToArray();
        // Keep all test writes isolated even if the user's model addresses are customized.
        foreach (var card in cards) card.InstallDirectory = f.File("isolated/" + card.ModelArtifactId);
        Assert.IsTrue(VideoRepairComponents.MissingSelectionFiles(withoutControl));
        foreach (var card in cards.Where(c => c.ModelArtifactId == "video-h3-models" ||
                     c.ModelArtifactId.StartsWith("video-h3lite-", StringComparison.Ordinal)))
        foreach (var file in card.Files.Where(f => f.IsRequired))
        {
            string path = Path.Combine(card.InstallDirectory, file.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "presence only");
        }
        Assert.IsFalse(VideoRepairComponents.MissingSelectionFiles(withoutControl));
        Assert.IsTrue(VideoRepairComponents.MissingSelectionFiles(cards));
        var controlPath = VideoRepairCatalog.ControlPath(cards)!;
        Directory.CreateDirectory(Path.GetDirectoryName(controlPath)!);
        File.WriteAllText(controlPath + ".part", "partial");
        Assert.IsTrue(VideoRepairComponents.MissingSelectionFiles(cards));
        File.Move(controlPath + ".part", controlPath);
        Assert.IsFalse(VideoRepairComponents.MissingSelectionFiles(cards));
        File.Delete(controlPath);
        Assert.IsTrue(VideoRepairComponents.MissingSelectionFiles(cards));
        Assert.IsFalse(VideoRepairComponents.MissingSelectionFiles(withoutControl));
    }

    [TestMethod]
    public void LicensesAndPinsMatchEveryProfileWithoutRequiringOtherExecutors()
    {
        using var f = new VideoPreparationTests.TestFiles();
        var root = f.File("Модели");
        var licenses = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"), f.File("licenses.json"));
        foreach (var lite in new[] { false, true })
        {
            var cards = VideoRepairCatalog.Cards(root, lite, false);
            var control = VideoRepairCatalog.Cards(root, lite, true);
            var ids = cards.Select(c => c.ModelArtifactId).ToArray();
            CollectionAssert.AreEquivalent(ids.Append(VideoRepairCatalog.ControlId).ToArray(),
                control.Select(c => c.ModelArtifactId).ToArray());
            Assert.AreEqual(lite, ids.Contains("video-h3lite-models"));
            Assert.AreEqual(!lite, ids.Contains("video-h3-models"));
            Assert.IsTrue(ids.Contains(VideoH3Catalog.Comfy047Id) && ids.Contains("video-h3-source-timeline"));
            Assert.IsFalse(ids.Any(id => id is "video-h3-upscale-model" or "video-h3-preview-model" or "video-h3-source-turbo"));
            foreach (var card in control)
            {
                Assert.IsTrue(card.IsPinned && card.IsManaged && card.Consumers.Any(c => c.Id == "video_repair"));
                Assert.IsTrue(licenses.Entries.Any(e => e.Id == card.ModelArtifactId && e.Texts.Length > 0), card.ModelArtifactId);
            }
            var patch = control.Single(c => c.ModelArtifactId == VideoRepairCatalog.ControlId);
            var file = patch.Files.Single();
            Assert.AreEqual(4_531_220_608L, file.SizeBytes);
            Assert.AreEqual("890af58bb350f0c2f6c409b1c67ea8f4196654297d037769b72de1e6f504c612", file.Sha256);
            Assert.AreEqual($"https://huggingface.co/Comfy-Org/MiniMax-H3/resolve/{patch.Revision}/{file.RelativePath}", file.SourceUrl);
            Assert.AreEqual(patch.Revision, licenses.Entries.Single(l => l.Id == patch.ModelArtifactId).Version);
        }
    }

    [TestMethod]
    public void RequestBindsExactWeightsMaskReferenceAndDetailWithoutPublishingPrivatePaths()
    {
        using var f = new VideoPreparationTests.TestFiles();
        var folder = Enumerable.Repeat("Название папки с пробелами", 11).Aggregate(f.Root, Path.Combine);
        Directory.CreateDirectory(folder);
        using var work = ManagedWorkStorage.Use(new(f.Root, () => new()));
        var start = VideoRepairRuntime.WorkerInfo("python", folder, Path.Combine(folder, "request.json"));
        Assert.IsTrue(folder.Length > 260 && start.WorkingDirectory.Length < 260);
        Assert.IsTrue(start.ArgumentList.Contains(folder));
        Assert.IsTrue(start.ArgumentList.Contains("-I") && start.ArgumentList.Contains("-B"));
        string Existing(string name)
        {
            var file = Path.Combine(folder, name);
            File.WriteAllText(file, "input");
            return file;
        }
        var video = Existing("видео.mp4");
        var mask = Existing("маска.mkv");
        var reference = Existing("образец.jpg");
        var python = new ManagedPythonSelection(new(), PythonRuntimeProfile.Cpu, "python", "cpu", 0, "test");
        foreach (var lite in new[] { false, true })
        foreach (var control in new[] { false, true })
        {
            var cards = VideoRepairCatalog.Cards(f.File("models"), lite, control);
            var env = new VideoH3Environment(python, "libs", "comfy", "timeline", "", "", "", cards, lite ? "projection" : null);
            var runtime = new VideoRepairRuntime(env, lite);
            var edit = new VideoRepairEdit(video, mask, reference, "Сменить цвет куртки", 101, Path.Combine(folder, "вариант.mp4"), true);
            using var json = JsonDocument.Parse(runtime.Request(edit, folder));
            var data = json.RootElement;
            var task = data.GetProperty("Edit");
            Assert.AreEqual(lite ? VideoH3LiteCatalog.ModelId : VideoH3Catalog.ModelId, data.GetProperty("ModelId").GetString());
            Assert.AreEqual(VideoH3Profile.Models(lite)["Encoder"], data.GetProperty("Models").GetProperty("Encoder").GetString());
            Assert.AreEqual(lite, data.GetProperty("ModelFolders").TryGetProperty("clip_projections", out _));
            Assert.AreEqual(runtime.Cv, data.GetProperty("Environment").GetProperty("Cv").GetString());
            Assert.AreEqual(video, task.GetProperty("Video").GetString());
            Assert.AreEqual(reference, task.GetProperty("Reference").GetString());
            Assert.AreEqual(mask, task.GetProperty("Mask").GetString());
            Assert.AreEqual(edit.Prompt, task.GetProperty("Prompt").GetString());
            Assert.IsTrue(task.GetProperty("Detail").GetBoolean());
            Assert.AreEqual(control, task.GetProperty("ControlNet").GetString() is not null);
            Assert.AreEqual(VideoRepairCatalog.ControlPath(cards), task.GetProperty("ControlNet").GetString());
            var facts = data.GetProperty("Provenance");
            Assert.IsFalse(facts.GetRawText().Contains("Prompt", StringComparison.Ordinal));
            Assert.IsTrue(runtime.Models.All(m => !Path.IsPathFullyQualified(m.Id) && m.Revision.Length == 40));
            Assert.AreEqual(control, runtime.Models.Any(m => m.Role == "ControlNet"));
            Assert.AreEqual(4 + (lite ? 1 : 0) + (control ? 1 : 0), runtime.Models.Length);
            Assert.Throws<IOException>(() => runtime.Request(edit with { Destination = video }, folder));
            Assert.Throws<FileNotFoundException>(() => runtime.Request(edit with { Mask = f.File("missing") }, folder));
        }
    }

    [TestMethod]
    public void ExpressionRequiresAnExplicitCloseUpAndItsOwnVerifiedFaceModel()
    {
        using var f = new VideoPreparationTests.TestFiles();
        var cards = VideoRepairCatalog.Cards(f.File("models"), false, false);
        var python = new ManagedPythonSelection(new(), PythonRuntimeProfile.Cpu, "python", "cpu", 0, "test");
        var env = new VideoH3Environment(python, "libs", "comfy", "timeline", "", "", "", cards);
        var portrait = new VideoRepairPortrait(f.File("portrait"), f.File("face_landmarker.task"));
        var runtime = new VideoRepairRuntime(env, false, portrait);
        var edit = new VideoRepairEdit(f.File("snapshot.mp4"), null, null, "Исправить лицо", 74,
            f.File("result.mp4"), Detail: true, Expression: true);
        File.WriteAllText(edit.Video, "snapshot");
        Assert.Throws<InvalidOperationException>(() => new VideoRepairRuntime(env, false).Request(edit, f.Root));
        Assert.Throws<InvalidOperationException>(() => runtime.Request(edit with { Detail = false }, f.Root));
        using var json = JsonDocument.Parse(runtime.Request(edit, f.Root));
        var environment = json.RootElement.GetProperty("Environment");
        Assert.IsTrue(json.RootElement.GetProperty("Edit").GetProperty("Expression").GetBoolean());
        Assert.AreEqual(portrait.Face, environment.GetProperty("Face").GetString());
        Assert.AreEqual(portrait.Portrait, environment.GetProperty("Portrait").GetString());
        Assert.AreEqual(PhotoNarratorRuntime.FaceRevision, runtime.Models.Single(m => m.Id == PhotoNarratorRuntime.FaceId).Revision);
        Assert.AreEqual("Diffusion", runtime.Models[0].Role);
    }

    [TestMethod]
    public async Task BundledWorkersUseNormalAuditReceiptsAndRejectScriptTraversal()
    {
        using var f = new VideoPreparationTests.TestFiles();
        using var audit = ComponentAudit.UseTestStore(f.File("audit"), enabled: false);
        var notices = new List<string>();
        await VideoRepairCatalog.VerifyToolsAsync(true, CancellationToken.None, notices.Add);
        Assert.AreEqual(2, notices.Count);
        notices.Clear();
        await VideoRepairCatalog.VerifyToolsAsync(true, CancellationToken.None, notices.Add);
        Assert.IsEmpty(notices);
        Assert.Throws<InvalidDataException>(() => VideoRepairCatalog.Script("../h3_native.py"));
        Assert.Throws<InvalidDataException>(() => VideoRepairCatalog.Script(f.File("media.py")));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => VideoRepairCatalog.VerifyToolsAsync(true, stop.Token));
    }

    [TestMethod]
    public void WorkerErrorsExposeTheActualReasonBeforeTheTraceback()
    {
        var trace = "Traceback (most recent call last):\n  File \"worker.py\"\nValueError: VideoRepair.Timestamps\n";
        Assert.AreEqual("VideoRepair.Timestamps", VideoRepairMedia.FailureText(null, trace));
        Assert.AreEqual("Missing face data", VideoRepairMedia.FailureText("Missing face data", trace));
        Assert.AreEqual("VideoEditor.RuntimeFailed", VideoRepairMedia.FailureText(null, ""));
    }

    [TestMethod]
    public void WorkerCannotReportSuccessForWrongLengthOrSize()
    {
        using var json = JsonDocument.Parse("""
            {"streams":[{"codec_name":"h264","width":512,"height":896,"avg_frame_rate":"24/1","nb_frames":"124"}]}
            """);
        var done = new VideoRepairReceipt(124, 512, 896, 1, "edit");
        VideoRepairRuntime.ValidateOutput(json.RootElement, done);
        Assert.Throws<InvalidDataException>(() => VideoRepairRuntime.ValidateOutput(json.RootElement, done with { Frames = 123 }));
        Assert.Throws<InvalidDataException>(() => VideoRepairRuntime.ValidateOutput(json.RootElement, done with { Height = 512 }));
    }
}
