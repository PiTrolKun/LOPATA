using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using AIHub.Controls.ThrowingGames;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ExternalAgents;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameMusicTests
{
    [TestMethod]
    public async Task MusicSurvivesReopeningAndDeletesOnlyOwnedAudio()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var storage = new ManagedWorkStorage(files.File("profile"), () => new());
        var store = new ThrowingGameProjects(storage);
        var project = store.Create("Game music");
        var imported = files.File("Моя музыка.wav");
        VideoMusicTests.Wave(imported, .25);
        var sourceHash = SHA256.HashData(File.ReadAllBytes(imported));
        Assert.AreEqual(25, store.LoadMusic(project.Id).Volume);
        Assert.AreEqual(0, store.MusicPlaylist(project.Id).Paths.Length);

        var library = await ThrowingGameMusicWork.ImportAsync(store, project.Id, imported, default);
        var first = library.Tracks.Single();
        Assert.AreEqual("Моя музыка", first.Title);
        var second = store.AddMusicTrack(project.Id, imported, "16 бит · 1", ThrowingGameMusicEra.Bit16, "instrumental, FM synths", default).Tracks[1];
        var third = store.AddMusicTrack(project.Id, imported, "16 бит · 2", ThrowingGameMusicEra.Bit16, "instrumental, sampled bass", default).Tracks[2];
        var launcher = new ThrowingGameLauncherSettings(45, 20);
        store.SaveLauncher(project, launcher);
        store.EnableMusicTrack(project.Id, third.Id, true);
        store.EnableMusicTrack(project.Id, first.Id, true);
        store.SetMusicOptions(project.Id, volume: 39, era: ThrowingGameMusicEra.Early3D);

        var reopened = new ThrowingGameProjects(storage);
        var restored = reopened.LoadMusic(project.Id);
        Assert.AreEqual(ThrowingGameMusicEra.Early3D, restored.Era);
        CollectionAssert.AreEqual(new[] { first.Id, second.Id, third.Id }, restored.Tracks.Select(track => track.Id).ToArray());
        Assert.AreEqual("instrumental, sampled bass", restored.Tracks[2].Prompt);
        Assert.AreEqual(launcher, ThrowingGameProjects.ReadLauncher(reopened.Load(project.Id)));
        var originalCopy = reopened.GetMusicPath(project.Id, first.Id);
        var otherCopy = reopened.GetMusicPath(project.Id, second.Id);
        var lastCopy = reopened.GetMusicPath(project.Id, third.Id);
        var playlist = reopened.MusicPlaylist(project.Id);
        Assert.AreEqual(39, playlist.Volume);
        CollectionAssert.AreEqual(new[] { originalCopy, lastCopy }, playlist.Paths);
        CollectionAssert.AreEqual(new[] { lastCopy }, reopened.MusicPlaylist(project.Id, new HashSet<Guid> { first.Id }).Paths);

        var after = reopened.DeleteMusicTracks(project.Id, new HashSet<Guid> { first.Id, second.Id });
        Assert.AreEqual(third.Id, after.Tracks.Single().Id);
        Assert.IsFalse(File.Exists(originalCopy));
        Assert.IsFalse(File.Exists(otherCopy));
        Assert.IsTrue(File.Exists(lastCopy));
        Assert.HasCount(1, Directory.GetFiles(Path.GetDirectoryName(lastCopy)!));
        CollectionAssert.AreEqual(sourceHash, SHA256.HashData(File.ReadAllBytes(imported)));
        CollectionAssert.AreEqual(new[] { lastCopy }, reopened.MusicPlaylist(project.Id).Paths);
    }

    [TestMethod]
    public void IncompleteMusicTransactionsRecoverFromTheSavedManifest()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = store.Create("Interrupted music");
        var source = files.File("loop.wav");
        VideoMusicTests.Wave(source, .25);
        var first = store.AddMusicTrack(project.Id, source, "First", null, null, default).Tracks.Single();
        var second = store.AddMusicTrack(project.Id, source, "Second", null, null, default).Tracks[1];
        var firstPath = store.GetMusicPath(project.Id, first.Id);
        var secondPath = store.GetMusicPath(project.Id, second.Id);
        var unused = Path.Combine(Path.GetDirectoryName(firstPath)!, $"{Guid.NewGuid():N}.wav.removing");
        File.Move(firstPath, firstPath + ".removing");
        File.Move(secondPath, secondPath + ".adding");
        File.Copy(source, unused);

        Assert.HasCount(2, store.LoadMusic(project.Id).Tracks);
        Assert.IsTrue(File.Exists(firstPath));
        Assert.IsTrue(File.Exists(secondPath));
        Assert.IsFalse(File.Exists(unused));
        using (File.Open(secondPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.ThrowsExactly<IOException>(() => store.DeleteMusicTracks(project.Id, new HashSet<Guid> { first.Id, second.Id }));
            Assert.IsTrue(File.Exists(firstPath), "A busy track rolls back the whole removal.");
            Assert.HasCount(2, store.LoadMusic(project.Id).Tracks);
        }
        Assert.HasCount(0, store.DeleteMusicTracks(project.Id, new HashSet<Guid> { first.Id, second.Id }).Tracks);
        Assert.HasCount(0, Directory.GetFiles(Path.GetDirectoryName(firstPath)!));
    }

    [STATestMethod]
    public void MusicPlaybackSkipsMissingTracksAndWrapsInLibraryOrder()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var playback = new ThrowingGameMusicPlayback(loop: true);
        var first = files.File("first.wav");
        var second = files.File("second.wav");
        VideoMusicTests.Wave(first, .2);
        VideoMusicTests.Wave(second, .2);
        var frame = new DispatcherFrame();
        var opened = new List<string>();
        playback.Changed += () =>
        {
            if (playback.CurrentPath is { } path) opened.Add(path);
            if (opened.Count == 3) frame.Continue = false;
        };
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        timeout.Tick += (_, _) => frame.Continue = false;
        playback.Play(new(0, [files.File("missing.wav"), first, second]));
        timeout.Start();
        Dispatcher.PushFrame(frame);
        timeout.Stop();
        CollectionAssert.AreEqual(new[] { first, second, first }, opened);
        playback.Stop();
        Assert.IsNull(playback.CurrentPath);
    }

    [STATestMethod]
    public void MusicPreviewUsesTheThemeAndCanSeekWhilePaused()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = store.Create("Preview and theme");
        var source = files.File("preview.wav");
        VideoMusicTests.Wave(source, 5);
        store.SetMusicOptions(project.Id, volume: 0);
        var track = store.AddMusicTrack(project.Id, source, "Preview", null, null, default).Tracks.Single();
        var control = new ThrowingGameMusicControl(store, project.Id, key => key, _ => { });
        foreach (var widget in new[] { typeof(ComboBox), typeof(ComboBoxItem), typeof(Slider), typeof(CheckBox) })
            Assert.IsInstanceOfType<Style>(control.TryFindResource(widget));
        var listen = FindElement<Button>(control, "ThrowingGames.Music.Listen." + track.Id.ToString("N"));
        try
        {
            listen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var seek = FindElement<Slider>(control, "ThrowingGames.Music.Seek");
            var time = FindElement<TextBlock>(control, "ThrowingGames.Music.Time");
            WaitUntil(() => seek.IsEnabled && seek.Maximum > 0);
            Assert.AreEqual(5, seek.Maximum, .02);
            Assert.IsTrue(seek.IsMoveToPointEnabled);
            listen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            seek.Value = 2.4;
            Assert.AreEqual("0:02 / 0:05", time.Text);
            listen.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => seek.Value > 2.42);
            Assert.IsLessThan(5, seek.Value);
        }
        finally { control.StopPreview(); }
    }

    [TestMethod]
    public void AgentMusicDefaultsUseTheSameProjectSettings()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var storage = new ManagedWorkStorage(files.File("profile"), () => new());
        using var scope = ManagedWorkStorage.Use(storage);
        using var data = JsonDocument.Parse("""{"title":"Music options","musicVolumePercent":32,"musicEra":"early3D"}""");
        AgentProjects.Create(ScenarioNavigationCatalog.ThrowingGames, data.RootElement);
        var store = new ThrowingGameProjects(storage);
        var music = store.LoadMusic(store.List().Single().Id);
        Assert.AreEqual(32, music.Volume);
        Assert.AreEqual(ThrowingGameMusicEra.Early3D, music.Era);
    }

    private static T FindElement<T>(DependencyObject parent, string id) where T : FrameworkElement
    {
        return Find(parent) ?? throw new AssertFailedException($"Control {id} not found.");

        T? Find(DependencyObject current)
        {
            if (current is T candidate && AutomationProperties.GetAutomationId(candidate) == id) return candidate;
            foreach (var child in LogicalTreeHelper.GetChildren(current).OfType<DependencyObject>())
                if (Find(child) is { } result) return result;
            return null;
        }
    }

    private static void WaitUntil(Func<bool> ready)
    {
        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow.AddSeconds(6);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) => { if (ready() || DateTime.UtcNow >= deadline) frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Assert.IsTrue(ready(), "Music preview did not reach the expected position.");
    }

    [TestMethod, DoNotParallelize]
    public async Task InstalledCoreAndYuE2KeepTwoDifferentVariantsOfTheSameEra()
    {
        var evidence = Environment.GetEnvironmentVariable("LOPATA_THROWING_MUSIC_EVIDENCE");
        if (string.IsNullOrWhiteSpace(evidence))
        {
            Assert.Inconclusive("An isolated evidence folder is required for installed-model generation.");
            return;
        }

        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        using var audit = ComponentAudit.UseTestStore(Path.Combine(evidence, "audit"), false);
        var storage = new ManagedWorkStorage(Path.Combine(evidence, "profile"), () => new());
        var store = new ThrowingGameProjects(storage);
        var models = ThrowingGameMusicModels.Resolve();
        Console.WriteLine("Verifying installed core and YuE2");
        Assert.IsTrue(await models.PrepareAsync(false, new Progress<ManagedModelDownloadProgress>(), cancel.Token));
        var project = store.Create("YuE2 variants");
        var report = new Progress<string>(Console.WriteLine);
        var first = await ThrowingGameMusicWork.GenerateAsync(store, project.Id, models, ThrowingGameMusicEra.Bit16, "16 бит · 1", report, cancel.Token);
        var second = await ThrowingGameMusicWork.GenerateAsync(store, project.Id, models, ThrowingGameMusicEra.Bit16, "16 бит · 2", report, cancel.Token);
        Assert.HasCount(1, first.Tracks);
        Assert.HasCount(2, second.Tracks);
        Assert.AreNotEqual(second.Tracks[0].Prompt, second.Tracks[1].Prompt);
        var facts = new List<object>();
        foreach (var track in second.Tracks)
        {
            var path = store.GetMusicPath(project.Id, track.Id);
            var duration = MusicWaveFile.ReadDuration(path);
            Assert.IsGreaterThan(TimeSpan.FromSeconds(1), duration);
            facts.Add(new { track.Title, track.Era, track.Prompt, Duration = duration.TotalSeconds, Path = path,
                Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) });
        }
        await File.WriteAllTextAsync(Path.Combine(evidence, "tracks.json"), JsonSerializer.Serialize(facts), cancel.Token);
    }
}
