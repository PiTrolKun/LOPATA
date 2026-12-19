using AIHub.Controls;
using AIHub.Services;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SoundWorkshopPrecisionTests
{
    [TestMethod]
    public void BoundsAcceptThousandthsAndMeasureExcessFromEitherSide()
    {
        foreach (var tool in SoundTool.All)
        {
            var r = tool.Range;
            Assert.IsTrue(r.Accepts(1.005) && r.Accepts(r.Min) && r.Accepts(r.Max), tool.Id);
            Assert.IsFalse(r.Accepts(1.0055) || r.Accepts(double.NaN) || r.Accepts(double.PositiveInfinity));
            Assert.AreEqual(0d, r.Excess(r.NormalMin));
            Assert.AreEqual(0d, r.Excess(r.NormalMax));
            if (r.Min < r.NormalMin)
            {
                Assert.AreEqual(1d, r.Excess(r.Min));
                Assert.AreEqual(.5, r.Excess((r.Min + r.NormalMin) / 2));
            }
            if (r.Max > r.NormalMax)
            {
                Assert.AreEqual(1d, r.Excess(r.Max));
                Assert.AreEqual(.5, r.Excess((r.Max + r.NormalMax) / 2));
            }
        }
    }

    [TestMethod]
    public void EveryToolHandlesBothExtremesAndCancellation()
    {
        const int rate = 44100;
        float[] dry = Enumerable.Range(0,rate).Select(i =>
            (float)(.22*Math.Sin(Math.Tau*224*(i/2)/rate) + .019*Math.Sin(i))).ToArray();
        foreach (var tool in SoundTool.All)
        {
            foreach (var amount in new[] { tool.Min, tool.Max })
            {
                var audio = (float[])dry.Clone();
                var effect = tool.Create() with { Value=amount, Speed=tool.SpeedRange.Max, Bpm=20.005 };
                SoundDsp.Apply(audio,rate,effect,default);
                Assert.IsTrue(audio.All(float.IsFinite),tool.Id);
                Assert.Throws<OperationCanceledException>(() => SoundDsp.Apply(audio,rate,effect,new(true)));
            }
        }
        foreach (var id in new[] { "pitch", "brightness", "gain" })
        {
            var a = (float[])dry.Clone();
            var b = (float[])dry.Clone();
            double value = id=="brightness" ? 30.005 : 1.005;
            SoundDsp.Apply(a,rate,new(id,value),default);
            SoundDsp.Apply(b,rate,new(id,value+.001),default);
            Assert.IsFalse(a.SequenceEqual(b),id);
        }
    }

    [TestMethod]
    public void ExtendedDynamicsAndCleanupChangeTheProcessedSignal()
    {
        const int rate=44100;
        var dry=new float[rate*2];
        for (int f=0; f<rate; f++)
        {
            double level=f<rate/2 ? .18 : .014;
            double phase=Math.Tau*f/rate;
            dry[2*f]=dry[2*f+1]=(float)(level*(Math.Sin(60*phase)+Math.Sin(250*phase)+Math.Sin(6300*phase)));
        }
        Array.Fill(dry,.37f,1200,128);
        dry[1196]=dry[1330]=.24f;
        dry[1198]=dry[1328]=.32f;
        Array.Clear(dry,2400,32);
        dry[2412]=.013f;
        foreach (var id in new[]{"density","breath","compressor","denoise","deess","clicks","breaths","plosive",
                     "hum","lowcut","peaks","declip"})
        {
            var oldMax=(float[])dry.Clone();
            var newMax=(float[])dry.Clone();
            SoundDsp.Apply(oldMax,rate,new(id,100),default);
            SoundDsp.Apply(newMax,rate,new(id,200),default);
            Assert.IsFalse(oldMax.SequenceEqual(newMax),id);
        }
    }

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task ValuesColorsScopesFadeAndUndoAreLinked(string language) => ScenarioNavigationTests.Sta(() =>
    {
        var strings = new LocalizationService();
        strings.Load(language);
        using var view = new SoundWorkshopView(strings.T,null,()=>{},_=>{});
        view.Resources["LineBrush"] = Brushes.DimGray;
        view.Resources["AccentBrush"] = Brushes.RoyalBlue;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo Field(string name) => typeof(SoundWorkshopView).GetField(name,flags)!;
        void Call(string name, params object[] args) =>
            typeof(SoundWorkshopView).GetMethod(name,flags)!.Invoke(view,args);
        SoundPlan Plan() => (SoundPlan)Field("_plan").GetValue(view)!;
        void Select(string id) => Call("Select", SoundTool.Get(id),false);
        T Find<T>(DependencyObject root,string id) where T:DependencyObject =>
            ScenarioNavigationTests.LogicalDescendants(root).OfType<T>()
                .Single(x=>AutomationProperties.GetAutomationId(x)=="SoundWorkshop."+id);
        void Click(DependencyObject root,string id) =>
            Find<Button>(root,id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Type(SoundValueBox box,string value,bool apply = true)
        {
            var e = new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice,0,null,box);
            typeof(SoundValueBox).GetMethod("OnGotKeyboardFocus",flags)!.Invoke(box,[e]);
            box.Text=value;
            typeof(SoundValueBox).GetMethod("EndEdit",flags)!.Invoke(box,[apply]);
        }
        Field("_take").SetValue(view,new SoundTake(new float[24000],new float[26000]));
        Call("CreateCatalog");
        Select("pitch");
        Call("RefreshBar");
        var amount = Find<SoundValueBox>(view.Editor,"Amount.Value");
        var slider=(Slider)Field("_amount").GetValue(view)!;
        Assert.AreEqual(.001,slider.SmallChange);
        Type(amount,"1.005");
        Assert.AreEqual(1.005,Plan().Global.Single().Value);
        Type(amount,"4,001",false);
        Type(amount,"1,0001");
        Assert.AreEqual(1.005,Plan().Global.Single().Value);
        Type(amount,"-12");
        Color ColorAtThumb() => ((SolidColorBrush)slider.Foreground).Color;
        var normal=ColorAtThumb();
        Type(amount,"−18,005");
        var mid=ColorAtThumb();
        Type(amount,"-24");
        Assert.IsTrue(normal.R < mid.R && mid.R < ColorAtThumb().R);
        Type(amount,"12");
        Assert.AreEqual(normal,ColorAtThumb());
        Select("vibrato");
        Type(amount,"30.005%");
        Type(Find<SoundValueBox>(view.Editor,"Speed.Value"),"145,005 %");
        var vibrato=Plan().Global.Single(t=>t.Id=="vibrato");
        Assert.AreEqual(30.005,vibrato.Value);
        Assert.AreEqual(145.005,vibrato.Speed);
        Select("tremolo");
        Type(Find<SoundValueBox>(view.Editor,"Tempo.Value"),"313.005 BPM");
        Assert.AreEqual(313.005,Plan().Global.Single(t=>t.Id=="tremolo").Bpm);
        var dryPlan=Plan();
        var voice=Find<SoundValueBox>(view.Mixer,"Level.Voice.Value");
        Type(voice,"80.005%");
        view.Wave.Range=(2000,8000);
        Call("ScopeChanged",true);
        Type(voice,"10,005");
        Assert.AreEqual(80.005,Plan().Levels.VolumeAt(SoundBus.Voice,0));
        Assert.AreEqual(10.005,Plan().Levels.VolumeAt(SoundBus.Voice,4000));
        Assert.AreEqual(100d,Plan().Levels.VolumeAt(SoundBus.Music,4000));
        Click(view.Mixer,"ResetLevel.Voice");
        Assert.AreEqual(80.005,Plan().Levels.VolumeAt(SoundBus.Voice,4000));
        Click(view.Transport,"Undo");
        Assert.AreEqual(10.005,Plan().Levels.VolumeAt(SoundBus.Voice,4000));
        Click(view.Mixer,"Fade.Music");
        Assert.AreEqual(SoundBus.Music,view.Wave.FadeBus);
        view.Wave.FadeChanged!(SoundBus.Music,[new(0,100),new(10000,0)]);
        Assert.AreEqual(50d,Plan().Levels.FadeAt(SoundBus.Music,5000));
        Click(view.Mixer,"ClearFade");
        Assert.AreEqual(100d,Plan().Levels.FadeAt(SoundBus.Music,5000));
        Click(view.Transport,"Undo");
        Assert.AreEqual(50d,Plan().Levels.FadeAt(SoundBus.Music,5000));
        Click(view.Mixer,"Fade.Music");
        Assert.IsNull(view.Wave.FadeBus);
        Assert.AreEqual(dryPlan,Plan().VoicePlan);
        Assert.AreEqual((2000,8000),view.Wave.Range);
    });
}
