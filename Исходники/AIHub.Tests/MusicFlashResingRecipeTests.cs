using System.IO;
using System.Text.Json.Nodes;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashResingRecipeTests
{
    private static readonly MusicFtwPrompt Prompt = new("blues", "[Verse]\nНовый куплет.");
    private const int Frames = 500;
    private const int SoundSeed = 456;
    private const int MusicSeed = 123;

    [TestMethod]
    public async Task SevenSecondsKeepsScoreAndSoundSeedAndRestoresOriginalEnding()
    {
        using var files = new MusicProjectTests.Files();
        var (jobs, job) = await SourceAsync(files);
        var recipe = await LoadAsync(jobs, job);
        var span = new MusicResingSpan(3.92, 10.92);
        var draft = recipe.Draft(span, Prompt, MusicSeed, false);
        Assert.AreEqual(20d, recipe.Seconds);
        Assert.AreEqual(83f, draft["bpm"]!.GetValue<float>());
        Assert.IsTrue(draft["abc"]!.GetValue<bool>());
        Assert.Contains("=84", draft["score"]!.GetValue<string>());
        Assert.AreEqual(Prompt.Lyrics, draft["lyrics"]!.GetValue<string>());
        Assert.AreEqual(SoundSeed, draft["seed"]!.GetValue<int>());
        Assert.AreEqual(MusicSeed, draft["lm_seed"]!.GetValue<int>());
        Assert.IsFalse(draft.ContainsKey("music_tokens"));
        Assert.AreEqual(string.Join(",", Enumerable.Range(0, Frames)), draft["source_tokens"]!.GetValue<string>());

        var codes = Enumerable.Range(0, 98).Concat(Enumerable.Repeat(700, 300));
        var replay = recipe.Replay(span, Prompt, MusicSeed, Receipt(draft, codes));
        Assert.IsFalse(replay.ContainsKey("source_tokens"));
        Assert.IsFalse(replay.ContainsKey("source_end"));
        var joined = replay["music_tokens"]!.GetValue<string>().Split(',').Select(int.Parse).ToArray();
        CollectionAssert.AreEqual(Enumerable.Range(0, Frames).Select(i => i is >= 98 and < 273 ? 700 : i).ToArray(), joined);
        recipe.ValidateRendered(replay, Receipt(replay, joined));
        joined[^1] = 0;
        Assert.ThrowsExactly<InvalidDataException>(() => recipe.ValidateRendered(replay, Receipt(replay, joined)));
    }

    [TestMethod]
    public async Task NewEndingKeepsOnlyEvenPrefixAndCanChangeLengthWithoutRepeatingOldScore()
    {
        using var files = new MusicProjectTests.Files();
        var (jobs, job) = await SourceAsync(files);
        var recipe = await LoadAsync(jobs, job);
        var span = new MusicResingSpan(3.99, 20);
        var request = recipe.Draft(span, Prompt, MusicSeed, true);
        Assert.AreEqual(-1, request["duration"]!.GetValue<int>());
        Assert.IsFalse(request["abc"]!.GetValue<bool>());
        Assert.AreEqual("", request["score"]!.GetValue<string>());
        Assert.AreEqual(MathF.BitIncrement(3.92f), request["source_end"]!.GetValue<float>());
        var latent = recipe.SourcePath(span)!;
        var before = File.ReadAllBytes(latent);
        using var copied = new MemoryStream();
        await MusicFlashWorker.CopyPrefixAsync(latent, copied, request, default);
        CollectionAssert.AreEqual(before[..(98 * 512)], copied.ToArray());
        CollectionAssert.AreEqual(before, File.ReadAllBytes(latent));

        var newCodes = Enumerable.Range(0, 98).Concat(Enumerable.Repeat(700, 480)).ToArray();
        recipe.ValidateRendered(request, Receipt(request, newCodes));
        newCodes[97] = 888;
        Assert.ThrowsExactly<InvalidDataException>(() => recipe.ValidateRendered(request, Receipt(request, newCodes)));
        Assert.ThrowsExactly<InvalidDataException>(() => recipe.Draft(new(3, 10.01), Prompt, MusicSeed, true));
        Assert.ThrowsExactly<InvalidDataException>(() => recipe.Draft(span, Prompt, MusicSeed, false));
        Assert.ThrowsExactly<InvalidDataException>(() => recipe.Draft(new(13, 20), Prompt, MusicSeed, true));
    }

    [TestMethod]
    public async Task EditsAtZeroHaveNoSourceAndShortOnesPreserveTheRestWithoutAScore()
    {
        using var files = new MusicProjectTests.Files();
        var (jobs, job) = await SourceAsync(files, score: false);
        var recipe = await LoadAsync(jobs, job);
        foreach (var span in new[] { new MusicResingSpan(0, 2), new MusicResingSpan(0, 20) })
        {
            var tail = MusicFlashResingRange.IsTail(span);
            var body = recipe.Draft(span, Prompt, MusicSeed, tail);
            Assert.IsFalse(body.ContainsKey("source_tokens"));
            Assert.IsFalse(body.ContainsKey("source_end"));
            Assert.IsFalse(body["abc"]!.GetValue<bool>());
            Assert.IsNull(recipe.SourcePath(span));
            if (tail)
            {
                Assert.AreEqual("", body["plan"]!.GetValue<string>());
                continue;
            }
            var replay = recipe.Replay(span, Prompt, MusicSeed, Receipt(body, Enumerable.Repeat(900, 50)));
            var joined = replay["music_tokens"]!.GetValue<string>().Split(',');
            Assert.AreEqual("900", joined[49]);
            Assert.AreEqual("50", joined[50]);
        }
    }

    [TestMethod]
    public async Task InvalidCodesPartialOrStaleDraftAndChangedSourceAreRejected()
    {
        using var files = new MusicProjectTests.Files();
        var (jobs, job) = await SourceAsync(files);
        var recipe = await LoadAsync(jobs, job);
        var span = new MusicResingSpan(2, 5);
        var body = recipe.Draft(span, Prompt, MusicSeed, false);
        var good = Enumerable.Range(0, 50).Concat(Enumerable.Repeat(850, 75)).ToArray();
        foreach (var bad in new[] { good[..^1], Enumerable.Range(0, Frames).ToArray(),
                     good[..^1].Append(32768).ToArray(), good[..^1].Append(-1).ToArray() })
            Assert.ThrowsExactly<InvalidDataException>(() => recipe.Replay(span, Prompt, MusicSeed, Receipt(body, bad)));
        Assert.ThrowsExactly<InvalidDataException>(() => recipe.Replay(span, Prompt, MusicSeed + 1, Receipt(body, good)));
        Assert.ThrowsExactly<InvalidDataException>(() => recipe.Replay(span, Prompt, MusicSeed, "{"));
        await File.AppendAllTextAsync(recipe.SourcePath(span)!, "tampered");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => LoadAsync(jobs, job));
    }

    private static string Receipt(JsonObject request, IEnumerable<int> codes)
    {
        var result = request.DeepClone().AsObject();
        result.Remove("source_tokens");
        result.Remove("source_start");
        result.Remove("source_end");
        result["music_tokens"] = string.Join(",", codes);
        return result.ToJsonString();
    }

    private static Task<MusicFlashResingRecipe> LoadAsync(MusicGenerationJobs jobs, MusicGenerationJob job) =>
        MusicFlashResingRecipe.LoadAsync(jobs, new(job.Id, 0), job, default);

    private static async Task<(MusicGenerationJobs Jobs, MusicGenerationJob Job)> SourceAsync(
        MusicProjectTests.Files files, bool score = true)
    {
        var jobs = new MusicGenerationJobs(Path.Combine(files.Root, "Музыка и песни"));
        var settings = MusicFlashCatalog.Defaults();
        settings.Values["seed"] = SoundSeed;
        var source = jobs.Create(files.Root, files.Root, "Песня", 1, 20, "blues", "Старый куплет.",
            expert: settings, outputSettings: new() { Format = MusicAudioFormat.Wav }, durationAutomatic: true);
        var stage = jobs.StagePath(source.Id, ".wav");
        var replay = new JsonObject
        {
            ["seed"] = SoundSeed, ["caption"] = source.Style, ["lyrics"] = source.Lyrics,
            ["plan"] = "bpm: 83\nduration: 20\nkeyscale: A minor\ntimesignature: 2",
            ["score"] = score ? "X:1\nM:2/4\nQ:1/4=84\nK:Am\nA2|\n" : "",
            ["music_tokens"] = string.Join(",", Enumerable.Range(0, Frames))
        };
        await File.WriteAllTextAsync(Path.ChangeExtension(stage, ".replay.json"), replay.ToJsonString());
        var latent = new byte[Frames * 512];
        new Random(11).NextBytes(latent);
        await File.WriteAllBytesAsync(Path.ChangeExtension(stage, ".vae"), latent);
        var assets = await MusicFlashTakes.CaptureAsync(jobs, source.Id, stage, default);
        var completed = source.Variants[0] with
        {
            Completed = true, DurationSeconds = 20, FlashAssets = assets,
            ResultHash = new string('A', 64), AudioHash = new string('B', 64)
        };
        var job = source with { Variants = [completed] };
        jobs.Save(job);
        return (jobs, job);
    }
}
