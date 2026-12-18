using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashSoundTests
{
    [TestMethod]
    [DataRow(0, false)]
    [DataRow(1, false)]
    [DataRow(2, false)]
    [DataRow(3, true)]
    [DataRow(4, true)]
    public void WarningCountsOnlyConfirmedChangedLines(int count, bool expected)
    {
        const string lyrics = "[Intro]\nВесна\nЛето\nОсень\nЗима\nНеподтверждённая строка";
        string[] unchanged = ["ВЕСНА!", "Лето", "Осень", "Зима"];
        var entries = unchanged.Select((line, i) => new MusicPerformedLine(
            i < count ? "Новая фраза " + i : line, i, i + .8, MusicPerformedLine.Addition)).ToList();
        entries.Add(new("[вздох]", 5, 6, MusicPerformedLine.VocalEvent));
        entries.Add(new("Возможно", 7, 8, MusicPerformedLine.Candidate));
        var timing = new MusicTimedLyrics
        {
            JobId = Guid.NewGuid().ToString("N"), Variant = 0, SourceLyrics = lyrics,
            LyricsHash = MusicTimedLyrics.HashLyrics(lyrics), AudioPayloadHash = new string('a', 64),
            DurationSeconds = 25, Provider = "test", ProviderVersion = "1", Performance = new([..entries])
        };
        Assert.AreEqual(expected, MusicKaraokeText.Build(timing, lyrics, true)!.MostSungLinesChanged());
        Assert.AreEqual(expected, MusicKaraokeText.Build(timing, "Другой текст в редакторе", false)!.MostSungLinesChanged());
        Assert.IsFalse(MusicKaraokeText.Build(timing with { Performance = new([entries[^2]]) }, lyrics, true)!.MostSungLinesChanged());
    }

    [STATestMethod]
    public void ColourAndPulseFollowSelectionReadinessAndLanguage()
    {
        using var player = new MusicPlayerControl(new SilentAudio());
        using var host = new HwndSource(new HwndSourceParameters("Sound selection") { Width = 480, Height = 300 });
        host.RootVisual = player;
        var button = ScenarioNavigationTests.LogicalDescendants(player).OfType<Button>()
            .Single(x => AutomationProperties.GetAutomationId(x) == "Music.Audio.Repeat");
        var ordinary = button.Content;
        var l = new LocalizationService();
        l.Load("ru");
        player.Localize(l.T);
        var first = new MusicTrack(typeof(MusicPlayerControl).Assembly.Location, "Flash", TimeSpan.FromSeconds(60), DateTime.Now);
        var second = first with { Title = "Studio" };
        var busy = false;
        MusicTrack? requested = null;
        player.ConfigureTake(track => new(track == first, !busy), track => requested = track);
        player.Select(first);
        player.UpdateLayout();
        Assert.IsTrue(button.IsEnabled);
        Assert.IsTrue(button.IsVisible);
        Assert.AreNotSame(ordinary, button.Content);
        Assert.AreEqual(l.T("Music.Flash.Sound"), button.ToolTip);
        player.SetKaraokeAvailability(true, true, true);
        Assert.AreEqual(l.T("Music.Flash.SoundWarning"), AutomationProperties.GetName(button));
        VerifyPulse();
        busy = true;
        player.RefreshRepeat();
        Assert.IsFalse(button.IsEnabled);
        Assert.IsFalse(Animated());
        busy = false;
        player.RefreshRepeat();
        VerifyPulse();
        l.Load("en");
        player.Localize(l.T);
        Assert.AreEqual(l.T("Music.Flash.SoundWarning"), button.ToolTip);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.AreEqual(first, requested);
        player.SetKaraokeAvailability(true, true, false);
        Assert.IsFalse(Animated());
        player.SetKaraokeAvailability(true, true, true);
        player.Select(second);
        player.SetKaraokeAvailability(true, true, true);
        Assert.AreSame(ordinary, button.Content);
        Assert.AreEqual(l.T("Music.Audio.Repeat"), button.ToolTip);
        Assert.IsFalse(Animated());
        player.Select(first);
        Assert.AreEqual(l.T("Music.Flash.Sound"), button.ToolTip);
        Assert.IsFalse(Animated());
        player.Clear();
        Assert.IsFalse(button.IsEnabled);

        bool Animated() => DependencyPropertyHelper.GetValueSource(button, UIElement.OpacityProperty).IsAnimated;
        void VerifyPulse()
        {
            if (!SystemParameters.ClientAreaAnimation) { Assert.IsFalse(Animated()); return; }
            // WPF applies the first value of a new animation on the next render pass.
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            timer.Tick += (_, _) =>
            {
                if (button.Opacity < .99 || clock.ElapsedMilliseconds > 1500) frame.Continue = false;
            };
            timer.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { timer.Stop(); }
            Assert.IsTrue(Animated());
            Assert.IsTrue(button.Opacity is >= .39 and < .99);
        }
    }

    [TestMethod]
    public async Task ReuseSelectedTakeWithoutAbcAndRejectDamagedSources()
    {
        using var files = new MusicProjectTests.Files();
        var jobs = new MusicGenerationJobs(Path.Combine(files.Root, "jobs"));
        var options = MusicFlashCatalog.Defaults();
        options.Values["seed"] = 101;
        options.Values["lm_seed"] = 202;
        var source = jobs.Create(files.Root, files.Root, "Song", 2, 60, "jazz", "Лето",
            expert: options, outputSettings: new() { Format = MusicAudioFormat.Wav });
        var take = source.Variants[1];
        var audio = jobs.StagePath(source.Id, ".wav");
        await File.WriteAllBytesAsync(audio, [1, 2, 3]);
        File.Copy(audio, take.ResultPath);
        var hash = await MusicOutputPublisher.HashAsync(audio, default);
        var body = new JsonObject
        {
            ["music_tokens"] = string.Join(",", Enumerable.Range(0, 100)),
            ["plan"] = "bpm: 83\nkeyscale: D minor\ntimesignature: 4",
            ["caption"] = "original jazz", ["lyrics"] = source.Lyrics,
            ["seed"] = take.SoundSeed, ["lm_seed"] = take.LanguageSeed
        };
        await File.WriteAllTextAsync(Path.ChangeExtension(audio, ".replay.json"), body.ToJsonString());
        await File.WriteAllBytesAsync(Path.ChangeExtension(audio, ".vae"), new byte[100 * MusicFlashResingRecipe.BytesPerFrame]);
        var assets = await MusicFlashTakes.CaptureAsync(jobs, source.Id, audio, default);
        source.Variants[1] = take with { AudioHash = hash, AudioFile = audio, ResultHash = hash,
            Completed = true, DurationSeconds = 4, FlashAssets = assets };
        jobs.Save(source);
        Assert.IsFalse(MusicFlashTakes.CanRenderSound(jobs, source, 0));
        Assert.IsTrue(MusicFlashTakes.CanRenderSound(jobs, source, 1));
        var folder = Path.Combine(files.Root, "Отдельные дубли");
        var next = await MusicFlashTakes.CreateAsync(jobs, source.Id, 1, null, default, folder, true);
        next = jobs.Load(next.Id);
        Assert.AreEqual(folder, next.OutputFolder);
        Assert.IsTrue(next.SeparateTracks);
        Assert.AreEqual(1, next.FlashSource!.Variant);
        Assert.AreEqual(take.LanguageSeed, next.Variants.Single().LanguageSeed);
        Assert.AreNotEqual(take.SoundSeed, next.Variants[0].SoundSeed);
        var input = await MusicFlashTakes.ResolveAsync(jobs, next.FlashSource, default);
        var request = MusicGenerationRunner.BuildRequest(next, next.Variants[0]) with { FlashInput = input };
        var render = await MusicFlashRequest.CreateAsync(request, false, default);
        Assert.AreEqual("original jazz", render["caption"]!.GetValue<string>());
        Assert.AreEqual(83f, render["bpm"]!.GetValue<float>());
        Assert.AreEqual(-1, render["duration"]!.GetValue<int>());
        Assert.IsFalse(render["abc"]!.GetValue<bool>());
        Assert.IsFalse(render.ContainsKey("source_tokens"));
        Assert.IsTrue(JsonNode.DeepEquals(body["music_tokens"], render["music_tokens"]));
        var receipt = (JsonObject)render.DeepClone();
        receipt.Remove("score");
        MusicFlashRequest.VerifySound(render, receipt);
        receipt["music_tokens"] = "1,2";
        Assert.ThrowsExactly<InvalidDataException>(() => MusicFlashRequest.VerifySound(render, receipt));
        await File.AppendAllTextAsync(input.ReplayPath, " ");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => MusicFlashTakes.ResolveAsync(jobs, next.FlashSource, default));
        File.Delete(input.ReplayPath);
        Assert.IsFalse(MusicFlashTakes.CanRenderSound(jobs, source, 1));
    }

    private sealed class SilentAudio : IMusicAudioPlayer
    {
        public bool IsReady => true;
        public bool IsPlaying => false;
        public TimeSpan Duration => TimeSpan.FromMinutes(1);
        public TimeSpan Position => TimeSpan.Zero;
        public double Volume { get; set; }
        public event Action? Changed { add { } remove { } }
        public event Action<string>? Failed { add { } remove { } }
        public void Open(string? path) { }
        public void Toggle() { }
        public void Pause() { }
        public void Seek(TimeSpan position) { }
        public void Dispose() { }
    }
}
