using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using PixelFormats = System.Windows.Media.PixelFormats;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.MusicScore;
using AIHub.Services.SongClip;
using AIHub.Services.Shorts;

namespace AIHub.Tests;

[TestClass]
[DoNotParallelize]
public sealed class MusicResingTests
{
    [TestMethod]
    public void TheCurrentKitAndLegacyJobUseTheirOwnPackages()
    {
        using var root = new TestFolder();
        var current = Job(root.Jobs, root.Path, root.Path);
        Assert.AreEqual("v2.1.2", current.RuntimeRevision);
        var legacy = current with { RuntimeRevision = MusicFtwCatalog.LegacyRuntimeRevision };
        root.Jobs.Save(legacy);
        Assert.AreEqual("v2.1.0", root.Jobs.Load(legacy.Id).RuntimeRevision);
        var repeated = root.Jobs.Create(root.Path, root.Path, "Дубль", 1, 18, legacy.Style, legacy.Lyrics,
            expert: legacy.Expert, outputSettings: legacy.Output, repeatSource: legacy);
        Assert.AreEqual(legacy.RuntimeRevision, repeated.RuntimeRevision);
        var cards = MusicFtwCatalog.Cards(root.Path, MusicFtwCatalog.Q8, decoder: MusicFtwDecoder.X3V31);
        Assert.IsTrue(cards.Any(card => card.ModelArtifactId == "music-yue2-ftw-vae-v3-1" && card.Files.Single().SizeBytes == 803056768));
        Assert.IsTrue(cards.Any(card => card.ModelArtifactId == MusicFtwCatalog.RuntimeId && card.Revision == current.RuntimeRevision));
    }

    [TestMethod]
    public void TextSelectionUsesTheTimedOccurrenceAndKeepsPartialLinesOutOfTheEdit()
    {
        const string lyrics = "Так и будет.\nДругой куплет.\nТак и будет.";
        var length = "Так и будет.".Length;
        var last = lyrics.LastIndexOf("Так", StringComparison.Ordinal);
        var timing = new MusicTimedLyrics
        {
            JobId = Guid.NewGuid().ToString("N"), Variant = 0, SourceLyrics = lyrics,
            LyricsHash = MusicTimedLyrics.HashLyrics(lyrics), AudioPayloadHash = new string('A', 64),
            DurationSeconds = 12, Provider = "test", ProviderVersion = "1",
            Lines =
            [
                new(0, length, 1, 4),
                new(last, length, 8, 11)
                {
                    Words = [new(last, 3, 8, 9), new(last + 4, length - 4, 9, 11)]
                }
            ]
        };
        var selection = new MusicResingLyricsSelection(timing);
        Assert.AreEqual(last, selection.FromText(last, length)!.Value.Start);
        Assert.AreEqual(8d, selection.FromText(last, length)!.Value.From);
        Assert.IsNull(selection.FromTime(new(2, 4), wholeOnly: true));
        Assert.AreEqual(0, selection.FromTime(new(2, 4), wholeOnly: false)!.Value.Start);
        Assert.IsTrue(selection.HasPartialLine(new(2, 4)));
        Assert.IsFalse(selection.HasPartialLine(new(1, 4)));
        Assert.AreEqual(last + 4, selection.FromTime(new(9, 11), wholeOnly: true)!.Value.Start);
    }

    [TestMethod]
    public async Task StressButtonEditsTheSelectedOccurrenceAndKeepsItsDraft()
    {
        using var root = new TestFolder();
        const string lyrics = "молоко\nмолоко";
        var source = await CompleteSourceAsync(root.Jobs, Job(root.Jobs, root.Path, root.Path) with { Lyrics = lyrics },
            Constant(14, 1000), Receipt(Enumerable.Range(1, 350).ToArray(), 45));
        var timing = new MusicTimedLyrics
        {
            JobId = source.Id, Variant = 0, SourceLyrics = lyrics,
            LyricsHash = MusicTimedLyrics.HashLyrics(lyrics), AudioPayloadHash = new string('A', 64),
            DurationSeconds = 14, Provider = "test", ProviderVersion = "1",
            Lines = [new(0, 6, 1, 4), new(7, 6, 8, 11)]
        };
        var track = root.Jobs.Tracks(source.Id).Single();

        await ScenarioNavigationTests.Sta(() =>
        {
            using var editor = new MusicResingEditor(track, source, source.Variants[0].ResultPath, timing, TimeSpan.Zero, key => key);
            using var window = new System.Windows.Interop.HwndSource(
                new System.Windows.Interop.HwndSourceParameters("Music editor test") { Width = 1200, Height = 760 });
            window.RootVisual = new System.Windows.Documents.AdornerDecorator { Child = editor };
            editor.UpdateLayout();
            var layout = (Grid)editor.Content;
            var replacement = layout.Children.OfType<System.Windows.Controls.TextBox>()
                .Single(box => AutomationProperties.GetAutomationId(box) == "Music.Resing.Text");
            var accent = layout.Children.OfType<WrapPanel>().Single().Children.OfType<StackPanel>()
                .SelectMany(panel => panel.Children.OfType<System.Windows.Controls.Button>())
                .Single(button => AutomationProperties.GetAutomationId(button) == "Music.Resing.Accent");
            var range = layout.Children.OfType<MusicResingRangeControl>().Single();
            var hint = layout.Children.OfType<TextBlock>()
                .Single(block => AutomationProperties.GetAutomationId(block) == "Music.Resing.TextHint");

            range.Set(new(8, 11));
            replacement.Select(0, 1);
            Assert.IsFalse(accent.IsEnabled);
            replacement.Select(5, 1);
            Assert.IsTrue(accent.IsEnabled);
            accent.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert.AreEqual("молоко\u0301", replacement.Text);
            Assert.IsFalse(accent.IsEnabled);
            replacement.Undo();
            Assert.AreEqual("молоко", replacement.Text);
            replacement.Select(5, 1);
            accent.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));

            range.Set(new(1, 4));
            Assert.AreEqual("молоко", replacement.Text);
            range.Set(new(8, 11));
            Assert.AreEqual("молоко\u0301", replacement.Text);
            var request = editor.Input();
            Assert.AreEqual("молоко\nмолоко\u0301", request.Lyrics);
            Assert.AreEqual(request.Lyrics, request.Prompt.Lyrics);
            replacement.Text = "молоко молоко молоко";
            Assert.AreEqual("Music.Resing.MoreSyllables", hint.Text);
            editor.SetBusy(true, false);
            Assert.IsFalse(accent.IsEnabled);
        });
    }

    [TestMethod]
    public void ReplayKeepsTheOriginalPrefixAndSuffix()
    {
        using var root = new TestFolder();
        var job = Job(root.Jobs, root.Path, root.Path);
        var codes = Enumerable.Range(1, 250).ToArray();
        var variant = job.Variants[0] with { ExecutionReceipt = Receipt(codes, 58) };
        var recipe = MusicResingRecipe.Load(job, variant);
        var span = new MusicResingSpan(3, 6);
        var prompt = new MusicFtwPrompt("folk", "[Verse]\nМелодия звучит.");
        var draft = recipe.Draft(span, prompt, 123, 1.8);
        Assert.AreEqual(string.Join(",", codes[..75]), draft["semantic_keep"]!.GetValue<string>());
        var candidate = codes.ToArray();
        Array.Fill(candidate, 2_000, 75, 75);
        var replay = recipe.Replay(span, prompt, 123, 1.8, Receipt(candidate, 58));
        var replayCodes = replay["semantic_tokens"]!.GetValue<string>();
        Assert.AreEqual(string.Join(",", codes[..75].Concat(candidate[75..150]).Concat(codes[150..])), replayCodes);
        Assert.AreEqual(58L, replay["seed"]!.GetValue<long>());
        Assert.AreEqual(prompt.Lyrics, replay["lyrics"]!.GetValue<string>());
        candidate[15] = 999;
        Assert.ThrowsExactly<InvalidDataException>(() => recipe.Replay(span, prompt, 123, 1.8, Receipt(candidate, 58)));
    }

    [TestMethod]
    public void VocalEditKeepsPcmOutsideAndCrossfadesInsideTheRange()
    {
        using var root = new TestFolder();
        var source = Path.Combine(root.Path, "source.wav");
        var oldVoice = Path.Combine(root.Path, "old.wav");
        var newVoice = Path.Combine(root.Path, "new.wav");
        var output = Path.Combine(root.Path, "out.wav");
        var original = Constant(5, 800);
        MusicPcm16.Write(source, original);
        MusicPcm16.Write(oldVoice, Constant(5, 300));
        MusicPcm16.Write(newVoice, Constant(5, 550));
        MusicResingMix.Write(source, Stems(oldVoice), Stems(newVoice), new(1, 4), output, default);

        var patched = MusicPcm16.Read(output);
        Assert.AreEqual(original.Length, patched.Length);
        Assert.IsTrue(original.AsSpan(0, 48000 * 4).SequenceEqual(patched.AsSpan(0, 48000 * 4)));
        Assert.IsTrue(original.AsSpan(4 * 48000 * 4).SequenceEqual(patched.AsSpan(4 * 48000 * 4)));
        Assert.AreEqual((short)800, BinaryPrimitives.ReadInt16LittleEndian(patched.AsSpan(48000 * 4)));
        Assert.AreEqual((short)1050, BinaryPrimitives.ReadInt16LittleEndian(patched.AsSpan(2 * 48000 * 4)));

        static MusicStemReceipt Stems(string path) => new(path, path, "", "", "", "test", "cpu", 1);
    }

    [TestMethod]
    public void RuachTakeSuppliesWordsOnlyWhenTheDurationMatches()
    {
        using var root = new TestFolder();
        const string words = "Слы́шен голос в тишине";
        var card = JsonSerializer.Serialize(new
        {
            schema = "ruach.take-card/1", meta = new { seconds = 6.0 },
            recipe = new { lyrics = words, adapters = new[] { "../foreign-adapter" } }
        });
        var wave = Path.Combine(root.Path, "ruach.wav");
        MusicPcm16.Write(wave, Constant(6, 1000));
        using (var file = File.Open(wave, FileMode.Open, FileAccess.ReadWrite))
        using (var writer = new BinaryWriter(file))
        {
            var bytes = Encoding.UTF8.GetBytes(card);
            file.Position = file.Length;
            writer.Write("rsjs"u8);
            writer.Write(bytes.Length);
            writer.Write(bytes);
            if ((bytes.Length & 1) != 0) writer.Write((byte)0);
            file.Position = 4;
            writer.Write(checked((int)file.Length - 8));
        }
        using var waveInfo = JsonDocument.Parse("""{"format_name":"wav","duration":"6.000"}""");
        using var flacInfo = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            format_name = "flac", duration = "6.000", tags = new { RUACH_TAKE = card }
        }));
        using var wrong = JsonDocument.Parse("""{"format_name":"wav","duration":"18.000"}""");
        Assert.AreEqual(words, MusicRuachTake.ReadLyrics(wave, waveInfo.RootElement));
        Assert.AreEqual(words, MusicRuachTake.ReadLyrics(wave, flacInfo.RootElement));
        Assert.AreEqual("", MusicRuachTake.ReadLyrics(wave, wrong.RootElement));
    }

    [TestMethod]
    public void FtwExportPassportUsesTheReceiptAndOmitsTheRecipe()
    {
        using var root = new TestFolder();
        var job = Job(root.Jobs, root.Path, root.Path);
        var variant = job.Variants[0] with
        {
            Hardware = "Vulkan0", UsedRuntimePack = "ruach-windows-x64-beta/vulkan", DurationSeconds = 6,
            ExecutionReceipt = """{"steps":32,"solver":"midpoint","plan_seed":17,"semantic_tokens":"1,2,3","input_path":"C:/private/model"}"""
        };
        var tags = MusicSongMetadata.Create(job, variant, 0);
        using var passport = JsonDocument.Parse(tags[MusicFtwPassport.Tag]);
        var json = passport.RootElement;
        Assert.AreEqual("Vulkan0", json.GetProperty("device").GetString());
        Assert.AreEqual(job.RuntimeRevision, json.GetProperty("runtimeRevision").GetString());
        Assert.AreEqual(32, json.GetProperty("steps").GetInt32());
        Assert.AreEqual(17, json.GetProperty("scoreSeed").GetInt64());
        Assert.IsFalse(json.TryGetProperty("semantic_tokens", out _));
        Assert.IsFalse(tags[MusicFtwPassport.Tag].Contains("C:/private", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task FinishCreatesOneSeparateTrackAndCanBeRetried()
    {
        using var root = new TestFolder();
        var source = await CompleteSourceAsync(root.Jobs, Job(root.Jobs, root.Path, root.Path, artist: "Эльфиера"), Constant(6, 1000),
            Receipt(Enumerable.Range(1, 150).ToArray(), 45));
        var store = new MusicResingStore(root.Jobs);
        var draft = store.Create(new(source.Id, 0), new(1, 4), "Новый текст.",
            new MusicFtwPrompt("folk", "Новый текст."), null, 2, 77);
        var candidate = store.CandidateAudio(draft, 1);
        MusicPcm16.Write(candidate, Constant(6, 1100));
        draft.Candidates[1] = draft.Candidates[1] with
        {
            AudioHash = await MusicOutputPublisher.HashAsync(candidate, default),
            RenderReceipt = source.Variants[0].ExecutionReceipt
        };
        store.Save(draft);
        var encoder = new CopyEncoder();
        var publisher = new MusicResingPublish(root.Jobs, encoder);
        var result = await publisher.FinishAsync(draft, 1, "(перепевка)", null, null, default);
        var repeated = await publisher.FinishAsync(draft, 1, "(re-sung)", null, null, default);

        Assert.AreEqual(result.Id, repeated.Id);
        Assert.AreNotEqual(source.Id, result.Id);
        Assert.AreEqual(1, encoder.Encodes);
        Assert.AreEqual("Эльфиера", result.Artist);
        Assert.AreEqual("Контрольная песня", result.Title);
        Assert.AreEqual("Эльфиера — Контрольная песня (перепевка)", root.Jobs.Tracks(result.Id).Single().Title);
        Assert.AreEqual("Эльфиера — Контрольная песня (перепевка).wav", Path.GetFileName(result.Variants[0].ResultPath));
        Assert.AreEqual("Контрольная песня", MusicProjectSnapshot.FromJob(result).Title);
        Assert.AreEqual("Контрольная песня (перепевка)", encoder.Metadata!["title"]);
        Assert.AreEqual(source.Artist, encoder.Metadata["artist"]);
        Assert.AreEqual(1, root.Jobs.Tracks(source.Id).Count);
        Assert.AreEqual(source.Variants[0].ResultHash, await MusicOutputPublisher.HashAsync(source.Variants[0].ResultPath, default));
        Assert.AreEqual("music.resing", encoder.Metadata!["LOPATA_OPERATION"]);
        Assert.AreEqual(source.Id, result.Resing!.SourceJobId);
        Assert.AreEqual(6d, result.Variants[0].DurationSeconds!.Value);
    }


    [TestMethod]
    public async Task WorkspaceOpensTheEditorInsideTheMusicPageAndAddsTheFinishedSong()
    {
        using var root = new TestFolder();
        var jobs = root.Jobs;
        var source = await CompleteSourceAsync(jobs, Job(jobs, root.Path, root.Path, artist: "Эльфиера"), Constant(6, 1000),
            Receipt(Enumerable.Range(1, 150).ToArray(), 45));
        var store = new MusicResingStore(jobs);
        var draft = store.Create(new(source.Id, 0), new(1, 4), source.Lyrics,
            new MusicFtwPrompt(source.Style, source.Lyrics), null, 1, 77);
        var candidate = store.CandidateAudio(draft, 0);
        MusicPcm16.Write(candidate, Constant(6, 1200));
        draft.Candidates[0] = draft.Candidates[0] with
        {
            AudioHash = await MusicOutputPublisher.HashAsync(candidate, default),
            RenderReceipt = source.Variants[0].ExecutionReceipt
        };
        store.Save(draft);

        await ScenarioNavigationTests.Sta(() =>
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher));
            using var workspace = new MusicWorkspaceControl(new(Path.Combine(root.Path, "projects")), jobs,
                new(Path.Combine(root.Path, "output.json")), audioPlayer: new TestAudioPlayer());
            var localization = new LocalizationService();
            localization.Load("ru");
            workspace.Localize(localization.T);
            workspace.Generation.ConfigureVariation(source.Variation, source.Expert);
            workspace.Generation.SetOptions(new(source.Title, 1, null) { Artist = source.Artist });
            workspace.Resources["WindowBackgroundBrush"] = Brushes.Black;
            workspace.Resources["PanelBrush"] = new SolidColorBrush(Color.FromRgb(22, 30, 47));
            workspace.Resources["TextPrimaryBrush"] = Brushes.White;
            workspace.Resources["TextSecondaryBrush"] = Brushes.LightSteelBlue;
            workspace.Resources["SecondaryButtonBackgroundBrush"] = Brushes.DarkSlateGray;
            workspace.Resources["LineBrush"] = Brushes.SlateGray;
            workspace.Resources["AccentBrush"] = Brushes.RoyalBlue;
            workspace.Resources["UiBodyFontSize"] = 13d;
            workspace.Resources.MergedDictionaries.Add(new ResourceDictionary
                { Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative) });
            var host = new Border { Child = workspace, Background = new SolidColorBrush(Color.FromRgb(17, 24, 39)) };
            host.Measure(new System.Windows.Size(1460, 760));
            host.Arrange(new Rect(0, 0, 1460, 760));
            host.UpdateLayout();
            workspace.Tracks.AddTrack(jobs.Tracks(source.Id).Single());
            Assert.IsTrue(workspace.Generation.ResingButton.IsEnabled);
            workspace.Generation.ResingButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            PumpUntil(() =>
            {
                host.UpdateLayout();
                return Descendants(host).OfType<MusicResingEditor>().Any();
            });
            var editor = Descendants(host).OfType<MusicResingEditor>().Single();
            host.Measure(new System.Windows.Size(1460, 760));
            host.Arrange(new Rect(0, 0, 1460, 760));
            host.UpdateLayout();
            Assert.IsTrue(editor.ActualWidth > 1000 && editor.ActualHeight > 500);
            var loop = Descendants(editor).OfType<System.Windows.Controls.CheckBox>()
                .Single(box => AutomationProperties.GetAutomationId(box) == "Music.Resing.Loop");
            Assert.AreEqual(false, loop.IsChecked);
            var finish = Descendants(editor).OfType<System.Windows.Controls.Button>()
                .Single(button => AutomationProperties.GetAutomationId(button) == "Music.Resing.Finish");
            Assert.IsTrue(finish.IsEnabled);
            if (Environment.GetEnvironmentVariable("LOPATA_RESING_RENDER_DIR") is { Length: > 0 } render)
            {
                Directory.CreateDirectory(render);
                var bitmap = new RenderTargetBitmap(1460, 760, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(host);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = File.Create(Path.Combine(render, "music-resing-editor.png"));
                png.Save(output);
            }
            finish.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            PumpUntil(() => workspace.Tracks.SessionTracks.Count == 2);
            Assert.AreEqual("Эльфиера — Контрольная песня (перепевка)", workspace.Tracks.SessionTracks[0].Title);
            Assert.IsFalse(Descendants(host).OfType<MusicResingEditor>().Any());
            Assert.AreEqual(source.Variants[0].ResultPath, workspace.Tracks.SessionTracks[1].Path);
            Assert.AreEqual(source.Title, workspace.Generation.Options.Title);
            Assert.AreEqual(source.Artist, workspace.Generation.Options.Artist);

            var result = jobs.Load(workspace.Tracks.SessionTracks[0].JobId!);
            var project = workspace.Projects.Current;
            Assert.AreEqual(source.Title, project.Saved.Title);
            workspace.Projects.Open(project.Id);
            Assert.AreEqual(source.Title, workspace.Generation.Options.Title);

            var oldResult = result with { Title = result.ResultTitle, Resing = result.Resing! with { TitleSuffix = null } };
            jobs.Save(oldResult);
            var projects = new MusicProjects(Path.Combine(root.Path, "projects"));
            projects.SaveWorkspace(project, project.Saved with { Title = oldResult.Title });
            workspace.Projects.Open(project.Id);
            Assert.AreEqual(source.Title, workspace.Generation.Options.Title);
            Assert.AreEqual(source.Artist, workspace.Generation.Options.Artist);
            Assert.IsTrue(workspace.Tracks.SessionTracks.Any(track => track.Title == "Эльфиера — Контрольная песня (перепевка)"));
        });

        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                var child = VisualTreeHelper.GetChild(root, index);
                yield return child;
                foreach (var nested in Descendants(child)) yield return nested;
            }
        }

        static void PumpUntil(Func<bool> ready)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            var watch = System.Diagnostics.Stopwatch.StartNew();
            timer.Tick += (_, _) =>
            {
                if (ready() || watch.Elapsed > TimeSpan.FromSeconds(20)) frame.Continue = false;
            };
            timer.Start();
            try { System.Windows.Threading.Dispatcher.PushFrame(frame); }
            finally { timer.Stop(); }
            Assert.IsTrue(ready());
        }
    }

    [TestMethod]
    [DataRow("v2.1.2", false)]
    [DataRow("v2.1.0", true)]
    public async Task PhysicalRuachRendersAndPublishesARealSongWhenConfigured(string revision, bool interrupted)
    {
        var stand = Environment.GetEnvironmentVariable("LOPATA_RESING_PHYSICAL_STAND");
        if (string.IsNullOrWhiteSpace(stand)) Assert.Inconclusive("An isolated Ruach stand is required.");
        var completion = Environment.GetEnvironmentVariable("LOPATA_YUE_COMPLETION_STAND");
        if (interrupted && string.IsNullOrEmpty(completion)) Assert.Inconclusive("An isolated Ruach 2.1.0 sample is required.");
        var sample = completion is null ? Path.Combine(stand!, "sample")
            : Path.Combine(completion, "native", interrupted ? "old-q8" : "new-q8");
        var sampleName = completion is null ? "original" : "song";
        var folder = Path.Combine(stand!, "application-pipeline-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var jobs = new MusicGenerationJobs(Path.Combine(folder, "jobs"));
        var source = await CompleteSourceAsync(jobs, Job(jobs, Path.Combine(stand!, "models"), folder,
            new() { Format = MusicAudioFormat.Wav, AdditionalFormat = MusicAudioFormat.Flac }) with { RuntimeRevision = revision },
            MusicPcm16.Read(Path.Combine(sample, sampleName + ".wav")), File.ReadAllText(Path.Combine(sample, sampleName + ".json")));
        var sourceAudio = source.Variants[0];
        const string prefix = "Тихий дождь стучит в окно", suffix = "Утром снова будет свет";
        await new MusicLyricsTimingStore(jobs).PublishAsync(source.Id, 0, new MusicTimedLyrics
        {
            JobId = source.Id, Variant = 0, SourceLyrics = source.Lyrics,
            LyricsHash = MusicTimedLyrics.HashLyrics(source.Lyrics),
            AudioPayloadHash = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(sourceAudio.ResultPath, default),
            DurationSeconds = sourceAudio.DurationSeconds!.Value, Provider = "test", ProviderVersion = "1",
            Lines = [new(source.Lyrics.IndexOf(prefix, StringComparison.Ordinal), prefix.Length, 2, 5),
                new(source.Lyrics.IndexOf(suffix, StringComparison.Ordinal), suffix.Length, 10.1, 13)],
            Performance = new([new(prefix, 2, 5, MusicPerformedLine.Matched),
                new(suffix, 10.1, 13, MusicPerformedLine.Matched)])
        }, default);
        source = jobs.Load(source.Id);
        var store = new MusicResingStore(jobs);
        var request = "[Verse]\nТихий дождь стучит в окно\nСлы́шен ве́тер в вышине\nУтром снова будет свет\nЯ пою тебе ответ";
        var prompt = MusicFtwPrompt.Prepare(source.Style, request, source.Wishes);
        var draft = store.Create(new(source.Id, 0), new(6, 10), request, prompt, null, interrupted ? 2 : 1, 193781);
        var work = new MusicResingWork(jobs);
        using var logs = File.CreateText(Path.Combine(folder, "pipeline.log"));
        using var time = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        if (interrupted)
        {
            using var pause = CancellationTokenSource.CreateLinkedTokenSource(time.Token);
            await Assert.ThrowsAsync<OperationCanceledException>(() => work.RunAsync(draft, line =>
            {
                Log(line);
                if (line == "[Re-sing] Candidate 2/2.") pause.Cancel();
            }, pause.Token));
            draft = store.Load(draft.Source, draft.Id);
            Assert.IsNotNull(draft.Candidates[0].AudioHash);
            Assert.IsNull(draft.Candidates[1].AudioHash);
        }
        var completedHash = draft.Candidates[0].AudioHash;
        if (interrupted)
        {
            var failure = new MusicResingWork(jobs, new SimulatedSecondCandidateMemoryFailure());
            await Assert.ThrowsExactlyAsync<OutOfMemoryException>(() => failure.RunAsync(draft, Log, time.Token));
            draft = store.Load(draft.Source, draft.Id);
            Assert.AreEqual(completedHash, draft.Candidates[0].AudioHash);
            Assert.IsNotNull(draft.Candidates[1].RenderHash);
            Assert.IsNull(draft.Candidates[1].AudioHash);
        }
        draft = await work.RunAsync(draft, Log, time.Token);
        if (interrupted)
        {
            Assert.AreEqual(completedHash, draft.Candidates[0].AudioHash);
            Assert.IsNotNull(draft.Candidates[1].AudioHash);
        }
        var final = await new MusicResingPublish(jobs).FinishAsync(draft, 0, "(перепевка)", null, null, time.Token);
        var master = MusicPcm16.Read(final.Variants[0].AudioFile!);
        var original = MusicPcm16.Read(source.Variants[0].AudioFile!);
        Assert.AreEqual(original.Length, master.Length);
        Assert.IsTrue(original.AsSpan(0, 6 * 48000 * 4).SequenceEqual(master.AsSpan(0, 6 * 48000 * 4)));
        Assert.IsTrue(original.AsSpan(10 * 48000 * 4).SequenceEqual(master.AsSpan(10 * 48000 * 4)));
        Assert.IsFalse(original.AsSpan(6 * 48000 * 4, 4 * 48000 * 4).SequenceEqual(master.AsSpan(6 * 48000 * 4, 4 * 48000 * 4)));
        Assert.AreEqual(1, jobs.Tracks(final.Id).Count);
        Assert.AreEqual(revision, final.RuntimeRevision);
        foreach (var output in new[] { final.Variants[0].ResultPath, final.Variants[0].AdditionalPath! })
        {
            var tags = MusicLyricsTimingMetadata.Tags(await MusicLyricsTimingMetadata.ReadFile(output, time.Token));
            using var passport = JsonDocument.Parse(tags[MusicFtwPassport.Tag]);
            Assert.AreEqual(revision, passport.RootElement.GetProperty("runtimeRevision").GetString());
            Assert.AreEqual("CUDA0", passport.RootElement.GetProperty("device").GetString());
            Assert.IsFalse(passport.RootElement.TryGetProperty("semantic_tokens", out _));
        }
        var clipStore = new SongClipStore(Path.Combine(folder, "clip"));
        var clip = await SongClipImport.AddSongAsync(clipStore, new(), final.Variants[0].ResultPath, time.Token);
        var clipAudio = clipStore.Resolve(clip.Id, clip.Song);
        var clipMetadata = await SongClipSourceMetadata.ReadAsync(clipAudio, time.Token);
        Assert.AreEqual(request, clipMetadata.Lyrics);
        Assert.IsTrue(clipMetadata.Timings.Contains(suffix, StringComparison.Ordinal));
        Assert.IsFalse(clipMetadata.Timings.Contains("ве́тер", StringComparison.Ordinal));
        var verified = await SongClipSourceMetadata.TryReadVerifiedAsync(clipAudio, time.Token);
        Assert.IsNotNull(verified);
        var section = ShortsJob.SliceConfirmed(SongClipSourceMetadata.ConfirmedLines(verified), 9, 8);
        Assert.AreEqual(suffix, section.Single().Text);
        File.WriteAllText(Path.Combine(folder, "result-path.txt"), final.Variants[0].ResultPath);

        void Log(string line) { lock (logs) { logs.WriteLine(line); logs.Flush(); } }
    }

    private sealed class SimulatedSecondCandidateMemoryFailure : IMusicStemsWorker
    {
        public Task<MusicStemReceipt> SeparateAsync(string source, string sourceHash, string folder,
            Action<string> log, CancellationToken token) => throw new OutOfMemoryException("Simulated interruption during vocal separation.");
    }

    [TestMethod]
    public async Task PhysicalFtwIntroProposalCanBeUsedByGenerationWhenConfigured()
    {
        var stand = Environment.GetEnvironmentVariable("LOPATA_RESING_PHYSICAL_STAND");
        var completion = Environment.GetEnvironmentVariable("LOPATA_YUE_COMPLETION_STAND");
        if (string.IsNullOrEmpty(stand) || string.IsNullOrEmpty(completion))
            Assert.Inconclusive("An isolated Ruach intro stand is required.");
        using var root = new TestFolder();
        using var time = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var jobs = root.Jobs;
        var job = Job(jobs, Path.Combine(stand!, "models"), root.Path) with { DurationSeconds = 36 };
        var plan = jobs.StagePath(job.Id, ".abc");
        var original = File.ReadAllText(Path.Combine(completion!, "intro-reference", "torn-stoy-1.abc"));
        File.WriteAllText(plan, original);
        var variant = job.Variants[0] with { PlanFile = plan, PlanHash = await MusicOutputPublisher.HashAsync(plan, time.Token) };
        var review = await MusicFtwIntro.ReviewAsync(job, variant, time.Token);
        Assert.IsNotNull(review.Proposal);
        Assert.IsNotNull(review.ProposalSheet);
        Assert.IsTrue(review.Filled > 0);
        CollectionAssert.AreEqual(review.OriginalSheet.Notes.Vocal, review.ProposalSheet.Notes.Vocal);
        var selected = new MusicScoreVersion
        {
            Abc = review.Proposal, Hash = MusicScoreVersion.Stamp(review.Proposal),
            InputHash = MusicScoreVersion.Bind(job.Style, job.Lyrics, job.Expert.Cot, job.Loras),
            Origin = MusicFtwIntro.Origin, Cot = job.Expert.Cot
        };
        job = await MusicScorePipeline.CaptureAsync(jobs, job,
            new() { Enabled = true, Selected = [selected.Id], Versions = [selected] }, time.Token);
        var worker = new MusicFtwWorker(job.ModelsRoot, job.Variation);
        await new MusicGenerationRunner(jobs, worker).RunAsync(job.Id, time.Token);
        var done = jobs.Load(job.Id).Variants[0];
        Assert.IsTrue(done.Completed);
        Assert.AreEqual(selected.Id, done.ScoreVersionId);
        Assert.IsNotNull(done.EffectivePlanFile);
        var effective = await MusicScoreNative.InspectAsync(File.ReadAllText(done.EffectivePlanFile), time.Token);
        CollectionAssert.AreEqual(review.ProposalSheet.Notes.Ins, effective.Sheet.Notes.Ins);
    }

    private static MusicGenerationJob Job(MusicGenerationJobs jobs, string models, string output, MusicOutputSettings? settings = null, string artist = "") =>
        jobs.Create(models, output, "Контрольная песня", 1, 18,
            "Russian language, acoustic indie pop, clear solo female vocal from the first bar, guitar, 96 BPM",
            "[Verse]\nТихий дождь стучит в окно\nСлышен голос в тишине\nУтром снова будет свет\nЯ пою тебе ответ",
            expert: MusicFtwCatalog.Defaults(MusicFtwCatalog.Q8), outputSettings: settings ?? new() { Format = MusicAudioFormat.Wav }, artist: artist);

    private static async Task<MusicGenerationJob> CompleteSourceAsync(MusicGenerationJobs jobs, MusicGenerationJob job,
        byte[] samples, string receipt)
    {
        var master = Path.Combine(jobs.Folder(job.Id), "source.wav");
        MusicPcm16.Write(master, samples);
        var variant = job.Variants[0];
        File.Copy(master, variant.ResultPath);
        var hash = await MusicOutputPublisher.HashAsync(master, default);
        if (variant.AdditionalPath is { } additional)
            await MusicAudioEncoder.Default.EncodeAsync(master, additional, job.Output!.AdditionalFormat!.Value,
                job.Output.AdditionalBitrate, new Dictionary<string, string>(), default);
        job = job with { Variants = [variant with
        {
            AudioFile = master, AudioHash = hash, ResultHash = hash, DurationSeconds = samples.Length / 192000d,
            AdditionalHash = variant.AdditionalPath is { } extra ? await MusicOutputPublisher.HashAsync(extra, default) : null,
            ExecutionReceipt = receipt, Completed = true, KaraokeReadiness = MusicKaraokeReadiness.Unavailable
        }] };
        jobs.Save(job);
        return job;
    }

    private static string Receipt(int[] codes, long seed) => new JsonObject
    {
        ["seed"] = seed, ["cfg_lyrics"] = 1.6, ["semantic_tokens"] = string.Join(",", codes)
    }.ToJsonString();

    private static byte[] Constant(int seconds, short value)
    {
        var buffer = new byte[seconds * 192000];
        for (var index = 0; index < buffer.Length; index += 2)
            BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(index, 2), value);
        return buffer;
    }

    private sealed class TestFolder : IDisposable
    {
        internal readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LOPATA-resing-" + Guid.NewGuid().ToString("N"));
        internal TestFolder() => Directory.CreateDirectory(Path);
        internal MusicGenerationJobs Jobs => new(System.IO.Path.Combine(Path, "jobs"));
        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }

    private sealed class TestAudioPlayer : IMusicAudioPlayer
    {
        public bool IsReady => false;
        public bool IsPlaying => false;
        public TimeSpan Duration => TimeSpan.Zero;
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

    private sealed class CopyEncoder : IMusicAudioEncoder
    {
        public int Encodes { get; private set; }
        public IReadOnlyDictionary<string, string>? Metadata { get; private set; }
        public Task EncodeAsync(string wavPath, string destination, MusicAudioFormat format, int bitrate,
            IReadOnlyDictionary<string, string> metadata, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Encodes++;
            Metadata = metadata;
            File.Copy(wavPath, destination);
            return Task.CompletedTask;
        }
    }
}
