using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.Shorts;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipWorkerRequestTests
{
    [TestMethod]
    [DataRow(false, 3, true, false)]
    [DataRow(true, 2, true, false)]
    [DataRow(true, 3, false, false)]
    [DataRow(true, 3, true, true)]
    [DataRow(true, 5, true, true)]
    public void CodecOpsdRequiresTurboAndMoreThanTwoUserReferences(bool turbo, int count, bool selected, bool expected)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var settings = new SongClipSettings { Motion = new() { Mode = SongClipDeno.Mode }, Deno = new() { Turbo = turbo } };
        var references = Enumerable.Range(1, count).Select(i => new SongClipReference($"attachments/ref-{i}.png", "object", $"Object {i}")).ToArray();
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"),
            "attachments/song.wav", references[0].File, "CodecOPSD fixture", "", "", settings, files.Root, 8)
            { Model = H3MusicRunner.ModelId, PlanningVersion = 1, References = references, CodecOpsd = selected };
        Assert.AreEqual(turbo && count > 2, SongClipDenoCodecOpsd.Eligible(attempt));
        Assert.AreEqual(expected, SongClipDenoCodecOpsd.IsSelected(attempt));
        Assert.AreEqual(expected, H3MontageBinding.AdapterFiles(true, turbo, turbo, expected)
            .Any(file => file.Path == SongClipDenoCodecOpsd.Worker));
        var managed = SongClipDenoCodecOpsd.SelectForNewAttempt(attempt with { CodecOpsd = false }, managed: true);
        var variant = SongClipVariantCatalog.Current(H3MusicRunner.ModelId, SongClipDeno.Mode);
        var applies = turbo && count > 2;
        Assert.AreEqual(applies, managed.ManagedCodecOpsd);
        Assert.AreEqual(applies, SongClipAutomaticPreparation.CardsFor(managed, variant)
            .Any(card => card.ModelArtifactId == SongClipDenoCodecOpsd.ComponentId));
        if (applies)
        {
            var card = SongClipDenoCodecOpsd.Card(files.Root);
            Assert.AreEqual(card.InstallDirectory, SongClipDenoCodecOpsd.DirectoryFor(managed));
            Assert.AreEqual(SongClipDenoCodecOpsd.DirectoryPath, SongClipDenoCodecOpsd.DirectoryFor(attempt));
            Assert.IsTrue(SongClipAutomaticPreparation.NeedsDownload([card]));
            Assert.IsTrue(card.Files.Single(file => file.RelativePath.EndsWith(".safetensors", StringComparison.Ordinal))
                .SourceUrl.StartsWith("https://huggingface.co/HikariDawn/CodecOPSD-H3-Ref2VA/resolve/", StringComparison.Ordinal));
        }
        var songShort = new ShortsJob(managed.Id, true, 15, files.Root, 8, "", DateTimeOffset.UtcNow, managed, null);
        Assert.AreEqual(applies, ShortsGenerationProfile.FromJob(songShort).Cards(files.Root)
            .Any(card => card.ModelArtifactId == SongClipDenoCodecOpsd.ComponentId));
        Assert.IsFalse(new ShortsGenerationProfile(false, true, true, true, true).Cards(files.Root)
            .Any(card => card.ModelArtifactId == SongClipDenoCodecOpsd.ComponentId));
    }

    [TestMethod]
    [DataRow(3840, 2160, false, false)]
    [DataRow(2160, 3840, true, false)]
    [DataRow(3840, 2160, false, true)]
    [DataRow(2160, 3840, true, true)]
    public void DenoRequestUsesTheSelectedProfileAndPins(int width, int height, bool manual, bool turbo)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var settings = new SongClipSettings { Motion = new() { Mode = SongClipDeno.Mode },
            Deno = new(width, height) { Accelerate = manual, Turbo = turbo } };
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"),
            "attachments/song.wav", "", "Deno fixture", "", "", settings, files.Root, 8)
            { Model = H3MusicRunner.ModelId, PlanningVersion = 1, References = [] };
        var python = new ManagedPythonSelection(null!, PythonRuntimeProfile.Cuda126, "python.exe", "cuda", 0, "");
        var cards = new[] { "video-h3-models", "video-h3-preview-model", "video-h3-upscale-model" }
            .Select(id => new ManagedModelArtifactCard { ModelArtifactId = id, InstallDirectory = files.Root }).ToArray();
        var h3 = new VideoH3Environment(python, "libs", "comfy", "timeline", "upscaler", "", "", cards);
        var montage = new H3MontageEnvironment(new(h3, "motion", []), "any-song", "analysis", []);
        var deno = new SongClipDenoEnvironment(montage, "vfx", "attention", "torch");
        var request = H3MontageRunner.Request(attempt, store, files.Root, montage, deno);
        var config = request["deno"]!;
        var pins = request["pins"]!.AsObject();
        var accelerated = manual || turbo;

        Assert.AreEqual(width, config["width"]!.GetValue<int>());
        Assert.AreEqual(height, config["height"]!.GetValue<int>());
        Assert.AreEqual(width < height ? 576 : 1024, request["width"]!.GetValue<int>());
        Assert.AreEqual(width < height ? 1024 : 576, request["height"]!.GetValue<int>());
        Assert.AreEqual(turbo ? 12 : 30, request["steps"]!.GetValue<int>());
        Assert.AreEqual(accelerated ? "torch" : null, config["torch"]?.GetValue<string>());
        Assert.AreEqual(accelerated, pins.ContainsKey("lopata-deno-sol-adapter"));
        Assert.AreEqual(turbo, pins.ContainsKey("lopata-deno-turbo-adapter"));
        Assert.AreEqual("FAFD0DD7C9B731323D3F864F87365FD7F0DA528E169F4D1CACC169ADD7715C29",
            pins["lopata-deno-adapter"]!.GetValue<string>());
        Assert.IsNull(config["primary"]);

        settings.Deno = settings.Deno with { Quality = DenoQuality.Primary | DenoQuality.Kandinsky };
        request = H3MontageRunner.Request(attempt, store, files.Root, montage, deno);
        Assert.IsTrue(request["deno"]!["primary"]!.GetValue<bool>());
        Assert.AreEqual(request["width"]!.GetValue<int>(), request["outputWidth"]!.GetValue<int>());
        Assert.AreEqual(request["height"]!.GetValue<int>(), request["outputHeight"]!.GetValue<int>());

        settings.Deno = settings.Deno with { Quality = DenoQuality.None, LipSync = SongClipLipSync.Gentle };
        var old = H3MontageRunner.Request(attempt, store, files.Root, montage, deno);
        Assert.AreEqual("73C27E88BB701AF986BD9C6C5F56D19DB9F360DA8C75466614A7E8424F513BE3",
            old["pins"]!["lopata-deno-adapter"]!.GetValue<string>());
        Assert.AreEqual(turbo ? 12 : 30, old["steps"]!.GetValue<int>());
        var fresh = SongClipDeno.ForNewAttempt(attempt, managed: false);
        Assert.AreEqual(1, fresh.DenoRevision);
        var current = H3MontageRunner.Request(fresh, store, files.Root, montage, deno);
        Assert.AreEqual(turbo ? 11 : 30, current["steps"]!.GetValue<int>());
        Assert.IsNull(current["pins"]!["lopata-deno-options"]);
        Assert.AreNotEqual(old["pins"]!["lopata-deno-adapter"]!.GetValue<string>(),
            current["pins"]!["lopata-deno-adapter"]!.GetValue<string>());

        settings.Deno = settings.Deno with { Quality = DenoQuality.Motion | DenoQuality.Background | DenoQuality.DenseFinish };
        var detailed = H3MontageRunner.Request(fresh, store, files.Root, montage, deno);
        foreach (var flag in new[] { "motion", "background", "denseFinish" })
            Assert.IsTrue(detailed["deno"]![flag]!.GetValue<bool>());
        Assert.IsNull(detailed["deno"]!["lightDetail"]);
        Assert.IsNotNull(detailed["pins"]!["lopata-deno-options"]);
        Assert.AreEqual(64, detailed["pins"]!["lopata-deno_motion.py"]!.GetValue<string>().Length);
        Assert.AreEqual(64, detailed["pins"]!["lopata-deno_motion_signal.py"]!.GetValue<string>().Length);
        var wide = manual && !turbo;
        Assert.AreEqual(width < height ? (wide ? 864 : 576) : (wide ? 1536 : 1024), detailed["width"]!.GetValue<int>());
        Assert.AreEqual(accelerated ? "torch" : null, detailed["deno"]!["torch"]?.GetValue<string>());
        settings.Deno = settings.Deno with { Quality = DenoQuality.LightDetail };
        var light = H3MontageRunner.Request(fresh, store, files.Root, montage, deno);
        Assert.IsTrue(light["deno"]!["lightDetail"]!.GetValue<bool>());
        Assert.IsNull(light["deno"]!["background"]);
        Assert.AreNotEqual(detailed["pins"]!["lopata-deno-options"]!.GetValue<string>(),
            light["pins"]!["lopata-deno-options"]!.GetValue<string>());
    }

    [TestMethod]
    [DataRow("glitchframe")]
    [DataRow("h3_music_context")]
    public void LegacyPayloadOmitsTheNewPlanWithoutChangingAnyOtherValue(string model)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var path = files.File("request.json");
        var payload = new
        {
            modelId = model, prompt = "Keep the original request verbatim.", lyrics = "Слова песни",
            width = 608, seed = 123, visualPlan = (SongClipVisualPlan?)null,
            references = (object[]?)null, referencePrompts = (string[]?)null,
            existingNullableField = (string?)null, settings = new { rawFrames = 243, contextFrames = 39 }
        };
        SongClipWorkerRequest.Write(path, payload, null);
        var actual = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var expected = JsonSerializer.SerializeToNode(payload)!.AsObject();
        expected.Remove("visualPlan");
        expected.Remove("references"); expected.Remove("referencePrompts");
        Assert.IsFalse(actual.ContainsKey("visualPlan"), "A present JSON null is invalid for the strict Python plan validator.");
        Assert.IsTrue(actual.ContainsKey("existingNullableField"), "This compatibility rule must not drop unrelated null fields.");
        Assert.IsTrue(JsonNode.DeepEquals(expected, actual));
    }

    [TestMethod]
    public void RoleAwarePayloadRetainsEveryOrderedImageAndItsExactStructuredPrompt()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"),
            "attachments/song.wav", "attachments/performer.png", "Reference fixture", "", "", new(), files.Root, 8)
            { Model = H3MusicRunner.ModelId, PlanningVersion = 1, References = [
                new("attachments/performer.png", "performer", "Эта певица исполняет песню."),
                new("attachments/place.png", "world", "Здесь происходят события.")] };
        var plan = new SongClipVisualPlan { GlobalStyle = "A realistic cinematic setting with natural light.",
            Scenes = [new(1, 0, 10, "The performer sings while a cat enters the apartment.", [])],
            ReferenceRoles = [new(1, "performer", "The performer shown sings the supplied song."),
                new(2, "world", "The depicted place is the setting of the song events.")] };
        var prompt = SongClipReferencePrompt.Compose(attempt, plan, 1);
        var path = files.File("role-aware.json");
        SongClipWorkerRequest.Write(path, new { references = H3MusicRunner.ReferencePayload(attempt, store),
            referencePrompts = new[] { prompt } }, plan);
        using var request = JsonDocument.Parse(File.ReadAllText(path));
        var references = request.RootElement.GetProperty("references");
        Assert.AreEqual(2, references.GetArrayLength());
        Assert.AreEqual(store.Resolve(attempt.ProjectId, "attachments/performer.png"), references[0].GetProperty("file").GetString());
        Assert.AreEqual("world", references[1].GetProperty("kind").GetString());
        Assert.AreEqual("Здесь происходят события.", references[1].GetProperty("description").GetString());
        Assert.AreEqual(prompt, request.RootElement.GetProperty("referencePrompts")[0].GetString());
        StringAssert.Contains(prompt, "<Picture 1>"); StringAssert.Contains(prompt, "<Picture 2>");
        StringAssert.Contains(prompt, "retention_analysis:"); StringAssert.Contains(prompt, "detailed_description:");
    }

    [TestMethod]
    [DataRow("image")]
    [DataRow("role")]
    [DataRow("prompt")]
    [DataRow("missing")]
    [DataRow("order")]
    public async Task RoleAwareReceiptMustMatchEveryImageRoleAndCanonicalPrompt(string change)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"),
            "attachments/song.wav", "attachments/performer.png", "Reference receipt", "", "", new(), files.Root, 8)
            { Model = H3MusicRunner.ModelId, PlanningVersion = 1, References = [
                new("attachments/performer.png", "performer", "Певица исполняет песню."),
                new("attachments/place.png", "world", "Место событий песни.")] };
        foreach (var reference in attempt.References!) {
            var file = store.Resolve(attempt.ProjectId, reference.File); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, reference.File);
        }
        var plan = new SongClipVisualPlan { GlobalStyle = "A realistic cinematic setting with natural light.",
            Scenes = [new(1, 0, 10, "The performer sings while a cat enters the apartment.", [])],
            ReferenceRoles = [new(1, "performer", "The referenced performer sings the supplied song."),
                new(2, "world", "The depicted place is the setting of the song events.")] };
        var receipt = JsonSerializer.SerializeToNode(new {
            referenceInputs = attempt.References!.Select((reference, index) => new { index = index + 1,
                kind = reference.Kind, description = reference.Description,
                sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(store.Resolve(attempt.ProjectId, reference.File)))) }).ToArray(),
            referencePromptSha256 = new[] { Convert.ToHexStringLower(SHA256.HashData(
                Encoding.UTF8.GetBytes(SongClipReferencePrompt.Compose(attempt, plan, 1)))) }
        })!.AsObject();
        await H3MusicRunner.ValidateReferenceReceiptAsync(JsonSerializer.SerializeToElement(receipt), attempt, store, plan, default);
        if (change == "image") File.AppendAllText(store.Resolve(attempt.ProjectId, attempt.References![1].File), "modified");
        if (change == "role") receipt["referenceInputs"]![1]!["description"] = "A different role.";
        if (change == "prompt") receipt["referencePromptSha256"]![0] = "unrelated";
        if (change == "missing") receipt.Remove("referenceInputs");
        if (change == "order") { var first = receipt["referenceInputs"]![0]!.DeepClone();
            receipt["referenceInputs"]![0] = receipt["referenceInputs"]![1]!.DeepClone(); receipt["referenceInputs"]![1] = first; }
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => H3MusicRunner.ValidateReferenceReceiptAsync(
            JsonSerializer.SerializeToElement(receipt), attempt, store, plan, default));
    }

    [TestMethod]
    public async Task LegacyAndEmptyReferenceReceiptsKeepTheirDistinctContracts()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var legacy = new SongClipAttempt(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"),
            "song.wav", "", "Legacy receipt", "", "", new(), files.Root, 8) { Model = H3MusicRunner.ModelId };
        await H3MusicRunner.ValidateReferenceReceiptAsync(JsonSerializer.SerializeToElement(new { }), legacy, store, null, default);
        var empty = legacy with { PlanningVersion = 1, References = [] };
        await H3MusicRunner.ValidateReferenceReceiptAsync(JsonSerializer.SerializeToElement(
            new { referenceInputs = Array.Empty<object>(), referencePromptSha256 = Array.Empty<string>() }), empty, store, null, default);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => H3MusicRunner.ValidateReferenceReceiptAsync(
            JsonSerializer.SerializeToElement(new { }), empty, store, null, default));
    }

    [TestMethod]
    public void PlannedPayloadContainsTheCompleteActualPlan()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var path = files.File("request.json");
        var plan = new SongClipVisualPlan
        {
            InputHash = "bound-input", GlobalStyle = "A warm animated film with soft amber lighting.",
            Scenes = [new(1, 0, 10, "A ginger cat opens a wooden door in the old house.", ["Кот открыл дверь."])]
        };
        SongClipWorkerRequest.Write(path, new { prompt = "", visualPlan = (SongClipVisualPlan?)null, fps = 24 }, plan);
        using var actual = JsonDocument.Parse(File.ReadAllText(path));
        Assert.IsTrue(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(plan), actual.RootElement.GetProperty("visualPlan")));
        Assert.AreEqual("", actual.RootElement.GetProperty("prompt").GetString());
        Assert.AreEqual(24, actual.RootElement.GetProperty("fps").GetInt32());
    }
}
