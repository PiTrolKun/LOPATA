using System.IO;
using System.IO.Compression;
using System.Text;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameSidePlaneSuggestionTests
{
    [TestMethod]
    public void SeparatesTheNumericDistancesAndLeavesTheOriginalMasksUntouched()
    {
        using var files = new VideoPreparationTests.TestFiles();
        const int width = 12;
        const int height = 8;
        var distance = Enumerable.Range(0, width * height)
            .Select(index => (index % width / 4) switch { 0 => 1f, 1 => 3f, _ => 8f }).ToArray();
        distance[0] = float.NaN;
        distance[1] = .01f;
        distance[11] = 100f;
        var terrain = WriteTerrain(files.File("geometry.npz"), distance);
        var existing = new ThrowingGameSideCollisionData(6, 4, new byte[24], new byte[24], new byte[24], new());
        existing.Background[2] = 1;
        var proposal = ThrowingGameSidePlaneSuggestion.Build(existing, terrain, default);
        Assert.IsNotNull(proposal);
        Assert.AreEqual(6, proposal.Width);
        Assert.AreEqual(4, proposal.Height);
        Assert.IsTrue(proposal.NearBoundary is > 1 and < 3);
        Assert.IsTrue(proposal.FarBoundary is > 3 and < 8);
        CollectionAssert.AreEqual(new byte[] { 1, 1, 2, 2, 3, 3 }, proposal.Owners[..6]);
        Assert.AreEqual((byte)1, existing.Background[2]);
        Assert.AreEqual(0, existing.Middle.Count(value => value != 0));

        var sameSize = new ThrowingGameSideCollisionData(width, height,
            new byte[distance.Length], new byte[distance.Length], new byte[distance.Length], new());
        var sameSizeProposal = ThrowingGameSidePlaneSuggestion.Build(sameSize, terrain, default);
        Assert.IsNotNull(sameSizeProposal);
        Assert.AreEqual((byte)0, sameSizeProposal.Owners[0]);
        Assert.AreEqual((byte)1, sameSizeProposal.Owners[1]);
        Assert.AreEqual((byte)3, sameSizeProposal.Owners[11]);
    }

    [TestMethod]
    public void UniformDistancesAndCroppedOrMissingMapsLeavePlanesForManualMarking()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var data = new ThrowingGameSideCollisionData(6, 4, new byte[24], new byte[24], new byte[24], new());
        var archive = files.File("geometry.npz");
        var terrain = WriteTerrain(archive, Enumerable.Range(0, 96).Select(index => 1f + .0001f * index).ToArray());
        Assert.IsNull(ThrowingGameSidePlaneSuggestion.Build(data, terrain, default));
        File.Delete(archive);
        terrain = WriteTerrain(archive, null);
        Assert.IsNull(ThrowingGameSidePlaneSuggestion.Build(data, terrain, default));
        File.Delete(archive);
        terrain = WriteTerrain(archive, Enumerable.Range(0, 96).Select(index => (float)index + 1).ToArray());
        var partial = terrain with { Summary = terrain.Summary with { Crop = [1, 0, 11, 8], Width = 11 } };
        Assert.IsNull(ThrowingGameSidePlaneSuggestion.Build(data, partial, default));
        var top = terrain with { Camera = new(ThrowingGamePerspective.Top, 90) };
        Assert.IsNull(ThrowingGameSidePlaneSuggestion.Build(data, top, default));
    }

    private static ThrowingGameTerrainResult WriteTerrain(string path, float[]? distances)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteArray(archive, "source_size", "<i8", "(2,)", writer => WriteIntegers(writer, 24, 16));
        WriteArray(archive, "native_crop", "<i8", "(4,)", writer => WriteIntegers(writer, 0, 0, 24, 16));
        WriteArray(archive, "model_size", "<i8", "(2,)", writer => WriteIntegers(writer, 12, 8));
        WriteArray(archive, "model_crop", "<i8", "(4,)", writer => WriteIntegers(writer, 0, 0, 12, 8));
        WriteArray(archive, "depth", "<f4", "(8, 12)", writer =>
        {
            for (var index = 0; index < 96; index++)
                writer.Write((index % 12 / 4) switch { 0 => 8f, 1 => 3f, _ => 1f });
        });
        if (distances is not null)
            WriteArray(archive, "distance", "<f4", "(8, 12)", writer =>
            {
                foreach (var value in distances) writer.Write(value);
            });

        var directory = Path.GetDirectoryName(path)!;
        var summary = new ThrowingGameTerrainSummary(24, 16, 24, 16, [0, 0, 24, 16], false,
            [null, null], [null, null], null, .1, 0, [], null, null, false, false);
        return new(Guid.NewGuid().ToString("N"), "scene.png", new(), new(ThrowingGamePerspective.Side, null), null,
            Path.Combine(directory, "height.png"), Path.Combine(directory, "distance.png"), summary, null);
    }

    private static void WriteArray(ZipArchive zip, string name, string type, string shape, Action<BinaryWriter> write)
    {
        using var writer = new BinaryWriter(zip.CreateEntry(name + ".npy").Open(), Encoding.ASCII);
        var header = Encoding.ASCII.GetBytes($"{{'descr': '{type}', 'fortran_order': False, 'shape': {shape}, }}\n");
        writer.Write(new byte[] { 0x93, (byte)'N', (byte)'U', (byte)'M', (byte)'P', (byte)'Y', 1, 0 });
        writer.Write((ushort)header.Length);
        writer.Write(header);
        write(writer);
    }

    private static void WriteIntegers(BinaryWriter writer, params long[] values)
    {
        foreach (var value in values) writer.Write(value);
    }
}
