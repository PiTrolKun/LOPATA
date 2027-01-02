using AIHub.Services;
using AIHub.Services.Character3D;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AIHub.Tests;

[TestClass]
public sealed class Character3DProjectTests
{
    internal const string Scene = """
        {"objects":[{"kind":"box","id":"a","position":[0,0,0],"rotation":[0,0,0],"scale":[1,1,1]}],"camera":{"position":[0,-4,1],"target":[0,0,1],"projection":"orthographic","orthoHeight":2},"lights":[]}
        """;
    private static JsonElement Box => JsonSerializer.Deserialize<JsonElement>(Scene);
    private static CharacterProject First() => CharacterProject.Create("Проба","Старт",Box);

    [TestMethod]
    public void UndoThenEditForksWithoutTruncatingRedoOrMutatingSavedVersion()
    {
        var p = First();
        var edited = p.Apply(0,"edit","Первый",Box);
        var back = edited.Apply(1,"jump",p.Tip.Id);
        var fork = back.Apply(2,"edit","Второй",Box);
        fork.Validate();
        Assert.AreEqual(2,fork.Branches.Count);
        Assert.AreEqual(1,p.Revisions.Count);
        Assert.AreEqual(p.Tip.Id,fork.Active.Fork);
        Assert.AreEqual(edited.Tip.Id,fork.Branches[p.Branch].Head);
        Assert.AreNotEqual(p.Branch,fork.Branch);
        Assert.ThrowsExactly<InvalidOperationException>(()=>fork.Apply(2,"rename","Старая команда"));
        Assert.ThrowsExactly<InvalidDataException>(()=>fork.Apply(3,"jump",edited.Tip.Id));
        var again = fork.Apply(3,"switch",p.Branch).Apply(4,"jump",edited.Tip.Id);
        Assert.AreEqual(edited.Tip.Id,again.Tip.Id);
        Assert.AreEqual(edited.Tip.Id,edited.Active.Current);
    }

    [TestMethod]
    public void RejectsCyclicHistoryDanglingOutputAndUnregisteredEngines()
    {
        var p=First();
        var cycle=p with {Revisions=new(p.Revisions){[p.Tip.Id]=p.Tip with {Parent=p.Tip.Id}}};
        Assert.ThrowsExactly<InvalidDataException>(cycle.Validate);
        var other=p.Apply(0,"fork","Другой").Apply(1,"edit","Изменён",Box);
        var wrong=other with {Results=[new(p.Branch,other.Tip.Id,"render",new string('a',64)+".png",DateTimeOffset.UtcNow)]};
        Assert.ThrowsExactly<InvalidDataException>(wrong.Validate);
        foreach (var engine in new[]{"babylon","godot"})
            Assert.ThrowsExactly<NotSupportedException>(()=>SceneViewports.Create(engine));
    }

    [TestMethod]
    public void PortableProjectAndDraftSurviveFailedOverwriteAndRejectUnexpectedEntry()
    {
        var dir=Directory.CreateTempSubdirectory("Lopata3D-");
        try
        {
            var archive=new SceneArchive(dir.FullName);
            var p=First().Apply(0,"fork","Бок").Apply(1,"edit","Поворот",Box);
            var file=Path.Combine(dir.FullName,"Копия.lopata3d");
            archive.Checkpoint(p);
            archive.Save(p,file);
            Assert.AreEqual(p.Branch,archive.Recover().Branch);
            Assert.ThrowsExactly<IOException>(()=>SceneArchive.Atomic(file,s=>{s.WriteByte(3);throw new IOException();}));
            Assert.AreEqual(p.Tip.Id,archive.Open(file).Tip.Id);
            Assert.AreEqual(0,dir.GetFiles("*.part").Length);
            using(var zip=ZipFile.Open(file,ZipArchiveMode.Update))zip.CreateEntry("../unexpected");
            Assert.ThrowsExactly<InvalidDataException>(()=>archive.Open(file));
            Assert.AreEqual(p.Tip.Id,archive.Recover().Tip.Id);
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public void RetouchPreservesEveryOutsideChannelAndRejectsAnEmptySelection()
    {
        var dir=Directory.CreateTempSubdirectory("Lopata3D-");
        try
        {
            string Write(string name,byte[] pixels)
            {
                var path=Path.Combine(dir.FullName,name+".png");
                var encoder=new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(3,1,96,96,PixelFormats.Bgra32,null,pixels,12)));
                using var output=File.Create(path);
                encoder.Save(output);
                return path;
            }
            var source=Write("base",[1,2,3,0, 0,1,2,152, 47,57,67,255]);
            var paint=Write("paint",[4,4,4,255, 110,120,130,255, 10,20,30,255]);
            var mask=Write("mask",[0,0,0,0, 255,255,255,255, 0,0,0,0]);
            var dest=Path.Combine(dir.FullName,"result.png");
            var meta=First().Provenance;
            FrameRetouch.Composite(source,paint,mask,dest,meta,default);
            var expected=FrameRetouch.Read(source).Bytes;
            expected[4]=110; expected[5]=120; expected[6]=130;
            CollectionAssert.AreEqual(expected,FrameRetouch.Read(dest).Bytes);
            var empty=Write("none",new byte[12]);
            Assert.ThrowsExactly<InvalidDataException>(()=>FrameRetouch.Composite(source,paint,empty,dest,meta,default));
            Assert.ThrowsExactly<OperationCanceledException>(()=>FrameRetouch.Composite(source,paint,mask,dest,meta,new CancellationToken(true)));
            CollectionAssert.AreEqual(expected,FrameRetouch.Read(dest).Bytes);
        }
        finally { dir.Delete(true); }
    }
}
