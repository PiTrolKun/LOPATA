using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AIHub.Services.Character3D;
using SkiaSharp;

namespace AIHub.Tests;

[TestClass]
public sealed class CharacterArchiveContinuityTests
{
    private static JsonElement Scene => JsonSerializer.Deserialize<JsonElement>(Character3DProjectTests.Scene);
    private static CharacterProject Start() => CharacterProject.Create("Проект", "Вариант", Scene);
    private static byte[] Png(byte value)
    {
        using var image = new SKBitmap(8, 8);
        image.Erase(new SKColor(value, 48, 96));
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
    private static void Package(string path, params (string Key, byte[] Body)[] items)
    {
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var item in items)
        {
            using var entry = zip.CreateEntry(item.Key).Open();
            entry.Write(item.Body);
        }
    }

    [TestMethod]
    public void UndoForkAndLateFramesKeepTheirOwnerAndPortableInputOrder()
    {
        var dir = Directory.CreateTempSubdirectory("Lopata3D-copy-");
        try
        {
            var owner = new SceneArchive(Path.Combine(dir.FullName,"owner"));
            var original = Start();
            var a = original.Apply(0,"edit","A",Scene);
            var b = a.Apply(1,"jump",original.Tip.Id).Apply(2,"edit","B",Scene).Apply(3,"main","");
            var raw = Png(101);
            var source = owner.Add(raw,".png");
            var contour = owner.Add(Png(35),".png");
            var drawing = owner.Add(Png(50),".png");
            var result = new SceneResult(a.Branch, a.Tip.Id, "stylized", drawing, DateTimeOffset.UtcNow)
            {
                Inputs = new() { ["source"] = source, ["contour"] = contour, ["appearance"] = source },
                Snapshot = new(CharacterProject.Key(),null,8,8,["appearance","contour"],"003","revision","applied",null),
                Prompt = "original", Seed = 137
            };
            var retry = result with { Asset = owner.Add(Png(77),".png"), Seed = 138,
                Snapshot = result.Snapshot! with { Job = CharacterProject.Key(), Parent = drawing } };
            var complete = b with { Results = [result,retry] };
            var package = Path.Combine(dir.FullName,"portable.lopata3d");
            owner.Save(complete,package);
            using (var zip = ZipFile.OpenRead(package))
            {
                Assert.AreEqual(5, zip.Entries.Count);
                using var stream = zip.GetEntry("scene.json")!.Open();
                var manifest = JsonSerializer.Deserialize<CharacterProject>(stream, SceneArchive.Json)!;
                Assert.AreEqual(4,manifest.Files!.Length);
                var shared = manifest.Files!.Single(f => f.Sha256 == source[..64]);
                CollectionAssert.AreEquivalent(new[] { "input/appearance","input/source" },shared.Roles);
            }
            var other = new SceneArchive(Path.Combine(dir.FullName,"other"));
            var opened = other.Open(package);
            using (var thumbnail = new FileStream(other.PathFor(source), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var reopened = other.Open(package);
                Assert.AreEqual(opened.Tip.Id, reopened.Tip.Id);
                Assert.AreEqual((long)raw.Length, thumbnail.Length);
            }
            other.Checkpoint(opened);
            var restored = other.Recover();
            Assert.AreEqual(b.Branch, restored.Main);
            Assert.AreEqual(b.Tip.Id, restored.Tip.Id);
            var back = restored.Apply(4,"switch",a.Branch).Apply(5,"jump",a.Tip.Id);
            Assert.AreEqual(a.Tip.Id,back.Tip.Id);
            Assert.IsTrue(back.Results.All(r => r.Branch == a.Branch && r.Revision == a.Tip.Id));
            CollectionAssert.AreEqual(new[] { "appearance","contour" }, back.Results[0].Snapshot!.ReferenceOrder);
            Assert.AreEqual(drawing,back.Results[1].Snapshot!.Parent);
            CollectionAssert.AreEqual(raw,File.ReadAllBytes(other.PathFor(source)));
            var wrong = b with { Results = [retry] };
            Assert.ThrowsExactly<InvalidDataException>(wrong.Validate);
            var badOrder = b with { Results = [result with { Snapshot = result.Snapshot! with { ReferenceOrder = ["angles"] } }] };
            Assert.ThrowsExactly<InvalidDataException>(badOrder.Validate);
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public void InvalidCommitDoesNotDestroyTheLastTwoCheckpoints()
    {
        var dir = Directory.CreateTempSubdirectory("Lopata3D-safe-");
        try
        {
            var store = new SceneArchive(dir.FullName);
            var a = Start();
            var b = a.Apply(0,"edit","B",Scene);
            var c = b.Apply(1,"edit","C",Scene);
            store.Checkpoint(a);
            store.Checkpoint(b);
            store.Checkpoint(c);
            var missing = c with { Results = [new(c.Branch,c.Tip.Id,"render",new string('a',64)+".png",DateTimeOffset.UtcNow)] };
            Assert.ThrowsExactly<InvalidDataException>(() => store.Checkpoint(missing));
            Assert.AreEqual(c.Tip.Id,store.Recover().Tip.Id);
            File.WriteAllText(store.Recovery,"{");
            Assert.ThrowsExactly<InvalidDataException>(() => store.Recover());
            Assert.AreEqual(b.Tip.Id,store.RecoverPrevious().Tip.Id);
            Assert.AreEqual("{",File.ReadAllText(store.Recovery));
        }
        finally { dir.Delete(true); }
    }

    [STATestMethod, DoNotParallelize]
    public void StagingAndFailedViewportOrCheckpointDoNotTakeOwnershipOfAnotherDraft()
    {
        var dir = Directory.CreateTempSubdirectory("Lopata3D-switch-");
        var window = new Character3DWindow(() => throw new InvalidOperationException("No viewport in this test."));
        try
        {
            var live = new SceneArchive(Path.Combine(dir.FullName,"live"));
            var author = new SceneArchive(Path.Combine(dir.FullName,"author"));
            var copy = new SceneArchive(Path.Combine(dir.FullName,"copy"));
            var current = Start();
            var input = Start();
            author.Checkpoint(input);
            var originalBytes = File.ReadAllBytes(author.Recovery);
            window.StageOpen(live,current,null);
            window.FinishOpen(true);
            Assert.IsTrue(window.HasDraft("live"));
            Assert.ThrowsExactly<InvalidOperationException>(() => window.StageOpen(author,input,null));
            window.StageOpen(copy,copy.RestoreDraft(author,false,_ => null),null);
            window.FinishOpen(false);
            Assert.IsTrue(window.HasDraft("live"));
            Assert.IsFalse(File.Exists(copy.Recovery));
            var missing = input with { Results = [new(input.Branch,input.Tip.Id,"render",new string('a',64)+".png",DateTimeOffset.UtcNow)] };
            window.StageOpen(copy,missing,null);
            Assert.ThrowsExactly<InvalidDataException>(() => window.FinishOpen(true));
            window.FinishOpen(false);
            Assert.IsTrue(window.HasDraft("live"));
            Assert.AreEqual(current.Id,live.Recover().Id);
            var collision = new SceneArchive(Path.Combine(dir.FullName,"collision"));
            window.StageOpen(collision,input,null);
            collision.Checkpoint(current);
            Assert.Throws<IOException>(() => window.FinishOpen(true));
            window.FinishOpen(false);
            Assert.IsTrue(window.HasDraft("live"));
            Assert.AreEqual(current.Id,collision.Recover().Id);
            window.StageOpen(copy,input,null);
            window.FinishOpen(true);
            Assert.IsTrue(window.HasDraft("copy"));
            Assert.AreEqual(input.Id,copy.Recover().Id);
            CollectionAssert.AreEqual(originalBytes,File.ReadAllBytes(author.Recovery));
        }
        finally { window.Close(); dir.Delete(true); }
    }

    [TestMethod]
    public void LegacyDraftLoadsWithoutAnIndexAndFutureVersionOnlyExposesTitle()
    {
        var dir = Directory.CreateTempSubdirectory("Lopata3D-schema-");
        try
        {
            var store = new SceneArchive(dir.FullName);
            var p = Start();
            var legacy = JsonSerializer.SerializeToUtf8Bytes(p, SceneArchive.Json);
            var file = Path.Combine(dir.FullName,"test.lopata3d");
            Package(file,("scene.json",legacy));
            var bytes = File.ReadAllBytes(file);
            Assert.AreEqual(p.Id,store.Open(file).Id);
            CollectionAssert.AreEqual(bytes,File.ReadAllBytes(file));
            Package(file,("scene.json","{\"schema\":28,\"name\":\"Future\",\"objects\":null}"u8.ToArray()));
            bytes = File.ReadAllBytes(file);
            var version = Assert.ThrowsExactly<FutureSceneException>(() => store.Open(file));
            Assert.AreEqual(28,version.Schema);
            Assert.AreEqual("Future",version.Title);
            CollectionAssert.AreEqual(bytes,File.ReadAllBytes(file));
            foreach (var text in new[] { "{", "{}", "{\"schema\":1,\"schema\":1}", "{\"schema\":0}",
                Encoding.UTF8.GetString(legacy).Replace("\"schema\":1,", "",StringComparison.Ordinal) })
            {
                Package(file,("scene.json",Encoding.UTF8.GetBytes(text)));
                Assert.ThrowsExactly<InvalidDataException>(() => store.Open(file));
            }
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public void InvalidEntryListAndChangedResourceNeverPublishAPartialProject()
    {
        var dir = Directory.CreateTempSubdirectory("Lopata3D-assets-");
        try
        {
            var store = new SceneArchive(Path.Combine(dir.FullName,"incoming"));
            var old = Start();
            store.Checkpoint(old);
            var source = new SceneArchive(Path.Combine(dir.FullName,"source"));
            var p = Start();
            var raw = Png(1);
            var image = source.Add(raw,".png");
            var second = source.Add(Png(2),".png");
            var result = new SceneResult(p.Branch,p.Tip.Id,"hybrid",image,DateTimeOffset.UtcNow)
                { Inputs = new() { ["mask"] = second, ["source"] = image } };
            var file = Path.Combine(dir.FullName,"test.lopata3d");
            var manifest = JsonSerializer.SerializeToUtf8Bytes(p with { Results = [result] },SceneArchive.Json);
            (string,byte[]) scene = ("scene.json",manifest), asset = ("assets/" + image,raw);
            void Reject(params (string,byte[])[] entries)
            {
                Package(file,entries);
                Assert.ThrowsExactly<InvalidDataException>(() => store.Open(file));
                Assert.AreEqual(old.Tip.Id,store.Recover().Tip.Id);
                Assert.IsFalse(File.Exists(store.PathFor(image)));
                Assert.AreEqual(0,dir.GetFiles("*.part",SearchOption.AllDirectories).Length);
            }
            Reject(scene,scene);
            Reject(asset);
            Reject(scene,asset);
            Reject(scene,asset,("assets/" + second,Png(3)));
            Reject(scene,asset,("../other",raw));
            Reject(scene,asset,("https://example.invalid/a.png",raw));
            Package(file,scene,asset);
            var before = File.ReadAllBytes(file);
            Assert.ThrowsExactly<InvalidDataException>(() => store.Open(file,_ => source.PathFor(image)));
            Assert.ThrowsExactly<OperationCanceledException>(() => store.Open(file,_ => null));
            var repaired = store.Open(file,source.PathFor);
            Assert.AreEqual(p.Id,repaired.Id);
            Assert.IsTrue(store.RestoredMissingFiles);
            CollectionAssert.AreEqual(Png(2),File.ReadAllBytes(store.PathFor(second)));
            CollectionAssert.AreEqual(before,File.ReadAllBytes(file));
            store.Checkpoint(repaired);
            File.Delete(store.PathFor(second));
            var clone = new SceneArchive(Path.Combine(dir.FullName,"restored"));
            Assert.AreEqual(p.Id,clone.RestoreDraft(store,false,source.PathFor).Id);
            Assert.IsFalse(File.Exists(store.PathFor(second)));
            CollectionAssert.AreEqual(Png(2),File.ReadAllBytes(clone.PathFor(second)));
            Assert.ThrowsExactly<InvalidDataException>(() => source.Add(raw,".webp"));
            Assert.ThrowsExactly<InvalidDataException>(() => source.Add(raw,".glb"));
        }
        finally { dir.Delete(true); }
    }
}
