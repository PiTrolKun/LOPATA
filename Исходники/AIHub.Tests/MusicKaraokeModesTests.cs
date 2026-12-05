using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass]
public sealed class MusicKaraokeModesTests
{
    [TestMethod]
    public void SpellingAndStretchStayAuthoredAndOnlyRealAdditionsGetMarkers()
    {
        const string author = "[Spoken]\r\nВообще-то нет...\r\nСделать один ма-а-аленький клип!\r\n[Beat Drop]\r\nЛО-ПА-ТА!\r\n\r\n[Verse]\r\nАвторская строка";
        var entries = new MusicPerformedLine[]
        {
            new("вообще то нет", 4.16, 5.2, MusicPerformedLine.Addition),
            new("сделать один маленький клип", 8.96, 10, MusicPerformedLine.Addition),
            new("лопата", 13.2, 14.1, MusicPerformedLine.Matched),
            new("лопата", 16.64, 17.3, MusicPerformedLine.Addition),
            new("неподтверждено", 18, 19, MusicPerformedLine.Candidate),
            new("[вздох]", 20, 20.5, MusicPerformedLine.VocalEvent)
        };
        var projected = MusicKaraokeText.Build(Timing(author, entries), author, bindsDraft: true)!;

        Assert.AreEqual(MusicTimedLyrics.Normalize(author).Replace("ЛО-ПА-ТА!\n", "ЛО-ПА-ТА!\nлопата\n[вздох]\n"), projected.Text);
        Assert.AreEqual(2, projected.Cues.Count(cue => cue.Mark.HasValue));
        Assert.AreEqual(author.IndexOf("ЛО-ПА-ТА!", StringComparison.Ordinal) + "ЛО-ПА-ТА!".Length, projected.At(16.8)!.Mark);
        var first = projected.At(4.5)!.Intent!.Value;
        Assert.AreEqual("Вообще-то нет...", author.Substring(first.Start, first.Length));
        Assert.IsNull(projected.Cues[4].Result);
        Assert.IsNull(projected.Cues[4].Mark);
        Assert.IsNull(projected.At(19));
        CollectionAssert.AreEqual(new[] { "лопата", "[вздох]" },
            projected.Changes.Select(range => projected.Text.Substring(range.Start, range.Length)).ToArray());
        var unconfirmed = projected.Unconfirmed.Single();
        Assert.AreEqual("Авторская строка", projected.Text.Substring(unconfirmed.Start, unconfirmed.Length));
    }

    [TestMethod]
    public void UnconfirmedRangesKeepEachOccurrenceAndPreserveTheResultText()
    {
        const string source = "[Verse]\r\n  повтор  \r\n — \r\n  повтор  \r\n[Coda]";
        var normalized = MusicTimedLyrics.Normalize(source);
        var timing = Timing(source, [new("повтор", 1, 2, MusicPerformedLine.Matched),
            new("эх", 2, 3, MusicPerformedLine.Addition)]) with
        { Lines = [new(normalized.IndexOf("повтор", StringComparison.Ordinal), "повтор".Length, 1, 2)] };

        var projection = MusicKaraokeText.Build(timing, source, bindsDraft: true)!;
        Assert.AreEqual("[Verse]\n  повтор  \nэх\n — \n  повтор  \n[Coda]", projection.Text);
        var range = projection.Unconfirmed.Single();
        Assert.AreEqual(projection.Text.LastIndexOf("повтор", StringComparison.Ordinal), range.Start);
        Assert.AreEqual("повтор".Length, range.Length);

        var candidateOnly = Timing(source, [new("повтор", 1, 2, MusicPerformedLine.Candidate)]);
        var uncertain = MusicKaraokeText.Build(candidateOnly, source, bindsDraft: true)!;
        Assert.AreEqual(normalized, uncertain.Text);
        Assert.IsEmpty(uncertain.Unconfirmed);
    }

    [TestMethod]
    [DataRow(MusicPerformedLine.Candidate, "лопота лопа", 79.08, 81.48, false)]
    [DataRow(MusicPerformedLine.Addition, "лопота лопа", 79.08, 81.48, true)]
    [DataRow(MusicPerformedLine.Candidate, "лопота", 79.08, 81.48, false)]
    [DataRow(MusicPerformedLine.Candidate, "лопо лопа", 79.08, 81.48, false)]
    [DataRow(MusicPerformedLine.Candidate, "новая фраза", 79.08, 81.48, false)]
    [DataRow(MusicPerformedLine.Candidate, "лопота лопа", 79.08, 83, false)]
    public void AClosePhraseUsesOnlyTheRepeatBetweenItsMeasuredNeighbors(string kind, string heard, double start, double end, bool replaces)
    {
        const string before = "Свежий трейлер подарю!";
        const string chant = "Ло-па-та! Ло-па-та!";
        const string after = "Вся видюха занята!";
        var source = $"{before}\n\n[Chorus]\n{chant}\n{after}\n\n[Chorus]\n{chant}";
        var timing = (Timing(source, [new("свежий трейлер подарю", 75.64, 77.56, MusicPerformedLine.Matched),
            new(heard, start, end, kind), new("вся видюха занята", 82.56, 85.08, MusicPerformedLine.Matched)]) with
        {
            DurationSeconds = 90,
            Lines = [new(0, before.Length, 75.64, 77.56),
                new(source.IndexOf(after, StringComparison.Ordinal), after.Length, 82.56, 85.08)]
        });

        var projection = MusicKaraokeText.Build(timing, source, bindsDraft: true)!;
        Assert.AreEqual($"{before}\n\n[Chorus]\n{(replaces ? heard : chant)}\n{after}\n\n[Chorus]\n{chant}", projection.Text);
        Assert.HasCount(replaces ? 1 : 2, projection.Unconfirmed);
        Assert.AreEqual(projection.Text.LastIndexOf(chant, StringComparison.Ordinal), projection.Unconfirmed[^1].Start);
        Assert.HasCount(replaces ? 1 : 0, projection.Changes);
        var cue = projection.At(80);
        if (replaces)
        {
            Assert.IsNotNull(cue);
            Assert.AreEqual(kind, cue.Line.Kind);
            Assert.AreEqual(projection.Changes.Single(), cue.Result!.Value);
            Assert.IsNull(cue.Intent);
        }
        else Assert.IsNull(cue);
    }

    [TestMethod]
    public void ProjectionUsesKnownReplacementAndDoesNotAttachMarksToUnrelatedText()
    {
        const string source = "[Verse]\nя иду туда\nдождь";
        var timing = Timing(source, [new("я бегу туда", 0, 1, MusicPerformedLine.Matched),
            new("эх", 1.2, 1.4, MusicPerformedLine.Addition), new("дождь", 2, 2.5, MusicPerformedLine.Matched)]) with
        { Lines = [new(8, "я иду туда".Length, 0, 1)] };

        var draft = MusicKaraokeText.Build(timing, source, bindsDraft: true)!;
        Assert.AreEqual("[Verse]\nя бегу туда\nэх\nдождь", draft.Text);
        Assert.IsNotNull(draft.At(.5)!.Mark);
        var unrelated = MusicKaraokeText.Build(timing, "Different draft", bindsDraft: false)!;
        Assert.AreEqual(draft.Text, unrelated.Text);
        Assert.IsFalse(unrelated.Cues.Any(cue => cue.Mark is not null || cue.Intent is not null));
        CollectionAssert.AreEqual(new[] { "я бегу туда", "эх" },
            unrelated.Changes.Select(range => unrelated.Text.Substring(range.Start, range.Length)).ToArray());
    }

    [TestMethod]
    public void ResultFollowsPlaybackWhenTheSingerSwapsTwoAuthorLines()
    {
        const string source = "[Verse]\nПервый куплет\n[Chorus]\nЗнакомый припев\nНеслышная строка";
        var timing = Timing(source, [
            new("Знакомый припев", 1, 2, MusicPerformedLine.Matched),
            new("Эй", 3, 4, MusicPerformedLine.Addition),
            new("Первый куплет", 5, 6, MusicPerformedLine.Matched)]);

        var projection = MusicKaraokeText.Build(timing, source, bindsDraft: true)!;

        Assert.AreEqual("Знакомый припев\nЭй\nПервый куплет\nНеслышная строка", projection.Text);
        Assert.IsTrue(projection.At(1.5)!.Result!.Value.Start < projection.At(3.5)!.Result!.Value.Start);
        Assert.IsTrue(projection.At(3.5)!.Result!.Value.Start < projection.At(5.5)!.Result!.Value.Start);
        Assert.IsTrue(projection.At(1.5)!.Intent!.Value.Start > projection.At(5.5)!.Intent!.Value.Start);
        Assert.AreEqual("Неслышная строка", projection.Text.Substring(projection.Unconfirmed[0].Start, projection.Unconfirmed[0].Length));
    }

    [TestMethod, DataRow(true), DataRow(false)]
    public Task KaraokeUsesRedOnlyForModelLinesAndKeepsTheUsualAuthorHighlight(bool dark) => ScenarioNavigationTests.Sta(() =>
    {
        const string source = "Авторская строка\nСледующая строка";
        var performance = MusicKaraokeText.Build(Timing(source, [new("Авторская строка", 0, 1, MusicPerformedLine.Matched),
            new("Спетое дополнение", 1, 2, MusicPerformedLine.Addition)]), source, bindsDraft: true)!;
        using var editor = new MusicLyricsEditor();
        var localizer = new LocalizationService();
        localizer.Load(dark ? "ru" : "en");
        editor.Localize(localizer.T);
        editor.Resources["PanelBrush"] = Paint(dark ? "#172033" : "#FFFFFF");
        editor.Resources["TextPrimaryBrush"] = Paint(dark ? "#F8FAFC" : "#1F1F1F");
        editor.Resources["TextSecondaryBrush"] = Paint(dark ? "#AAB4C4" : "#5D6470");
        editor.Resources["AccentBrush"] = Paint("#2563EB");
        editor.Resources["KaraokeChangeBrush"] = Paint(dark ? "#83AA88" : "#3D7046");
        editor.Resources["KaraokePlaybackBrush"] = Paint(dark ? "#E27979" : "#AB3D43");
        editor.Lyrics = source;
        editor.ShowKaraoke(performance, []);
        editor.SetResultHighlight(performance.Changes.Single(), playing: false);

        var host = new Border { Background = (Brush)editor.Resources["PanelBrush"], Child = editor };
        const int width = 340, height = 285;
        host.Measure(new Size(width, height));
        host.Arrange(new Rect(0, 0, width, height));
        host.UpdateLayout();
        var legend = ScenarioNavigationTests.LogicalDescendants(editor).OfType<WrapPanel>()
            .Single(panel => AutomationProperties.GetAutomationId(panel) == "Music.Karaoke.ColorLegend");
        Assert.AreEqual(Visibility.Visible, legend.Visibility);
        Assert.IsTrue(legend.Opacity < 1 && legend.ActualHeight < 28);
        var label = new[] { "Author", "Changes", "Playback", "Unconfirmed" }.Select(key => localizer.T("Music.Karaoke.Legend" + key)).ToArray();
        CollectionAssert.AreEqual(label, ScenarioNavigationTests.LogicalDescendants(legend).OfType<TextBlock>().Select(block => block.Text).ToArray());
        var result = ScenarioNavigationTests.LogicalDescendants(editor).OfType<TextBox>()
            .Single(box => AutomationProperties.GetAutomationId(box) == "Music.Lyrics.Result");
        var model = CountColors(result);
        Assert.IsTrue(model.Green > 20 && model.Red > 20 && model.Blue == 0, $"Unexpected model line colors: {model}.");
        var textAdorners = AdornerLayer.GetAdornerLayer(result).GetAdorners(result).OfType<MusicLyricsColorAdorner>();
        Assert.AreEqual(1, textAdorners.Count(adorner => HasDecoration(VisualTreeHelper.GetDrawing(adorner))));

        editor.SetResultHighlight(performance.At(.5)!.Result, playing: false);
        var author = CountColors(result);
        Assert.IsTrue(author.Green > 20 && author.Red == 0 && author.Blue > 20, $"Unexpected author line colors: {author}.");
        Assert.AreEqual(source, editor.Lyrics);
        Assert.AreEqual(performance.Text, result.Text);

        editor.ShowKaraoke(null, []);
        Assert.AreEqual(Visibility.Collapsed, legend.Visibility);
        editor.SetIntentHighlight(performance.At(.5)!.Intent, mark: null, playing: false);
        var authoredBox = ScenarioNavigationTests.LogicalDescendants(editor).OfType<TextBox>()
            .Single(box => AutomationProperties.GetAutomationId(box) == "Music.Lyrics");
        var intent = CountColors(authoredBox);
        Assert.IsTrue(intent.Green == 0 && intent.Red == 0 && intent.Blue > 20, $"Unexpected author mode colors: {intent}.");

        (int Green, int Red, int Blue) CountColors(TextBox box)
        {
            host.UpdateLayout();
            var top = (int)box.TransformToAncestor(host).Transform(new Point()).Y;
            var bottom = Math.Min(height, top + (int)box.ActualHeight);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(host);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            var green = 0; var red = 0; var blue = 0;
            for (var i = top * width * 4; i < bottom * width * 4; i += 4)
            {
                var (b, g, r) = (pixels[i], pixels[i + 1], pixels[i + 2]);
                if (g > r + 15 && g > b + 14) green++;
                if (r > g + 30 && r > b + 25) red++;
                if (b > g + 32 && b > r + 45) blue++;
            }
            return (green, red, blue);
        }

        static SolidColorBrush Paint(string rgb) => new((Color)ColorConverter.ConvertFromString(rgb));
        static bool HasDecoration(Drawing? drawing) => drawing is GeometryDrawing ||
            drawing is DrawingGroup group && group.Children.Any(HasDecoration);
    });

    private static MusicTimedLyrics Timing(string lyrics, MusicPerformedLine[] entries) => new()
    {
        JobId = Guid.NewGuid().ToString("N"), Variant = 0, SourceLyrics = MusicTimedLyrics.Normalize(lyrics),
        LyricsHash = MusicTimedLyrics.HashLyrics(lyrics), AudioPayloadHash = new string('a', 64),
        DurationSeconds = 25, Provider = "fixture", ProviderVersion = "1", Performance = new(entries)
    };
}
