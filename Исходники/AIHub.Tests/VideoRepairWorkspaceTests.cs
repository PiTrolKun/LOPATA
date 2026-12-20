using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.VideoRepair;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class VideoRepairWorkspaceTests
{
    string local = null!;

    [TestInitialize]
    public void Start() => local = Directory.CreateTempSubdirectory("ЛОПАТА-VRP-").FullName;

    [TestCleanup]
    public void End() => Directory.Delete(local,true);

    VideoRepairSession Session() => new(VrpStore.Create(Path.Combine(local,"Мой проект.lopataVRP")),
        new VideoRepairComponents("",0,k=>k),new VideoRepairMedia(""));

    [STATestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public void NewProjectOffersImportBeforeEditing(string lang)
    {
        using var root = ManagedWorkStorage.Use(new(local,() => new()));
        var language=new LocalizationService(); language.Load(lang);
        var owner=new Window();
        using var session=Session();
        using var view=new VideoRepairView(owner,language.T,session,new VideoRepairComponents("",0,language.T),_=>{});
        view.LoadAsync().GetAwaiter().GetResult();
        view.Measure(new Size(1080,700));
        view.Arrange(new Rect(0,0,1080,700));
        Assert.AreEqual(Visibility.Collapsed,((Grid)view.FindName("Studio")).Visibility);
        Assert.IsFalse(((Button)view.FindName("Export")).IsEnabled);
        foreach (var name in new[]{"Import","Track","Projects","Detail","UseCrop","Expression","Generate","Surface","Accept","MoveFrame","LoopRange","Unaccept","ReturnPreview"})
        {
            var button=(Button)view.FindName(name);
            var label=AutomationProperties.GetName(button);
            Assert.IsFalse(string.IsNullOrWhiteSpace(label) || label.Contains("VideoRepair."),name);
        }
        foreach (var name in new[]{"FilmScroll","FrameHorizontal","FrameVertical"})
        {
            var bar=(System.Windows.Controls.Primitives.ScrollBar)view.FindName(name);
            Assert.AreEqual(Visibility.Collapsed,bar.Visibility);
            StringAssert.StartsWith(AutomationProperties.GetAutomationId(bar),"VideoRepair.");
            var label=AutomationProperties.GetName(bar);
            Assert.IsFalse(string.IsNullOrWhiteSpace(label) || label.Contains("VideoRepair."),name);
        }
        Assert.IsEmpty(session.Project.Layers);
        Assert.AreEqual("",session.Source);
        owner.Close();
    }

    [TestMethod]
    public void ReviewOpensOnAVisibleTargetInsideTheOption()
    {
        static VrpAnchor Anchor(int frame,bool protect=false,bool subtract=false,bool hidden=false) => new()
        {
            Frame=frame, Invisible=hidden,
            Strokes=[new VrpStroke{Protect=protect,Subtract=subtract,Points=[new VrpPoint(.5,.4)]}]
        };
        var edit=new VrpEdit {StartFrame=1078,EndFrame=1179,
            Anchors=[Anchor(1077),Anchor(1179),Anchor(1128,true),Anchor(1127,false,true),
                Anchor(1129,hidden:true),Anchor(1118),Anchor(1119)]};
        Assert.AreEqual(1119,VideoRepairView.ReviewFrame(edit));
        edit.Anchors.RemoveAll(a=>a.Frame==1118 || a.Frame==1119);
        Assert.AreEqual(1128,VideoRepairView.ReviewFrame(edit));
        edit.StartFrame=1178;
        Assert.AreEqual(1178,VideoRepairView.ReviewFrame(edit));
    }

    [TestMethod]
    public void RepeatedJobUsesEnabledVersionsAndIsolatedDraft()
    {
        using var root = ManagedWorkStorage.Use(new(local,() => new()));
        using var session=Session();
        var p=session.Project;
        p.FrameCount=600;
        p.Times=Enumerable.Range(0,601).Select(i=>i/60d).ToArray();
        var layer=new VrpLayer{AcceptedId="jacket",Edit=new()
        {
            StartFrame=599,EndFrame=600,Prompt="Синий",ControlNet=true,
            Anchors=[new VrpAnchor {Frame=599,Strokes=[new VrpStroke{ Points=[new VrpPoint(.5,.4)] }]}]
        }};
        p.Layers.AddRange([layer,new VrpLayer{Enabled=false,AcceptedId="ball"},new VrpLayer()]);
        var job=session.NewJob(layer);
        layer.Enabled=false; p.Layers[1].Enabled=true;
        layer.Edit.Anchors.Clear(); layer.Edit.Prompt="Другой запрос"; layer.Edit.ControlNet=false;
        CollectionAssert.AreEqual(new[]{"jacket"},job.IncludedIds);
        Assert.AreEqual("Синий",job.Edit.Prompt);
        Assert.IsTrue(job.Edit.ControlNet);
        Assert.AreEqual(.4,job.Edit.Anchors.Single().Strokes.Single().Points.Single().Y);
        Assert.IsTrue(job.ContextStart<599);
        Assert.AreEqual(600,job.ContextEnd);
        CollectionAssert.AreEqual(new[]{"ball"},session.NewJob(layer).IncludedIds);
        layer.Edit.StartFrame=0; layer.Edit.EndFrame=1;
        Assert.AreEqual(0,session.NewJob(layer).ContextStart);
    }

    [TestMethod]
    public void SurfaceStaysBetweenCutsAndRequiresVisibleSelection()
    {
        using var root = ManagedWorkStorage.Use(new(local,() => new()));
        using var session=Session();
        var p=session.Project;
        p.FrameCount=480;
        p.Times=Enumerable.Range(0,481).Select(i=>i/24d).ToArray();
        var anchor=new VrpAnchor{Frame=50,Invisible=true,Strokes=[new VrpStroke{Points=[new(.1,.2)]}]};
        var layer=new VrpLayer {Edit=new(){Method="surface",StartFrame=36,EndFrame=86,Anchors=[anchor]}};
        Assert.Throws<InvalidDataException>(()=>session.NewJob(layer));
        anchor.Invisible=false;
        var job=session.NewJob(layer);
        Assert.AreEqual(36,job.ContextStart);
        Assert.AreEqual(86,job.ContextEnd);
        layer.Edit.EndFrame=300;
        Assert.Throws<InvalidDataException>(()=>session.NewJob(layer));
    }

    [TestMethod]
    public void FinishedGenerationLinksBackToProject()
    {
        var path=Path.Combine(local,"Куртка"+VrpStore.Extension);
        var state=new BackgroundOperationState {Kind=VideoRepairSession.Kind,Project=path,Title="Куртка"};
        Assert.IsTrue(GenerationHistory.Includes(state));
        Assert.AreEqual("VideoRepair.Title", GenerationHistory.Scenario(state,k=>k));
        CollectionAssert.AreEqual(new[]{path},GenerationHistory.ResultPaths(path));
    }
}
