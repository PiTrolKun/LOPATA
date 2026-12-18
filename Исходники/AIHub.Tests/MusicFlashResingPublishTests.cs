using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashResingPublishTests
{
    [TestMethod]
    [DataRow(false, 12, true)]
    [DataRow(false, 12, false)]
    [DataRow(true, 16, true)]
    [DataRow(true, 16, false)]
    [DataRow(true, 9, true)]
    public async Task SelectedTakeRemainsEditableAndDoesNotOverwriteTheOriginal(bool tail, int seconds, bool abc)
    {
        using var sample = new Example();
        var (source, draft) = await sample.PrepareAsync(tail, seconds, abc);
        var jobs = sample.Jobs;
        var encoder = new CopyEncoder();
        var publish = new MusicResingPublish(jobs, encoder);
        var suffix = tail ? "(продолжение)" : "(перепевка)";
        var result = await publish.FinishAsync(draft, 0, suffix, null, null, default);
        var again = await publish.FinishAsync(draft, 0, "(other language)", null, null, default);
        Assert.AreEqual(result.Id, again.Id);
        Assert.AreNotEqual(source.Id, result.Id);
        Assert.AreEqual(1, encoder.Encodes);
        Assert.AreEqual("Песня " + suffix, result.ResultTitle);
        Assert.AreEqual("Песня", result.EditorTitle);
        Assert.AreEqual(draft.Lyrics, result.Lyrics);
        Assert.IsNull(result.FtwPrompt);
        Assert.IsNull(result.FlashSource);
        Assert.AreEqual(tail, result.Resing!.RecreateTail!.Value);
        Assert.AreEqual(tail ? null : MusicStemsCatalog.ModelRevision, result.Resing.SeparatorRevision);
        Assert.AreEqual(source.Id, result.Resing.SourceJobId);
        Assert.AreEqual("music.resing", encoder.Metadata!["LOPATA_OPERATION"]);
        using var meta = JsonDocument.Parse(encoder.Metadata["LOPATA_FLASH"]);
        Assert.AreEqual(source.Id, meta.RootElement.GetProperty("sourceJob").GetString());
        Assert.AreEqual(2.07, meta.RootElement.GetProperty("requestedSeconds").GetDouble());
        Assert.AreEqual(2d, meta.RootElement.GetProperty("cutSeconds").GetDouble());
        var (_, variant) = new MusicResingWork(jobs).ReadSource(new(result.Id, 0));
        Assert.AreEqual(72, variant.LanguageSeed);
        Assert.AreEqual(source.Variants[0].SoundSeed, variant.SoundSeed);
        Assert.AreEqual((double)seconds, variant.DurationSeconds!.Value);
        Assert.AreEqual(1, jobs.Tracks(result.Id).Count);
        Assert.AreEqual(abc && !tail, File.Exists(variant.PlanFile));
        Assert.AreEqual(abc && !tail ? "full" : "off", result.Expert.Cot);
        Assert.AreEqual(abc ? "full" : "off", jobs.Load(source.Id).Expert.Cot);
        Assert.AreEqual(draft.Candidates[0].FlashAssets, variant.FlashAssets);
        Assert.IsTrue(File.Exists(sample.DraftFile(draft, ".replay.json")));
        File.Delete(sample.DraftFile(draft, ".vae"));
        var recipe = await MusicFlashResingRecipe.LoadAsync(jobs, new(result.Id, 0), result, default);
        Assert.AreEqual((double)seconds, recipe.Seconds);
        var next = await MusicFlashTakes.CreateAsync(jobs, result.Id, 0, 3.2, default);
        Assert.AreEqual(result.Id, next.FlashSource!.JobId);
        await MusicOutputPublisher.VerifyCompletedAsync(jobs, source.Id, 0, default);
    }

    [TestMethod]
    [DataRow(".vae")]
    [DataRow(".replay.json")]
    [DataRow("source")]
    public async Task CorruptAssetsOrReplacedSourceFailBeforeChoosingOrEncoding(string part)
    {
        using var sample = new Example();
        var (source, draft) = await sample.PrepareAsync(false, 12);
        var file = part == "source" ? source.Variants[0].ResultPath : sample.DraftFile(draft, part);
        File.AppendAllText(file, "changed");
        var encoder = new CopyEncoder();
        var publish = new MusicResingPublish(sample.Jobs, encoder);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => publish.FinishAsync(draft, 0, "edit", null, null, default));
        Assert.IsNull(new MusicResingStore(sample.Jobs).Latest(draft.Source)!.ResultJobId);
        Assert.AreEqual(0, encoder.Encodes);
    }

    [TestMethod]
    public async Task RejectsLongInteriorSelectionBeforePublishing()
    {
        using var sample = new Example();
        var (_, draft) = await sample.PrepareAsync(true, 12);
        draft = draft with { Span = new(2, 10) };
        new MusicResingStore(sample.Jobs).Save(draft);
        var publish = new MusicResingPublish(sample.Jobs, new CopyEncoder());
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => publish.FinishAsync(draft, 0, "edit", null, null, default));
    }

    [TestMethod]
    public async Task LongerContinuationRetainsNewPerformanceBeyondTheOldEnd()
    {
        using var sample = new Example();
        var (source, draft) = await sample.PrepareAsync(true, 16);
        var timing = new MusicLyricsTimingStore(sample.Jobs);
        await SaveTiming(source, 1, 10);
        var publish = new MusicResingPublish(sample.Jobs, new CopyEncoder());
        var result = await publish.FinishAsync(draft, 0, "edit", null,
            (job, _, _) => SaveTiming(job, .9, 14), default);
        var edited = await timing.ReadForEditingAsync(result, 0, default);
        Assert.IsNotNull(edited);
        Assert.AreEqual(1d, edited.Lines[0].StartSeconds);
        Assert.AreEqual(14d, edited.Lines[1].StartSeconds);
        Assert.AreEqual("intro\nnew", edited.Performance!.Text());

        async Task SaveTiming(MusicGenerationJob job, double intro, double last)
        {
            var variant = job.Variants[0];
            await timing.SaveAnalysisAsync(job.Id, 0, new MusicTimedLyrics
            {
                JobId = job.Id, Variant = 0, SourceLyrics = job.Lyrics,
                AudioPayloadHash = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(variant.ResultPath, default),
                LyricsHash = MusicTimedLyrics.HashLyrics(job.Lyrics), Provider = "test", ProviderVersion = "1",
                DurationSeconds = variant.DurationSeconds!.Value,
                Lines = [new(0, 5, intro, intro + .5), new(6, 3, last, last + .5)],
                Performance = new([new("intro", intro, intro + .5, MusicPerformedLine.Matched),
                    new(job.Lyrics[6..], last, last + .5, MusicPerformedLine.Matched)])
            }, false, default);
        }
    }

    private sealed class Example : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("Flash-Песня-").FullName;
        internal MusicGenerationJobs Jobs => new(Path.Combine(_root, "jobs"));

        internal string DraftFile(MusicResingDraft draft, string suffix) =>
            Path.Combine(new MusicResingStore(Jobs).Folder(draft.Source, draft.Id), draft.Candidates[0].FlashAssets!.Id + suffix);

        internal async Task<(MusicGenerationJob Source, MusicResingDraft Draft)> PrepareAsync(bool tail, int seconds, bool abc = true)
        {
            var jobs = Jobs;
            var settings = MusicFlashCatalog.Defaults();
            settings.Values["abc"] = abc ? 1 : 0;
            var source = jobs.Create(_root, _root, "Песня", 1, 12, "rock", "intro\nold",
                expert: settings, outputSettings: new() { Format = MusicAudioFormat.Wav });
            var variant = source.Variants[0];
            var master = Path.Combine(jobs.Folder(source.Id), "master.wav");
            MusicPcm16.Write(master, new byte[12 * 192000]);
            File.Copy(master, variant.ResultPath);
            var hash = await MusicOutputPublisher.HashAsync(master, default);
            var original = await Assets(master, 12, source.Lyrics, variant.LanguageSeed);
            source = source with
            {
                Variants = [variant with
                {
                    Completed = true, ResultHash = hash, AudioHash = hash, AudioFile = master,
                    FlashAssets = original, DurationSeconds = 12, KaraokeReadiness = MusicKaraokeReadiness.Unavailable
                }],
                FlashSource = new(Guid.NewGuid().ToString("N"), 0, original, 2, 2)
            };
            jobs.Save(source);
            var store = new MusicResingStore(jobs);
            var draft = store.Create(new(source.Id, 0), new(2.07, tail ? 12 : 9.07), "intro\nnew",
                new MusicFtwPrompt(source.Style, "intro\nnew"), null, 1, 72);
            var audio = store.CandidateAudio(draft, 0);
            MusicPcm16.Write(audio, new byte[seconds * 192000]);
            draft.Candidates[0] = draft.Candidates[0] with
            {
                AudioHash = await MusicOutputPublisher.HashAsync(audio, default),
                FlashAssets = await Assets(audio, seconds, draft.Lyrics, 72, tail),
                RenderReceipt = abc && !tail ? """{"score":"X:1\nK:C\nC|"}""" : "{}",
                Stems = tail ? null : new MusicStemReceipt("", "", "", "", "", "test", "cpu", 1)
            };
            store.Save(draft);
            return (source, draft);

            async Task<MusicFlashAssets> Assets(string path, int length, string words, int seed, bool ending = false)
            {
                var body = new { caption = source.Style, lyrics = words, lm_seed = seed, seed = variant.SoundSeed,
                    music_tokens = string.Join(",", Enumerable.Range(1, length * 25)), score = abc && !ending ? "X:1\nK:C\nC|" : "" };
                File.WriteAllText(Path.ChangeExtension(path, ".replay.json"), JsonSerializer.Serialize(body));
                File.WriteAllBytes(Path.ChangeExtension(path, ".vae"), new byte[length * 25 * 512]);
                return await MusicFlashTakes.CaptureAsync(Path.GetDirectoryName(path)!, path, default);
            }
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }

    private sealed class CopyEncoder : IMusicAudioEncoder
    {
        public int Encodes { get; private set; }
        public IReadOnlyDictionary<string, string>? Metadata { get; private set; }

        public Task EncodeAsync(string wavPath, string destination, MusicAudioFormat format, int bitrate,
            IReadOnlyDictionary<string, string> metadata, CancellationToken token)
        {
            Encodes++;
            Metadata = metadata;
            File.Copy(wavPath, destination);
            return Task.CompletedTask;
        }
    }
}
