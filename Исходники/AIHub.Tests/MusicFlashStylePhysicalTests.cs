using System.IO;
using System.Text;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashStylePhysicalTests
{
    [TestMethod, TestCategory("Native")]
    public async Task PhysicalFlashContinuesFromRecordingAndPublishesOnlyNewSongWhenConfigured()
    {
        var sample = Environment.GetEnvironmentVariable("LOPATA_FLASH_STYLE_SAMPLE");
        var words = Environment.GetEnvironmentVariable("LOPATA_FLASH_STYLE_WORDS");
        var models = Environment.GetEnvironmentVariable("LOPATA_FLASH_COVER_MODELS");
        var root = Environment.GetEnvironmentVariable("LOPATA_FLASH_COVER_OUTPUT");
        if (string.IsNullOrWhiteSpace(sample) || string.IsNullOrWhiteSpace(words) ||
            string.IsNullOrWhiteSpace(models) || string.IsNullOrWhiteSpace(root))
            Assert.Inconclusive("An isolated 12-second recording, its words, installed Flash models and an output folder are required.");

        using var time = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var token = time.Token;
        var originalHash = await MusicAudioTaskFiles.HashAsync(sample!, token);
        var sourceLyrics = (await File.ReadAllTextAsync(words!, new UTF8Encoding(false, true), token)).Trim();
        var id = Guid.NewGuid().ToString("N");
        var output = Directory.CreateDirectory(Path.Combine(root!, "style-" + id)).FullName;
        using var log = File.CreateText(Path.Combine(output, "pipeline.log"));
        log.AutoFlush = true;
        var tokenized = false;
        void Write(string line)
        {
            lock (log)
            {
                tokenized |= line.Contains(MusicFlashRuntime.Tokenizer + " · exit 0", StringComparison.Ordinal);
                log.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {line}");
            }
        }
        var jobs = new MusicGenerationJobs(Path.Combine(output, "jobs"));
        var task = await MusicAudioTaskFiles.CaptureAsync(new()
        {
            Enabled = true, Mode = MusicAudioTaskMode.StyleAndVoice, SourceLyrics = sourceLyrics,
            Source = new(sample!) { Start = 0, End = 12 }
        }, jobs.Folder(id), MusicFlashCatalog.Variation, token);
        var source = task?.Source;
        Assert.IsNotNull(source);
        Assert.AreEqual(originalHash, source.OriginSha256);
        Assert.AreEqual(12d, MusicWaveFile.ReadDuration(source.Path).TotalSeconds, .0001);

        const string style = "Russian punk rock song, male lead vocal, energetic electric guitars, bass and live drums";
        var lyrics = """
            [Verse 1]
            Ночью мастер сел за стол,
            Старый ящик вдруг ожил.
            Он ЛОПАТУ в нём завёл —
            И экран заговорил.

            [Chorus]
            Эй, ЛОПАТА, глубже рой!
            Под железом клад зарой!
            Текст и музыку достань —
            И машине волю дай!
            """.ReplaceLineEndings("\n");
        const int seconds = 36;
        var job = jobs.Create(models!, output, "Flash punk", 1, seconds, style, lyrics,
            expert: MusicFlashCatalog.Defaults(), outputSettings: new() { Format = MusicAudioFormat.Wav }, requestedJobId: id);
        jobs.Save(job with { AudioTask = task });
        var worker = new MusicFlashWorker(models!);
        worker.Log += Write;
        using var preview = new MemoryStream();
        var endings = new List<double>();
        worker.Preview += (block, previewSeconds, final) =>
        {
            if (final) endings.Add(previewSeconds);
            preview.Write(block);
        };
        await new MusicGenerationRunner(jobs, worker, log: Write).RunAsync(id, token);
        Assert.IsTrue(tokenized, "Expected successful tokenization of the supplied recording.");

        var done = await MusicOutputPublisher.VerifyCompletedAsync(jobs, id, 0, token);
        var take = done.Variants.Single();
        Assert.IsTrue(MusicGenerationJobs.ResultVisible(take));
        Assert.IsTrue(MusicFlashTakes.CanRenderSound(jobs, done, 0));
        Assert.IsNotNull(take.FlashAssets);
        var input = await MusicFlashTakes.ResolveAsync(jobs, new(id, 0, take.FlashAssets, null, null), token);
        var replay = await MusicFlashRequest.ReadReplayAsync(input.ReplayPath, token);
        Assert.AreEqual(lyrics, replay["lyrics"]?.GetValue<string>());
        Assert.AreEqual(take.LanguageSeed, replay["lm_seed"]!.GetValue<int>());
        Assert.AreEqual(take.SoundSeed, replay["seed"]!.GetValue<int>());
        foreach (var key in new[] { "source_tokens", "source_start", "source_end" })
            Assert.IsFalse(replay.ContainsKey(key), key);
        var frames = MusicFlashRequest.ReadCodes(replay, "Missing generated codes.").Length;
        var duration = MusicWaveFile.ReadDuration(take.ResultPath).TotalSeconds;
        Assert.IsTrue(duration > 0 && duration <= seconds + .08);
        Assert.AreEqual(frames / (double)MusicFlashResingRecipe.FramesPerSecond, duration, .0001);
        Assert.AreEqual((long)frames * MusicFlashResingRecipe.BytesPerFrame, new FileInfo(input.LatentPath).Length);
        Assert.AreEqual(duration, endings.Single(), .0001);
        var pcm = MusicPcm16.Read(take.ResultPath);
        Assert.AreEqual(pcm.LongLength, preview.Length);
        Assert.IsTrue(pcm.Any(b => b != 0));
        VerifyNoCopiedAudio(MusicPcm16.Read(source.Path), pcm, preview.ToArray());
        await MusicAudioTaskFiles.VerifyAsync(source, token);
        Assert.AreEqual(originalHash, await MusicAudioTaskFiles.HashAsync(sample!, token));

        using var probe = JsonDocument.Parse(await MusicAudioRuntime.Default.RunAsync(true,
            ["-v", "error", "-show_entries", "format_tags", "-of", "json", take.ResultPath], token));
        var tags = probe.RootElement.GetProperty("format").GetProperty("tags");
        Assert.AreEqual(MusicFlashCatalog.Variation, tags.GetProperty("LOPATA_VARIATION").GetString());
        using var operation = JsonDocument.Parse(tags.GetProperty("LOPATA_AUDIO_OPERATION").GetString()!);
        Assert.AreEqual("StyleAndVoice", operation.RootElement.GetProperty("operation").GetString());
        Assert.AreEqual(originalHash, operation.RootElement.GetProperty("source").GetProperty("OriginSha256").GetString());
        using var flash = JsonDocument.Parse(tags.GetProperty("LOPATA_FLASH").GetString()!);
        Assert.AreEqual(take.FlashAssets.ReplayHash, flash.RootElement.GetProperty("replayHash").GetString());
        Assert.AreEqual(take.FlashAssets.LatentHash, flash.RootElement.GetProperty("latentHash").GetString());
        var sound = await MusicFlashTakes.CreateAsync(jobs, done.Id, 0, null, token);
        Assert.IsNull(sound.AudioTask);
        var next = MusicGenerationRunner.BuildRequest(sound, sound.Variants.Single()) with { FlashInput = input };
        var body = await MusicFlashRequest.CreateAsync(next, false, token);
        Assert.AreEqual(replay["music_tokens"]!.GetValue<string>(), body["music_tokens"]!.GetValue<string>());
        Assert.AreEqual(lyrics, body["lyrics"]!.GetValue<string>());
        Assert.IsFalse(body.ContainsKey("source_tokens"));
        Write($"Verified 12s sample, {duration}s output, {frames} codes, {preview.Length} bytes of preview, SHA256 {take.ResultHash}");
    }

    private static void VerifyNoCopiedAudio(byte[] source, byte[] result, byte[] preview)
    {
        const int second = 48000 * 4;
        for (var offset = 0; offset + second <= source.Length; offset += second)
        {
            var chunk = source.AsSpan(offset, second);
            if (!chunk.ContainsAnyExcept((byte)0)) continue;
            Assert.AreEqual(-1, result.AsSpan().IndexOf(chunk), "Recording found in the published PCM.");
            Assert.AreEqual(-1, preview.AsSpan().IndexOf(chunk), "Recording found in the preview.");
        }
    }
}
