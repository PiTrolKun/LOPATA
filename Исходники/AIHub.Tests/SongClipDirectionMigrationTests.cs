using System.IO;
using System.Text.Json;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipDirectionMigrationTests
{
    [TestMethod]
    public void PreserveFileOrderExistingCardsRolesDescriptionsAndCharacterViews()
    {
        var known = SongClipDirectionReference.Create("known.png", "Silent guest",
            new() { Category = "support", Name = "Guest", Rules = "Keep the blue scarf" }) with
        { CharacterId = "guest", CharacterImageId = "portrait" };
        SongClipReference[] old =
        [
            new("one.png", "performer", "Исполнительница") { CharacterId = "artist", CharacterImageId = "one" },
            new("two.png", "world", "Летний луг"),
            new("three.png", "performer", "Профиль") { CharacterId = "artist", CharacterImageId = "two" },
            new("object.png", "object", "Мотоцикл"),
            known,
            new("guest.png", "object", "Гость") { CharacterId = "guest", CharacterImageId = "side" }
        ];
        var original = JsonSerializer.Serialize(old);
        var cards = SongClipDirectionMigration.Cards(old);
        Assert.AreEqual(original, JsonSerializer.Serialize(old));
        CollectionAssert.AreEqual(cards, SongClipDirectionMigration.Cards(cards));
        Assert.AreSame(known, cards[4]);
        Assert.AreEqual(known.Direction!.EntityId, cards[5].Direction!.EntityId);
        Assert.AreEqual(cards[0].Direction!.EntityId, cards[2].Direction!.EntityId);
        Assert.AreNotEqual(cards[0].Direction!.EntityId, cards[4].Direction!.EntityId);
        Assert.IsTrue(cards[0].Direction!.CanSing);
        Assert.IsFalse(cards[3].Direction!.CanSing);
        for (var i = 0; i < old.Length; i++)
        {
            Assert.AreEqual(old[i], cards[i] with { Direction = old[i].Direction });
            Assert.IsFalse(SongClipDirectionMigration.Missing(cards[i]));
            Assert.IsNull(cards[i].Direction!.Reading);
            SongClipDirectionReference.Validate(cards[i]);
        }
    }

    [TestMethod]
    public void FileOnlyAndEmptyDescriptionsStillRequireUserInput()
    {
        var project = new SongClipProject { Reference = "old.png" };
        var old = SongClipReferences.For(project);
        var inherited = SongClipDirectionMigration.Cards([old.Single(), new("guest.png", "performer", " ")]);
        Assert.IsTrue(inherited.All(SongClipDirectionMigration.Missing));
        Assert.IsNull(inherited[0].Direction);
        Assert.AreEqual("performer", inherited[1].Direction!.Category);
        Assert.AreEqual(" ", inherited[1].Description);
        Assert.IsNull(project.References);
    }

    [TestMethod]
    public void RetireOnlyLegacyPreparationWithoutTouchingVideoOrDirectedDrafts()
    {
        var project = SongClipProject.CreateDraft();
        var old = new SongClipAttempt(Guid.NewGuid().ToString("N"), project.Id, "song.wav", "", "Summer",
            "", "", project.Settings, "", 2)
        { Model = project.Model };
        var job = new SongClipScriptJob(old, "1", "executor");
        var state = new BackgroundOperationState
        {
            Kind = SongClipScreenwriter.Kind,
            Project = project.Id,
            Phase = BackgroundOperationPhase.Paused,
            Input = JsonSerializer.SerializeToElement(job),
            Title = "Draft"
        };
        Assert.IsTrue(SongClipAttemptRetirement.LegacyPreparation(state));
        Assert.IsFalse(SongClipAttemptRetirement.LegacyPreparation(state with { Kind = H3MusicRunner.Kind }));
        Assert.IsFalse(SongClipAttemptRetirement.LegacyPreparation(state with { Project = "unrelated" }));
        Assert.IsFalse(SongClipAttemptRetirement.LegacyPreparation(state with
        { Input = JsonSerializer.SerializeToElement(job with { Attempt = old with { NewDirection = true } }) }));
        var video = state with { Kind = H3MusicRunner.Kind, Input = JsonSerializer.SerializeToElement(old) };
        Assert.IsFalse(SongClipAttemptRetirement.LegacyPreparation(video));
        Assert.IsNull(SongClipAttemptRetirement.RetiredAttempt(video));
    }

    [TestMethod]
    public async Task StartingWithAnOldDraftSkipsItAndLeavesItUntouchedUntilReplacement()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var project = SongClipProject.CreateDraft();
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), project.Id, "song.wav", "", "Summer",
            "", "", project.Settings, "", 2)
        { Model = project.Model, NewDirection = true };
        var file = store.Resolve(project.Id, "screenwriter/script.json");
        SongClipStore.Atomic(file, new SongClipScreenwriterState
        {
            Analysis = new(),
            SourceBinding = "legacy",
            Versions = [new() { Model = "executor" }]
        });
        var before = File.ReadAllBytes(file);
        var script = new SongClipScreenwriter(attempt, store);
        await script.TryLoadAsync(CancellationToken.None);
        Assert.IsNull(script.State);
        script.Save();
        CollectionAssert.AreEqual(before, File.ReadAllBytes(file));
        Assert.HasCount(1, Directory.GetFiles(Path.GetDirectoryName(file)!));
    }
}
