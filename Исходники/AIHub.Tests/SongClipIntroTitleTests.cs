using System.IO;
using AIHub.Services.LyricVideo;
using SkiaSharp;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipIntroTitleTests
{
    [TestMethod]
    public void MixedSongTitleAndArtistRenderDistinctChineseGlyphs()
    {
        using var face = SKFontManager.Default.MatchCharacter("Segoe UI", SKFontStyle.Normal, ["zh-Hans"], '战');
        if (face is null) Assert.Inconclusive("No system font for Chinese titles is installed.");
        using var drawing = new SceneDrawing();
        using var normal = Card(drawing, "CoCo Lee - 战歌", "李玟");
        using var swapped = Card(drawing, "CoCo Lee - 歌战", "玟李");
        // Two missing-glyph boxes would be identical after exchanging these characters.
        Assert.IsFalse(Band(normal, 330, 455).SequenceEqual(Band(swapped, 330, 455)), "Artist");
        Assert.IsFalse(Band(normal, 480, 720).SequenceEqual(Band(swapped, 480, 720)), "Title");

        if (Environment.GetEnvironmentVariable("LOPATA_TEST_INTRO_FRAME_DIR") is { Length: > 0 } directory)
        {
            using var png = normal.Encode(SKEncodedImageFormat.Png, 100);
            using var output = File.Create(Path.Combine(directory, "SongClipIntro-Han.png"));
            png.SaveTo(output);
        }
    }

    [TestMethod]
    public void TitleWrappingUsesTheRenderedWidthsAndPreservesUnicodeScalars()
    {
        using var drawing = new SceneDrawing();
        var text = string.Concat(Enumerable.Repeat("战歌𠀀", 10));
        var lines = drawing.Wrap(text, 74, 340);
        Assert.AreEqual(text, string.Concat(lines));
        Assert.IsTrue(lines.Length > 1);
        foreach (var line in lines)
        {
            Assert.IsFalse(char.IsLowSurrogate(line[0]) || char.IsHighSurrogate(line[^1]));
            using var bitmap = new SKBitmap(500, 140);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.Black);
            drawing.Text(canvas, line, 250, 96, 74, SKColors.White, true);
            for (int y = 0; y < bitmap.Height; ++y)
            {
                Assert.AreEqual(SKColors.Black, bitmap.GetPixel(70, y));
                Assert.AreEqual(SKColors.Black, bitmap.GetPixel(430, y));
            }
        }
    }

    [TestMethod]
    public void MixedTitleDoesNotChangeTheUprightSegoeTitleThatFollows()
    {
        using var drawing = new SceneDrawing();
        using var before = Card(drawing, "ЛОПАТА — Новый день", "English title");
        using var mixed = Card(drawing, "战歌", "李玟");
        using var after = Card(drawing, "ЛОПАТА — Новый день", "English title");
        Assert.IsTrue(before.GetPixelSpan().SequenceEqual(after.GetPixelSpan()));
    }

    private static ReadOnlySpan<byte> Band(SKBitmap bitmap, int top, int bottom) =>
        bitmap.GetPixelSpan().Slice(top * bitmap.RowBytes, (bottom - top) * bitmap.RowBytes);

    private static SKBitmap Card(SceneDrawing drawing, string title, string artist)
    {
        var bitmap = new SKBitmap(SceneRenderer.Width, SceneRenderer.Height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(ClipTitleCards.Background);
        ClipTitleCards.Song(drawing, canvas, title, artist);
        return bitmap;
    }
}
