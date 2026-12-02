using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Media3D;
using AIHub.Controls.ThrowingGames;
using AIHub.Services;
using AIHub.Services.ExternalAgents;
using AIHub.Services.GameSounds;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameEffectsTests
{
    [TestMethod]
    public void DefaultsAreDistinctDeterministicAndAudible()
    {
        var hashes = new HashSet<string>();
        foreach (var effect in Enum.GetValues<ThrowingGameEffect>())
        {
            var sound = ThrowingGameEffects.Preset(effect);
            GameSoundRecipes.Validate(sound);
            var clip = ThrowingGameEffects.Render(effect);
            CollectionAssert.AreEqual(clip, ThrowingGameEffects.Render(effect));
            Assert.IsTrue(hashes.Add(Convert.ToHexString(SHA256.HashData(clip))));
            Assert.AreEqual(sound.DurationMs * 44100 / 1000 * sizeof(short), clip.Length);
            var peak = 0;
            for (var offset = 0; offset < clip.Length; offset += sizeof(short))
                peak = Math.Max(peak, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(clip.AsSpan(offset))));
            Assert.IsTrue(peak is > 1000 and < 24000, effect.ToString());
        }
        Assert.HasCount(10, hashes);
    }

    [TestMethod]
    public async Task ChangingSourceKeepsTheEditedRecipeAndTheImportedCopy()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var storage = new ManagedWorkStorage(files.File("profile"), () => new());
        var projects = new ThrowingGameProjects(storage);
        var project = projects.Create("Game effects");
        var effect = ThrowingGameEffect.Cannon;
        var draft = ThrowingGameEffects.Preset(effect) with { Brightness = 79 };
        var source = files.File("Мой звук.wav");
        VideoMusicTests.Wave(source, .2);
        var sourceBytes = File.ReadAllBytes(source);
        Assert.IsFalse(ThrowingGameProjects.ReadEffect(project, effect).UseFile);
        Assert.IsNotNull(projects.SaveEffect(project.Id, effect, current => current with { Code = draft }).Code);

        var saved = await projects.ImportEffectAsync(project.Id, effect, source, default);
        Assert.IsTrue(saved.UseFile);
        Assert.AreEqual("Мой звук.wav", saved.File!.Name);
        Assert.AreEqual(draft, saved.Code);
        var fileClip = await projects.PreviewEffectAsync(project.Id, effect, default);
        Assert.AreEqual(8820 * sizeof(short), fileClip.Length);
        CollectionAssert.AreEqual(sourceBytes, File.ReadAllBytes(source));
        File.Delete(source);

        projects = new ThrowingGameProjects(storage);
        projects.SaveEffect(project.Id, effect, current => current with { UseFile = false });
        var codeClip = await projects.PreviewEffectAsync(project.Id, effect, default);
        CollectionAssert.AreEqual(ThrowingGameEffects.Render(effect, draft), codeClip);
        var backToFile = projects.SaveEffect(project.Id, effect, current => current with { UseFile = true });
        Assert.AreEqual(saved.File, backToFile.File);
        projects.SaveEffect(project.Id, ThrowingGameEffect.Flyby, current => current with { Enabled = false });
        var side = await projects.PrepareEffectsAsync(project.Id, side: true, default);
        CollectionAssert.AreEqual(fileClip, side[effect]);
        Assert.IsFalse(side.ContainsKey(ThrowingGameEffect.Footsteps));
        Assert.IsFalse(side.ContainsKey(ThrowingGameEffect.Flyby));
        var top = await projects.PrepareEffectsAsync(project.Id, side: false, default);
        Assert.IsTrue(top.ContainsKey(ThrowingGameEffect.Footsteps));
        Assert.IsFalse(top.ContainsKey(effect));
    }

    [TestMethod]
    public void GameplayEffectsFollowTheRecordedAttemptAndSkipOnlyToResultFeedback()
    {
        var flight = new ThrowingGameLauncherTrial(35, new(1, 0, 0), 0, 5, 0, 0, .8,
            ThrowingGameLauncherResult.Obstacle, new(new(), new(0, 1, 0), ThrowingGameProjectilePart.Blade, false), 0, null, []);
        var trial = new ThrowingGameStandTrial(flight, [], ThrowingGameStandHit.Chain, 0, 0, 1, null)
            { TargetHitTime = 1.15, ParticipatingParts = 2, PartImpactTimes = [.92] };
        var play = new List<ThrowingGameEffect>();
        var cue = new ThrowingGameEffectCues(trial, .5, side: false, .62);
        cue.Advance(.4, 1, false, play.Add);
        cue.Advance(.4, 1, false, play.Add);
        cue.Advance(.5, 1, false, play.Add);
        cue.Advance(1.13, 1, false, play.Add);
        cue.Advance(1.3, 1, false, play.Add);
        cue.Advance(1.42, 1, false, play.Add);
        cue.Advance(1.65, 1, false, play.Add);
        cue.Advance(5, 1, true, play.Add);
        CollectionAssert.AreEqual(new[]
        {
            ThrowingGameEffect.Footsteps, ThrowingGameEffect.Throw, ThrowingGameEffect.Flyby,
            ThrowingGameEffect.ObjectImpact, ThrowingGameEffect.ShovelBreak, ThrowingGameEffect.PartCollision, ThrowingGameEffect.Domino
        }, play);

        play.Clear();
        var skipped = new ThrowingGameEffectCues(trial, .5, side: true, .62);
        skipped.Advance(5, 3, true, play.Add);
        skipped.Advance(6, 3, true, play.Add);
        CollectionAssert.AreEqual(new[] { ThrowingGameEffect.ShovelBreak, ThrowingGameEffect.Domino }, play);

        play.Clear();
        var terrain = new ThrowingGameEffectCues(new(flight with { Remaining = 95 }, [], ThrowingGameStandHit.None,
            0, null, null, null), .35, side: true);
        terrain.Advance(3, 0, false, play.Add);
        CollectionAssert.AreEqual(new[] { ThrowingGameEffect.Cannon, ThrowingGameEffect.TerrainImpact }, play);

        play.Clear();
        var direct = new ThrowingGameEffectCues(new(flight with { Remaining = 95, Result = ThrowingGameLauncherResult.Hit },
            [], ThrowingGameStandHit.Direct, 0, null, null, null), .35, side: true);
        direct.Advance(3, 0, false, play.Add);
        CollectionAssert.AreEqual(new[] { ThrowingGameEffect.Cannon }, play);
    }

    [TestMethod]
    public void FlybyRequiresAnInteriorPassNearTheCameraFraming()
    {
        Matrix3D midPose = Matrix3D.Identity;
        midPose.Translate(new(2, 0, 0));
        var flight = new ThrowingGameLauncherTrial(30, new(1, 0, 0), 0, 5, 0, 0, 1,
            ThrowingGameLauncherResult.Miss, null, 100, null, [new(0, Matrix3D.Identity), new(.5, midPose)]);
        var timeline = new ThrowingGameCameraTimeline(.5, 1, .4);
        var focus = new ThrowingGameCameraPose(4, 0, 0, 0, .2, 5);
        Assert.AreEqual(.5, ThrowingGameEffectPlayback.FlybyTime(flight, timeline, focus, focus, focus, 2));
        Assert.IsNull(ThrowingGameEffectPlayback.FlybyTime(flight, timeline, focus, focus, focus, 1));
    }

    [TestMethod]
    public void PreparedAgentEffectsUseTheSameCodeAndOptionalToggle()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var storage = new ManagedWorkStorage(files.File("profile"), () => new());
        using var scope = ManagedWorkStorage.Use(storage);
        using var input = JsonDocument.Parse("""
            {"title":"Agent effects","soundEffects":[{"effect":"cannon","code":{"waveform":"triangle","startHz":123}},
              {"effect":"flyby","enabled":false}]}
            """);
        AgentProjects.Create(ScenarioNavigationCatalog.ThrowingGames, input.RootElement);
        var project = new ThrowingGameProjects(storage).List().Single();
        Assert.AreEqual(123, ThrowingGameProjects.ReadEffect(project, ThrowingGameEffect.Cannon).Code!.StartHz);
        Assert.IsFalse(ThrowingGameProjects.ReadEffect(project, ThrowingGameEffect.Flyby).Enabled);
    }
}
