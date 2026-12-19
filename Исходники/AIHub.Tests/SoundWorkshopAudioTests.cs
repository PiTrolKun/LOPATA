using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SoundWorkshopAudioTests
{
    [TestMethod]
    public async Task FourFormatsPreserveAuthorArtworkAndTailWithoutPublishingPrivatePaths()
    {
        var root = Directory.CreateTempSubdirectory("lopata-workshop-");
        try
        {
            using var storage = ManagedWorkStorage.Use(new(root.FullName, () => new()));
            using var audit = ComponentAudit.UseTestStore(Path.Combine(root.FullName, "audit"));
            var source = Path.Combine(root.FullName, "Исходник №1.wav");
            var bytes = new byte[48000 * 4];
            for (int i = 0; i < bytes.Length; i += 4)
            {
                var sample = (short)(8000 * Math.Sin(i * Math.PI * 220 / 48000));
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i), sample);
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i + 2), (short)-sample);
            }
            MusicPcm16.Write(source, bytes);
            await AudioMetadataWriter.AttachAsync(source, MusicAudioFormat.Wav,
                new Dictionary<string, string> { ["artist"] = "Исполнитель", ["title"] = "Песня",
                    ["lyrics"] = "Первый куплет\nПрипев", ["LOPATA_PROJECT"] = root.FullName },
                [MusicCoverArt.Default], default);
            var hash = await MusicAudioTaskFiles.HashAsync(source, default);
            var dry = await SoundWorkshopAudio.LoadAsync(source, default);
            Assert.AreEqual(SoundWorkshopAudio.Rate * 2, dry.Length);
            var folder = Path.Combine(root.FullName, new string('я', 115), new string('ё', 115));
            foreach (var format in Enum.GetValues<MusicAudioFormat>())
            {
                var path = Path.Combine(folder, "Копия" + MusicOutputSettings.Extension(format));
                await SoundWorkshopAudio.ExportAsync(path, dry, source, "Проект", "bypass", default);
                var read = await AudioConversionMetadata.ReadAsync(MusicAudioRuntime.Default, path, default);
                Assert.AreEqual("Исполнитель", read.Tags["artist"]);
                Assert.AreEqual("Песня", read.Tags["title"]);
                Assert.AreEqual("Первый куплет\nПрипев", read.Tags["lyrics"]);
                Assert.AreEqual("bypass", read.Tags["LOPATA_SOUND_WORKSHOP"]);
                Assert.IsFalse(read.Tags.ContainsKey("LOPATA_PROJECT"));
                var provenance = JsonSerializer.Deserialize<OutputProvenance>(read.Tags["LOPATA_PROVENANCE"]);
                Assert.AreEqual("sound-workshop/export", provenance?.Scenario);
                Assert.AreEqual(0, provenance?.Models.Length);
                CollectionAssert.AreEqual(MusicCoverArt.Default.Data, read.Covers.Single().Data);
                var actual = await SoundWorkshopAudio.LoadAsync(path, default);
                Assert.IsTrue(Math.Abs(actual.Length - dry.Length) <= 4);
                Assert.IsTrue(actual.TakeLast(500).Any(sample => Math.Abs(sample) > .05f));
                if (!MusicOutputSettings.Lossy(format)) CollectionAssert.AreEqual(dry, actual);
            }
            Assert.AreEqual(hash, await MusicAudioTaskFiles.HashAsync(source, default));
            var pair = Path.Combine(root.FullName, "Голос.wav");
            var music = Path.Combine(root.FullName, "Музыка.wav");
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                SoundWorkshopAudio.ExportPairAsync(pair, dry, source, "", "gain", music, [2,0], source, "", default));
            Assert.IsFalse(File.Exists(pair) || File.Exists(music));
            await SoundWorkshopAudio.ExportPairAsync(pair, dry, source, "", "gain", music, null, source, "", default);
            Assert.IsTrue(File.Exists(pair));
            Assert.AreEqual(hash, await MusicAudioTaskFiles.HashAsync(music, default));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task NoOverwriteNoInvalidMixNoPartialExportAfterCancellation()
    {
        var root = Directory.CreateTempSubdirectory("lopata-workshop-");
        try
        {
            using var audit = ComponentAudit.UseTestStore(Path.Combine(root.FullName, "audit"));
            var source = Path.Combine(root.FullName, "source.wav");
            MusicPcm16.Write(source, new byte[48000 * 4]);
            var before = File.ReadAllBytes(source);
            var output = Path.Combine(root.FullName, "out.wav");
            await Assert.ThrowsExactlyAsync<IOException>(() =>
                SoundWorkshopAudio.ExportAsync(source, [0, 0], source, "", "", default));
            await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
                SoundWorkshopAudio.ExportAsync(output, [0, 0], source, "", "", new CancellationToken(true)));
            foreach (var sample in new[] { float.NaN, -1.02f, 1.1f })
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                    SoundWorkshopAudio.ExportAsync(output, [sample, 0], source, "", "", default));
            CollectionAssert.AreEqual(before, File.ReadAllBytes(source));
            Assert.IsFalse(File.Exists(output));
            Assert.IsFalse(root.EnumerateDirectories(".lopata-audio-*").Any());
        }
        finally { root.Delete(true); }
    }
}
