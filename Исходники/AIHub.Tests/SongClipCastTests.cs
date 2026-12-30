using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipCastTests
{
    private static SongClipReference Portrait() => SongClipDirectionReference.Create("portrait.png",
        "Поёт на сцене", new() { Name = "Лёша", Role = "leadVocal", CountInFrame = "1" });
    private static SongClipReference Pair() => SongClipDirectionReference.Create("pair.png",
        "Исполнитель и героиня", new() { Name = "Герои", Role = "leadVocal", CountInFrame = "2" });
    private static string Hash(int i) => new((char)('a' + i), 64);
    private static SongClipAttempt Attempt(params SongClipReference[] refs) =>
        new(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), "song.wav", refs[0].File,
            "Song", "", "", new(), "models", 2)
        { NewDirection = true, References = refs, PlanningVersion = SongClipVisualProtocol.Version };

    [TestMethod]
    public void SoloCutsExcludeOnlyTheConfirmedUnseenPartnerAndNeverRewriteAnEdit()
    {
        var portrait = Portrait();
        var pair = SongClipCast.Link(Pair(), portrait, "left", "right", "Anna", false, Hash(1), Hash(0));
        var attempt = Attempt(portrait, pair);
        var shot = new SongClipMontageShot(41, 10, 4,
            "The crowd cheers. In a close-up, <Subject 1> closes his eyes and sings.", [], "continue",
            true, [1, 2], "close_up", "eye_level");
        var solo = SongClipSceneCast.Resolve(attempt, shot);
        CollectionAssert.AreEqual(new[] { 1 }, solo.ReferenceIndices);
        Assert.IsFalse(SongClipMontageProtocol.CanContinue(shot, solo));
        SongClipSceneCast.Check(attempt, solo);
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipSceneCast.Check(attempt, shot));
        CollectionAssert.AreEqual(new[] { 1, 2 }, shot.ReferenceIndices);
        foreach (var cue in new[] { "A woman enters the frame.", "Anna takes his arm.", "They dance.",
                     "<Subject 2> smiles.", "His hand touches her shoulder." })
        {
            var meeting = shot with { Prompt = shot.Prompt + " " + cue };
            Assert.AreSame(meeting, SongClipSceneCast.Resolve(attempt, meeting));
            SongClipSceneCast.Check(attempt, meeting);
        }
        var duet = SongClipCast.Link(Pair(), portrait, "left", "right", "Anna", true, Hash(1), Hash(0));
        Assert.AreSame(shot, SongClipSceneCast.Resolve(Attempt(portrait, duet), shot));
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipSceneCast.Check(attempt,
            shot with { Prompt = "<Subject 1> sings. <Subject 2> remains off-screen." }));
        var style = pair with { Direction = pair.Direction! with { Category = "style" } };
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipSceneCast.Check(Attempt(portrait, style),
            shot with { Prompt = "<Subject 2> walks on stage." }));
    }

    [TestMethod]
    [DataRow("left", "right", false)]
    [DataRow("right", "left", true)]
    [DataRow("foreground", "background", false)]
    public void GroupMemberAndPortraitRemainIndependentlySelectable(string position, string selected, bool duet)
    {
        var singer = Portrait();
        var pair = Pair();
        var old = JsonSerializer.Serialize(pair);
        Assert.IsFalse(old.Contains("CastReview"));
        SongClipDirectionReference.Validate(JsonSerializer.Deserialize<SongClipReference>(old)!);
        var issue = SongClipCast.Inspect([singer, pair], 1, Hash);
        Assert.AreEqual("Count", issue?.Reason);
        CollectionAssert.AreEqual(new[] { 0 }, issue!.Portraits);
        var partner = SongClipCast.Link(pair, singer, position, selected, "Лена", duet, Hash(1), Hash(0));
        Assert.AreNotEqual(singer.Direction!.EntityId, partner.Direction!.EntityId);
        Assert.AreEqual("1", partner.Direction.CountInFrame);
        Assert.AreEqual(2, partner.Direction.Subjects);
        Assert.AreEqual(duet, partner.Direction.CanSing);
        Assert.AreEqual(position == "foreground" ? null : selected, SongClipDirectionReference.PortraitHalf(partner.Direction));
        Assert.IsNull(SongClipDirectionReference.PortraitHalf(partner.Direction with { Subjects = 3 }));
        Assert.IsNull(SongClipDirectionReference.PortraitHalf(pair.Direction));
        Assert.AreEqual(duet ? "performer" : "object", partner.Kind);
        Assert.IsNull(SongClipCast.Inspect([singer, partner], 1, Hash));
        Assert.AreEqual("Changed", SongClipCast.Inspect([singer, partner], 1, i => i == 0 ? Hash(2) : Hash(1))?.Reason);
        Assert.AreEqual("Changed", SongClipCast.Inspect([partner], 0, _ => Hash(1))?.Reason);
        Assert.IsNull(SongClipCast.Inspect([partner, singer], 0, i => Hash(1 - i)));
        var attempt = Attempt(singer, partner);
        StringAssert.Contains(SongClipDirectionReference.Context(attempt), "represented by picture 1");
        StringAssert.Contains(SongClipReferenceBrief.Input(attempt), "represented by picture 1");
        var shot = new SongClipMontageShot(1, 0, 5, "They embrace.", [], "fresh", true, [1, 2], "medium", "eye");
        var together = SongClipDirectionReference.H3(attempt, shot);
        StringAssert.Contains(together, $"The {position} person in this photo is already represented by <Subject 1>");
        Assert.IsFalse(together.Contains("Count on screen: 2"));
        var alone = SongClipDirectionReference.H3(attempt, shot with { ReferenceIndices = [2], PerformerVisible = false });
        Assert.IsFalse(alone.Contains("<Subject 1>"));
        StringAssert.Contains(alone, $"Exclude the {position} person");
        Assert.AreEqual(!duet, alone.Contains("singing"));
        Assert.AreEqual(old, JsonSerializer.Serialize(pair));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            SongClipCast.Link(pair, singer, position, position, "Лена", duet, Hash(1), Hash(0)));
    }

    [TestMethod]
    public void RespectsDifferentPeopleDuplicatesViewsAndManualGroupSelection()
    {
        var a = Portrait();
        var b = Portrait() with { File = "b.png" };
        Assert.AreEqual("Name", SongClipCast.Inspect([a, b], 1, Hash)?.Reason);
        var other = SongClipCast.Confirm(b, Hash(1));
        Assert.IsNull(SongClipCast.Inspect([a, other], 1, Hash));
        Assert.AreNotEqual(a.Direction!.EntityId, other.Direction!.EntityId);
        var alternate = SongClipDirectionReference.Create("turnaround.png", "Три ракурса",
            a.Direction with { Layout = "views", Views = 3 });
        var twins = SongClipDirectionReference.Create("twins.png", "The twins", new() { CanDuplicate = true, CountInFrame = "2" });
        var detail = SongClipDirectionReference.Create("detail.png", "Clothing", new() { Category = "style" });
        var group = SongClipDirectionReference.Create("group.png", "Group", new() { Layout = "group", Subjects = 4,
            GroupPart = "center", CountInFrame = "1" });
        foreach (var item in new[] { alternate, twins, detail, group })
            Assert.IsNull(SongClipCast.Inspect([a, item], 1, Hash));
        var full = SongClipCast.Separate(Pair(), Hash(1), true, false);
        Assert.AreEqual("group", full.Direction!.Layout);
        Assert.AreEqual("2", full.Direction.CountInFrame);
        Assert.IsNull(SongClipCast.Inspect([a, full], 1, Hash));
        var probable = SongClipDirectionReference.Create("ambiguous.png", "Мужчина и женщина", new());
        Assert.AreEqual("Several", SongClipCast.Inspect([a, probable], 1, Hash)?.Reason);
    }

    [TestMethod]
    public async Task CopyPreservesOriginalAndRoundTripsTheChoiceThroughArchive()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var project = SongClipProject.CreateDraft();
        project.Name = "Original";
        var source = files.File("song.wav");
        SongClipUltraBenchmark.WriteBacking(source);
        project.Song = await store.ImportAsync(project.Id, source, default);
        static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
        string Linked(string name, byte[] bytes)
        {
            var path = files.File(name);
            File.WriteAllBytes(path, bytes);
            var link = $"sources/{Digest(bytes)}.json";
            SongClipStore.Atomic(Path.Combine(store.Folder(project.Id), link), path);
            return link;
        }
        byte[] first = [255, 216, 255, 1], second = [255, 216, 255, 2];
        var a = Portrait() with { File = Linked("one.jpg", first) };
        var b = Pair() with { File = Linked("two.jpg", second) };
        project.References = [a, b];
        project.Reference = a.File;
        store.Save(project);
        var script = store.Resolve(project.Id, "screenwriter/script.json");
        SongClipStore.Atomic(script, new { saved = true });
        var before = File.ReadAllText(script);
        var reviewed = SongClipCast.Link(b, a, "left", "right", "Лена", false, Digest(second), Digest(first));
        var archive = new SongClipProjectArchive(store);
        var copy = await archive.CopyCastAsync(project, [a, reviewed], "Copy", default);
        Assert.AreNotEqual(project.Id, copy.Id);
        Assert.AreEqual(b, store.Load(project.Id).References![1]);
        Assert.AreEqual(before, File.ReadAllText(script));
        Assert.IsFalse(File.Exists(store.Resolve(copy.Id, "screenwriter/script.json")));
        Assert.AreNotEqual(store.Resolve(project.Id, b.File), store.Resolve(copy.Id, b.File));
        var zip = files.File("copy.zip");
        await archive.ExportAsync(copy, zip, false, default);
        var moved = await archive.ImportAsync(zip, false, default);
        var restored = moved.References!;
        Assert.AreEqual(reviewed, restored[1]);
        Assert.IsNull(SongClipCast.Inspect(restored, 1, i => Digest(File.ReadAllBytes(store.Resolve(moved.Id, restored[i].File)))));
    }

    [STATestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public void DialogRequiresExplicitDifferentPositions(string language)
    {
        var locale = new LocalizationService();
        locale.Load(language);
        SongClipReference[] cards = [Portrait(), Pair()];
        var issue = SongClipCast.Inspect(cards, 1, Hash)!;
        var dialog = new SongClipCastWindow(null, locale.T, cards, issue, i => cards[i].File, Hash, true, true);
        T Find<T>(string key) where T : FrameworkElement => ScenarioNavigationTests.LogicalDescendants(dialog)
            .OfType<T>().Single(x => AutomationProperties.GetAutomationId(x) == SongClipCastWindow.Prefix + key);
        Assert.IsFalse(Find<Button>("Link").IsEnabled);
        Find<ComboBox>("Other").SelectedIndex = 0;
        Find<ComboBox>("Selected").SelectedIndex = 0;
        Assert.IsFalse(Find<Button>("Link").IsEnabled);
        Find<ComboBox>("Selected").SelectedIndex = 2;
        Assert.IsTrue(Find<Button>("Link").IsEnabled);
        Assert.IsNotNull(Find<Button>("OpenSaved"));
        dialog.Close();
    }
}
