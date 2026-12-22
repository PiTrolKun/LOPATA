using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Services.SongClip;
using Direction = AIHub.Services.SongClip.SongClipDirectionReference;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipDirectionReferenceTests
{
    private static SongClipReference Singer() => Direction.Create("attachments/turnaround.png", "Исполнитель песни, гитарист.",
        new() { Layout = "views", Views = 5, Gender = "male", Lead = true, Role = "leadVocal", CanPlay = true, Fidelity = "strict" });
    private static SongClipAttempt Attempt(params SongClipReference[] refs) => new(Guid.NewGuid().ToString("N"),
        Guid.NewGuid().ToString("N"), "attachments/song.wav", refs[0].File, "Song", "", "", new(), "models", 2)
        { NewDirection = true, References = refs, PlanningVersion = SongClipVisualProtocol.Version };

    [TestMethod]
    public void FiveAnglesAndAnotherPhotoOfSameSingerDescribeOneIdentity()
    {
        var singer = Singer();
        var second = Direction.Create("attachments/detail.png", "Деталь костюма.",
            new() { Category = "appearance", EntityId = singer.Direction!.EntityId });
        var bystander = Direction.Create("attachments/guest.png", "Смотрит из зала.",
            new() { Category = "support", Gender = "female" });
        var attempt = Attempt(singer, second, bystander);
        SongClipReferences.ValidateNewAttempt(attempt);
        Assert.IsTrue(singer.Direction.CanSing);
        Assert.AreEqual("performer", singer.Kind);
        Assert.AreEqual("object", bystander.Kind);
        using var cards = JsonDocument.Parse(Direction.Context(attempt));
        var root = cards.RootElement;
        Assert.AreEqual(1, root[0].GetProperty("uniqueSubjects").GetInt32());
        Assert.AreEqual(5, root[0].GetProperty("views").GetInt32());
        Assert.IsTrue(root[0].GetProperty("permissions").GetProperty("playInstrument").GetBoolean());
        Assert.IsFalse(root[2].GetProperty("permissions").GetProperty("sing").GetBoolean());
        Assert.AreEqual(1, root[1].GetProperty("sameEntityAsPicture").GetInt32());
        Assert.IsFalse(root[2].TryGetProperty("sameEntityAsPicture", out _));
        var shot = new SongClipMontageShot(1, 0, 6, "<Subject 1> performing.", [], "cut", true, [1,2], "medium", "eye");
        var hints = Direction.H3(attempt, shot);
        StringAssert.Contains(hints, "One identity");
        StringAssert.Contains(hints, "<Subject 2> is another view of <Subject 1>");
        Assert.IsFalse(hints.Contains("<Subject 3>"));
        Assert.AreEqual("", Direction.H3(attempt, shot with { Prompt = "<Subject 1.1> on stage.", ReferenceIndices = [1] }));
        StringAssert.Contains(Direction.H3(attempt, shot with { Prompt = "<Subject 3>", ReferenceIndices = [3] }), "No speech or singing");
        Assert.AreEqual("", Direction.H3(attempt with { NewDirection = false }, shot));
        Assert.AreEqual("", Direction.Context(attempt with { NewDirection = false }));
        Assert.IsFalse(JsonSerializer.Serialize(new SongClipReference("a.png", "world", "London")).Contains("Direction"));
    }

    [TestMethod]
    public void InvalidCountsAndRolesNeverReachPlanner()
    {
        foreach (var bad in new SongClipDirectionCard[] {
            new() { Category = "world", CanSing = true }, new() { Category = "object", Role = "dance" },
            new() { Layout = "group", Subjects = 1 }, new() { Layout = "group", Gender = "male" },
            new() { Layout = "views", Subjects = 5, Views = 5 }, new() { Layout = "views", Views = 1 },
            new() { Layout = "single", Views = 2 }, new() { Subjects = -1 }, new() { Fidelity = "unknown" },
            new() { EntityId = "../path" }
        }) Assert.Throws<InvalidDataException>(() => Direction.Create("img.jpg", "role", bad));
        var group = Direction.Create("extras.jpg", "Audience", new() { Category = "crowd", Layout = "group", Subjects = 6 });
        var attempt = Attempt(group);
        SongClipReferences.ValidateNewAttempt(attempt);
        Assert.Throws<InvalidDataException>(() => SongClipReferences.ValidateNewAttempt(Attempt(group with { Direction = null })));
        Assert.Throws<InvalidDataException>(() => Direction.ReadVision("{}", group, new string('a',64)));
    }

    [TestMethod]
    public void PartOfGroupAndTraitOverridesRoundTripWithoutChangingOtherCards()
    {
        var all = Direction.Create("attachments/group.png", "Артистка в центре.", new()
        {
            Category = "lead", Layout = "group", Subjects = 4, GroupPart = "center", Gender = "female",
            Traits = SongClipDirectionTraits.From(new Dictionary<string, string>
                { ["face"] = "strict", ["pose"] = "free", ["background"] = "ignore" })
        });
        var restored = JsonSerializer.Deserialize<SongClipReference>(JsonSerializer.Serialize(all))!;
        Assert.AreEqual(all, restored);
        var before = Direction.InputKey(restored, "image");
        var right = restored with { Direction = restored.Direction! with { GroupPart = "right" } };
        Assert.AreNotEqual(before, Direction.InputKey(right, "image"));
        Assert.AreEqual(before, Direction.InputKey(restored with { Direction = restored.Direction with { Traits = null } }, "image"));
        var attempt = Attempt(restored);
        var shot = new SongClipMontageShot(1, 0, 7, "<Subject 1>", [], "cut", false, [1], "medium", "eye");
        var prompt = Direction.H3(attempt, shot);
        StringAssert.Contains(prompt, "center");
        StringAssert.Contains(prompt, "Do not borrow: background");
        StringAssert.Contains(prompt, "Match exactly: face");
        StringAssert.Contains(prompt, "May change: pose");
        StringAssert.Contains(Direction.VisionPrompt(restored, false), "center");
        StringAssert.Contains(Direction.Context(attempt), "\"face\":\"strict\"");
        Assert.Throws<InvalidDataException>(() => Direction.Validate(restored with
            { Direction = restored.Direction with { Category = "style" }, Kind = "world" }));
        Assert.Throws<InvalidDataException>(() => Direction.Create("x", "y", new() { GroupPart = "right" }));
        Assert.IsFalse(JsonSerializer.Serialize(Singer()).Contains("GroupPart"));
        Assert.IsFalse(JsonSerializer.Serialize(Singer()).Contains("Traits"));
    }

    [TestMethod]
    public async Task ReadingIsBoundToImageAndCastWhileManualCorrectionsPersistSeparately()
    {
        using var files = new MusicProjectTests.Files();
        var store = new SongClipStore(files.Root);
        var singer = Singer();
        var content = new byte[] { 1, 2, 3 };
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        var reading = Direction.ReadVision("""{"visible":"Тёмный жилет","details":"Карманы","possible":"Открыть","unknown":"Материал"}""", singer, hash);
        singer = singer with { Direction = singer.Direction! with { Reading = reading, Notes = "Карманов нет." } };
        var attempt = Attempt(singer);
        var path = store.Resolve(attempt.ProjectId, singer.File);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, content);
        Assert.IsTrue(Direction.IsCurrent(singer, path));
        var before = await SongClipReferences.HashAsync(attempt, store, default);
        var evidence = Direction.SaveEvidence(store, attempt.ProjectId, singer);
        using var doc = JsonDocument.Parse(File.ReadAllText(evidence));
        Assert.AreEqual(2, doc.RootElement.GetProperty("origin").GetProperty("Models").GetArrayLength());
        var loaded = JsonSerializer.Deserialize<SongClipAttempt>(JsonSerializer.Serialize(attempt))!;
        Assert.AreEqual(singer, loaded.References!.Single());
        CollectionAssert.AreEqual(new[] { reading.Model, reading.Projector }, Direction.Models(loaded));
        var writer = Direction.Context(loaded);
        StringAssert.Contains(writer, "Тёмный жилет");
        StringAssert.Contains(writer, "Карманов нет.");
        var clearer = singer with { Direction = singer.Direction with { Fidelity = "basis" } };
        Assert.AreEqual(reading, Direction.Active(clearer));
        Assert.AreNotEqual(before, await SongClipReferences.HashAsync(attempt with { References = [clearer] }, store, default));
        Assert.IsNull(Direction.Active(singer with { Description = "Другая роль." }));
        Assert.IsNull(Direction.Active(singer with { Direction = singer.Direction with { Gender = "female" } }));
        await File.WriteAllBytesAsync(path, [2, 3, 4]);
        Assert.IsFalse(Direction.IsCurrent(singer, path));
        await Assert.ThrowsAsync<InvalidDataException>(() => SongClipReferences.HashAsync(attempt, store, default));
    }
}
