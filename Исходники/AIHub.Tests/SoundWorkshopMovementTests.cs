using AIHub.Services;
using System.Text.Json;

namespace AIHub.Tests;

[TestClass]
public sealed class SoundWorkshopMovementTests
{
    const int Rate = SoundWorkshopAudio.Rate;

    [TestMethod]
    public void EchoUsesBeatFractionsAlternatesAndDoesNotRunPastTheTrack()
    {
        const int interval = 6000;
        var samples = new float[interval * 12];
        samples[0] = samples[1] = .5f;
        SoundDsp.Apply(samples, 24000, new("pingpong", 100, Bpm:120, Beats:.5), default);
        Assert.AreEqual(.5f, samples[0]);
        Assert.AreEqual(10, samples.Count(x => x != 0));
        float last = samples[0];
        for (int repeat=1; repeat<=4; repeat++)
        {
            int p = repeat * interval * 2;
            float loud = samples[p + (repeat-1)%2];
            Assert.IsTrue(loud > .01f && loud < last);
            Assert.IsTrue(loud > samples[p + repeat%2] * 5);
            last = loud;
        }
    }

    [TestMethod]
    public void EchoDucksUnderNextPhrase()
    {
        var samples = new float[2*Rate];
        samples[0] = samples[1] = .5f;
        Array.Fill(samples, .2f, Rate/2, Rate);
        SoundDsp.Apply(samples, Rate, new("pingpong", 100, Bpm:120, Beats:1), default);
        Assert.IsTrue(samples[Rate] > .2 && samples[Rate] < .4);
    }

    [TestMethod]
    public void TremoloAndPanUseTheSongClock()
    {
        foreach (var id in new[]{"autopan","tremolo"})
        {
            float[] data = [.25f,.25f];
            SoundDsp.Apply(data,Rate,new(id,100,Bpm:60,Beats:2),default,Rate/2);
            if(id=="tremolo") Assert.AreEqual(.25f,data[0]);
            else { Assert.AreEqual(0f,data[0]); Assert.IsTrue(data[1]>.3f); }
            data = [.25f,.25f];
            SoundDsp.Apply(data,Rate,new(id,100,Bpm:60,Beats:2),default,3*Rate/2);
            Assert.AreEqual(0f,data[1]);
            if(id=="tremolo") Assert.AreEqual(0f,data[0]);
            else Assert.IsTrue(data[0]>.3f);
        }
    }

    [TestMethod]
    public void MovingEffectsMatchFullRenderAfterSeekAndRespectSelection()
    {
        var source = new float[18 * Rate];
        for(int i=0;i<source.Length;i+=2)
            source[i]=source[i+1]=.15f*(float)Math.Sin(i*Math.PI*332/Rate);
        int start=7*Rate+15, end=8*Rate;
        foreach(var tool in SoundTool.All.Where(t=>t.Rhythmic))
        {
            var effect=tool.Create() with {Bpm=40,Beats=1};
            var plan=new SoundPlan([effect],[]);
            var full=SoundRenderer.Render(source,plan,0,9*Rate,default).Samples;
            var excerpt=SoundRenderer.Render(source,plan,start,end,default).Samples;
            Assert.IsTrue(excerpt.Where((v,i)=>Math.Abs(v-source[2*start+i])>.005).Any(),tool.Id);
            for(int i=0;i<excerpt.Length;i++)
                Assert.AreEqual(full[2*start+i],excerpt[i],.00001f,tool.Id);
            var part=SoundRenderer.Render(source,SoundPlan.Empty.Set([effect],(start,end),false),start-50,end+50,default).Samples;
            Assert.IsTrue(part.AsSpan(0,100).SequenceEqual(source.AsSpan(2*start-100,100)),tool.Id);
            Assert.IsTrue(part.AsSpan(part.Length-100).SequenceEqual(source.AsSpan(2*end,100)),tool.Id);
        }
    }

    [TestMethod]
    public void AttackChangesTheOnsetButKeepsTheSustain()
    {
        foreach(int amount in new[]{-100,100})
        {
            var data=Enumerable.Repeat(.2f,Rate).ToArray();
            SoundDsp.Apply(data,Rate,new("attack",amount),default);
            Assert.IsTrue((data[400]-.2)*amount>5);
            Assert.AreEqual(.2f,data[^1],.0001f);
        }
    }

    [TestMethod]
    public void ExistingPresetDefaultsAndManualChoicesSurviveSave()
    {
        var old = JsonSerializer.Deserialize<SoundEffect>("""{"Id":"tune","Value":42,"Key":16,"Speed":29,"Enabled":true,"Locked":true}""");
        Assert.AreEqual(new SoundEffect("tune",42,29,16,Locked:true),old);
        var plan=new SoundPlan([new("hum",98,MainsHz:60),new("phaser",66,Bpm:108,Beats:4)],[])
            .Set([new("harmony",25,Key:4097)],(12,5100),false);
        var saved=JsonSerializer.Deserialize<SoundPlan>(JsonSerializer.Serialize(plan))!;
        CollectionAssert.AreEqual(plan.At(100),saved.At(100));
        CollectionAssert.AreEqual(plan.At(5100),saved.At(5100));
        var all = new List<SoundEffect>();
        foreach(var tool in SoundTool.All) SoundPlan.InsertSuggested(all,tool.Create());
        Assert.AreEqual("declip",all[0].Id);
        Assert.AreEqual("peaks",all[^1].Id);
        Assert.AreEqual(all.Count, all.DistinctBy(e=>e.Id).Count());
    }
}
