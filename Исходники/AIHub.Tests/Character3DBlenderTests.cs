using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services;
using AIHub.Services.Character3D;
using AIHub.Services.Diagnostics;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class Character3DBlenderTests
{
    [TestMethod]
    public void RecipePinsBothInputsAndPreservesLegacySuite()
    {
        var shape = StandRecipe.Hash(Encoding.UTF8.GetBytes(ShapeProbe.Fixture));
        var frame = BlenderFrame.Parse(Character3DRenderer.CheckScene, default);
        Assert.AreEqual(CharacterStand.ShapeHash, shape);
        Assert.AreEqual(CharacterStand.FrameHash, frame.Digest.ToUpperInvariant());
        Assert.IsTrue(StandRecipe.MatchesInputs(CharacterStand.Code,
            new() { ["shape"] = shape, ["frame"] = frame.Digest.ToUpperInvariant() }));
        Assert.IsFalse(StandRecipe.MatchesInputs(CharacterStand.Code, new() { ["shape"] = shape }));
        var probe = StandService.Cases.Single(c => c.Code == CharacterStand.Code);
        Assert.IsTrue(StandRecipe.Create(probe.Code, StandService.Groups(probe)).Verified);
        var previous = StandService.Cases.Single(c => c.Code == StandService.LegacySuite);
        var original = StandRecipe.Create(previous.Code, StandService.Groups(previous));
        Assert.IsTrue(original.Verified);
        Assert.AreEqual("F7089CA3931B16C70BF426D95DB061439C919CBD2D5BB7819E23DC6367F46D1C", original.Hash);
        var second = StandService.Cases.Single(c => c.Code == StandService.PreviousSuite);
        CollectionAssert.AreEqual(new[] { "CLIP-02@1", "AUDIO-01@1", CharacterStand.Code, "CLIP-01@1" },
            StandService.Groups(second).Select(c => c.Code).ToArray());
        var third = StandService.Cases.Single(c => c.Code == StandService.FitSuite);
        CollectionAssert.AreEqual(new[] { "CLIP-02@1", "AUDIO-01@1", CharacterFitStand.Code, CharacterStand.Code, "CLIP-01@1" },
            StandService.Groups(third).Select(c => c.Code).ToArray());
        var fourth = StandService.Cases.Single(c => c.Code == StandService.PoseSuite);
        CollectionAssert.AreEqual(new[] { "CLIP-02@1", "AUDIO-01@1", CharacterFitStand.Code, CharacterPoseStand.Code, CharacterStand.Code, "CLIP-01@1" },
            StandService.Groups(fourth).Select(c => c.Code).ToArray());
        var fifth = StandService.Cases.Single(c => c.Code == StandService.SketchSuite);
        CollectionAssert.AreEqual(new[] { "CLIP-02@1", "AUDIO-01@1", CharacterFitStand.Code, CharacterPoseStand.Code,
            CharacterSketchStand.Code, CharacterStand.Code, "CLIP-01@1" },
            StandService.Groups(fifth).Select(c => c.Code).ToArray());
        var sixth = StandService.Cases.Single(c => c.Code == "ALL@6");
        CollectionAssert.AreEqual(new[] { "CLIP-02@1", "AUDIO-01@1", CharacterFitStand.Code, CharacterPoseStand.Code,
            CharacterSketchStand.Code, CharacterContactsStand.Code, CharacterStand.Code, "CLIP-01@1" },
            StandService.Groups(sixth).Select(c => c.Code).ToArray());
        var current = StandService.Cases.Single(c => c.Code == StandService.Suite);
        Assert.AreEqual("ALL@10", current.Code);
        var seventh = StandService.Cases.Single(c => c.Code == "ALL@7");
        CollectionAssert.AreEqual(new[] { "CLIP-02@1", "AUDIO-01@1", CharacterFitStand.Code, CharacterPoseStand.Code,
            CharacterSketchStand.Code, CharacterContactsStand.Code, CharacterAdvisorStand.Code, CharacterStand.Code, "CLIP-01@1" },
            StandService.Groups(seventh).Select(c => c.Code).ToArray());
        var expected = StandService.Groups(seventh).Select(c => c.Code).ToList();
        expected.Insert(expected.IndexOf(CharacterStand.Code), CharacterFormStand.Code);
        var eighth = StandService.Cases.Single(c => c.Code == "ALL@8");
        CollectionAssert.AreEqual(expected.ToArray(), StandService.Groups(eighth).Select(c => c.Code).ToArray());
        expected.InsertRange(0, [StopStand.Code, ReportsStand.Code]);
        var ninth = StandService.Cases.Single(c => c.Code == "ALL@9");
        CollectionAssert.AreEqual(expected.ToArray(), StandService.Groups(ninth).Select(c => c.Code).ToArray());
        expected.Insert(2, MusicKaraokeStand.Code);
        CollectionAssert.AreEqual(expected.ToArray(), StandService.Groups(current).Select(c => c.Code).ToArray());
        Assert.IsTrue(StandRecipe.MatchesInputs(CharacterFormStand.Code, new()
        {
            ["form"] = StandRecipe.Hash(Encoding.UTF8.GetBytes(CharacterFormStand.Fixture))
        }));
        var revised = StandRecipe.Create(current.Code, StandService.Groups(current));
        Assert.AreNotEqual(StandRecipe.Create(sixth.Code, StandService.Groups(sixth)).Hash, revised.Hash);
        var advisor = StandRecipe.Hash(Encoding.UTF8.GetBytes(CharacterAdvisorStand.Fixture));
        Assert.IsTrue(StandRecipe.MatchesInputs(CharacterAdvisorStand.Code, new() { ["advisor"] = advisor }));
        Assert.IsFalse(StandRecipe.MatchesInputs(CharacterAdvisorStand.Code, new() { ["advisor"] = shape }));
        Assert.AreNotEqual(StandRecipe.Create(fifth.Code, StandService.Groups(fifth)).Hash, revised.Hash);
        var contacts = StandRecipe.Hash(Encoding.UTF8.GetBytes(CharacterContactsStand.Fixture));
        Assert.IsTrue(StandRecipe.MatchesInputs(CharacterContactsStand.Code, new() { ["contacts"] = contacts }));
        Assert.IsFalse(StandRecipe.MatchesInputs(CharacterContactsStand.Code, new() { ["contacts"] = shape }));
        Assert.AreNotEqual(StandRecipe.Create(fourth.Code, StandService.Groups(fourth)).Hash, revised.Hash);
        var sketch = StandRecipe.Hash(Encoding.UTF8.GetBytes(CharacterSketchStand.Fixture));
        Assert.IsTrue(StandRecipe.MatchesInputs(CharacterSketchStand.Code, new() { ["sketch"] = sketch }));
        Assert.IsFalse(StandRecipe.MatchesInputs(CharacterSketchStand.Code, new() { ["sketch"] = shape }));
        Assert.AreNotEqual(StandRecipe.Create(third.Code, StandService.Groups(third)).Hash, revised.Hash);
        var pose = StandRecipe.Hash(Encoding.UTF8.GetBytes(CharacterPoseStand.Fixture));
        Assert.IsTrue(StandRecipe.MatchesInputs(CharacterPoseStand.Code, new() { ["pose"] = pose }));
        Assert.IsFalse(StandRecipe.MatchesInputs(CharacterPoseStand.Code, new() { ["pose"] = shape }));
        Assert.AreNotEqual(StandRecipe.Create(second.Code, StandService.Groups(second)).Hash, revised.Hash);
        Assert.IsTrue(StandRecipe.MatchesInputs(CharacterFitStand.Code, new() { ["rgba"] = CharacterFitStand.SheetHash }));
        Assert.IsFalse(StandRecipe.MatchesInputs(CharacterFitStand.Code, new() { ["rgba"] = shape }));
        Assert.AreNotEqual(original.Hash, revised.Hash);
    }

    [TestMethod]
    public void FaceColoursRequireOneLinearRgbTripletPerVertexAndNeutralMaterial()
    {
        var scene = JsonNode.Parse(Character3DRenderer.CheckScene)!;
        var mesh = scene["meshes"]![0]!;
        var material = mesh["materials"]![0]!;
        void Reject() => Assert.ThrowsExactly<InvalidDataException>(() => BlenderFrame.Parse(scene.ToJsonString(), default));
        material["faceTint"] = true;
        material["color"] = "#ffffff";
        Reject();
        var rgb = new JsonArray();
        mesh["colors"] = rgb;
        foreach (var _ in mesh["positions"]!.AsArray()) rgb.Add(.45);
        BlenderFrame.Parse(scene.ToJsonString(), default);
        rgb[0] = 1.1;
        Reject();
        rgb[0] = 0;
        material["color"] = "#faaabb";
        Reject();
        material["color"] = "#ffffff";
        material["faceTint"] = false;
        Reject();
        material["faceTint"] = true;
        rgb.RemoveAt(0);
        Reject();
    }

    [TestMethod]
    public void MeshBoundsAndUnsupportedFormatsFailBeforeLaunchingBlender()
    {
        void Reject(Action<JsonNode> edit)
        {
            var json = JsonNode.Parse(Character3DRenderer.CheckScene)!;
            edit(json);
            Assert.ThrowsExactly<InvalidDataException>(() => BlenderFrame.Parse(json.ToJsonString(), default));
        }
        Reject(j => j["version"] = 2);
        Reject(j => j["width"] = 0);
        Reject(j => j["height"] = 32768);
        Reject(j => j["camera"]!["projection"] = "CUSTOM");
        Reject(j => j["camera"]!["up"]![1] = "NaN");
        Reject(j => j["meshes"]![0]!["indices"]![0] = -1);
        Reject(j => j["meshes"]![0]!["indices"]![3] = 4);
        Reject(j => j["meshes"]![0]!["materialIndices"]![0] = 2);
        Reject(j => j["meshes"]![0]!["materials"]![0]!["color"] = @"C:\data.blend");
        Reject(j => j["meshes"]![0]!["positions"]![0] = 1e15);
        Reject(j => j["meshes"] = new JsonArray());
        Assert.ThrowsExactly<InvalidDataException>(() => BlenderFrame.Parse("{\"version\":1,\"version\":1}", default));
    }

    [TestMethod]
    public async Task CorruptArchiveCannotProduceAnExecutableOrConsumeFirstAudit()
    {
        using var sandbox = new VideoPreparationTests.TestFiles();
        var cache = sandbox.File("cache");
        var archive = sandbox.File("incomplete.zip");
        File.WriteAllBytes(archive, [0x50, 0x4b, 3, 4]);
        using var scope = ComponentAudit.UseTestStore(sandbox.File("audit"), enabled: true);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => BlenderRuntime.EnsureAsync(archive, cache, null, default));
        Assert.IsFalse(Directory.Exists(cache));
        Assert.IsFalse(Directory.Exists(sandbox.File("audit/receipts")));
    }

    [TestMethod]
    public async Task MissingProofExistingDestinationAndCancellationCannotPublish()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var destination = files.File("проба.png");
        var frame = BlenderFrame.Parse(Character3DRenderer.CheckScene, default);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => BlenderOutput.PublishAsync(frame, files.Root,
            Guid.NewGuid().ToString("N"), destination, DateTimeOffset.UtcNow, TimeSpan.Zero, default));
        Assert.IsFalse(File.Exists(destination));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            Character3DRenderer.RenderAsync(Character3DRenderer.CheckScene, destination, new CancellationToken(true)));
        Assert.IsFalse(File.Exists(destination));
        File.WriteAllText(destination, "accepted");
        await Assert.ThrowsExactlyAsync<IOException>(() =>
            Character3DRenderer.RenderAsync(Character3DRenderer.CheckScene, destination, default));
        Assert.AreEqual("accepted", File.ReadAllText(destination));
    }

    [TestMethod]
    public void AllCharacterLicenseIdsHaveTermsAndBundledAcknowledgements()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var directory = Path.Combine(AppContext.BaseDirectory, "Licenses");
        var terms = new ComponentLicenseService(directory, files.File("receipts.json"));
        using var installer = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "installer-receipt.json")));
        foreach (var id in CharacterStand.LicenseIds())
        {
            var entry = terms.Entries.Single(e => e.Id == id);
            Assert.IsFalse(string.IsNullOrWhiteSpace(entry.Terms));
            if (!id.StartsWith("character3d-", StringComparison.Ordinal)) continue;
            Assert.IsTrue(entry.Basic);
            Assert.IsTrue(installer.RootElement.EnumerateArray().Any(r =>
                r.GetProperty("Id").GetString() == id && r.GetProperty("Terms").GetString() == entry.Terms));
            foreach (var resource in entry.Texts) Assert.IsTrue(File.Exists(Path.Combine(directory, resource)));
        }
    }
}
