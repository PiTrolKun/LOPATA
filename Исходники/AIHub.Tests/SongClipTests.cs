using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass,DoNotParallelize]
public sealed class SongClipTests
{
    [TestMethod]
    public async Task ProjectOwnsAttachmentsAndAttemptSettingsAreIndependent()
    {
        using var f=new VideoPreparationTests.TestFiles();var store=new SongClipStore(f.File("projects"));var project=new SongClipProject{Name="Test"};
        var source=f.File("source.wav");await File.WriteAllBytesAsync(source,[1,2,3,4]);
        project.Song=await store.ImportAsync(project.Id,source,CancellationToken.None);project.Lyrics="Original lyrics";store.Save(project);
        File.Delete(source);var loaded=store.Load(project.Id);CollectionAssert.AreEqual(new byte[]{1,2,3,4},File.ReadAllBytes(store.Resolve(loaded.Id,loaded.Song)));
        Assert.AreEqual("Original lyrics",loaded.Lyrics);Assert.Throws<InvalidDataException>(()=>store.Folder("../outside"));
        Assert.Throws<InvalidDataException>(()=>store.Resolve(loaded.Id,"../outside"));
        var snapshot=loaded.Settings with{};loaded.Settings.Steps=40;Assert.AreEqual(20,snapshot.Steps);
        Assert.AreEqual(1,store.List().Count);
    }
    [TestMethod]
    public void TimingsPreserveLrcLineBoundariesAndNeverInventWordAlignment()
    {
        var rows=GlitchframeRunner.ParseTimings("[00:01.20]One line\n[00:03.40]Another line");
        using var json=JsonDocument.Parse(JsonSerializer.Serialize(rows));var a=json.RootElement[0];
        Assert.AreEqual("One line",a.GetProperty("word").GetString());Assert.AreEqual(1.2,a.GetProperty("t_start").GetDouble(),.00001);
        Assert.AreEqual(3.4,a.GetProperty("t_end").GetDouble(),.00001);Assert.AreEqual(0,GlitchframeRunner.ParseTimings("No timings").Length);
    }
    [TestMethod]
    public void ComponentsHavePinnedSourcesAndAllNavigationTranslations()
    {
        var parts=GlitchframeComponents.Parts;Assert.AreEqual(3,parts.Length);
        foreach(var p in parts)foreach(var f in p.Files){Assert.AreEqual(64,f.Sha256.Length);Assert.IsTrue(f.SizeBytes>0);Assert.IsTrue(f.SourceUrl.StartsWith("https://",StringComparison.Ordinal));}
        var video=ScenarioNavigationCatalog.Children("creation_video").ToArray();
        Assert.AreEqual(ScenarioNavigationCatalog.VideoGeneration,video[0].Id);Assert.AreEqual(ScenarioNavigationCatalog.SongClip,video[1].Id);
        foreach(var lang in new[]{"ru","en"}){var l=new LocalizationService();l.Load(lang);Assert.AreNotEqual("SongClip.Title",l.T("SongClip.Title"));Assert.AreNotEqual("Cloud.Description.song_clip",l.T("Cloud.Description.song_clip"));}
        Assert.IsTrue(GlitchframeComponents.Read<PinnedTreeFile[]>("LibraryTree").All(p=>p.Path.StartsWith("Lib/",StringComparison.Ordinal)||p.Path.StartsWith("Scripts/",StringComparison.Ordinal)||p.Path.StartsWith("Include/",StringComparison.Ordinal)));
    }
}
