using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Models;
using AIHub.Services.CharacterCards;
using AIHub.Services;
using AIHub.Services.VisualScenario;

namespace AIHub.Tests;

[TestClass]
public sealed class CardPromptTests
{
    // Optional on a workstation with the installed visual Advisor. The input is an existing
    // front view of a clothed adult in a blue T-shirt and knee-length cycling shorts.
    [TestMethod, DoNotParallelize]
    public async Task InstalledAdvisorDistinguishesBlueSportswearFromBeigeSet()
    {
        var path = Environment.GetEnvironmentVariable("LOPATA_CARD_SPORTS_FRONT");
        if (string.IsNullOrWhiteSpace(path)) Assert.Inconclusive("Opt-in clothed front view and local Gemma required.");
        var temp = Directory.CreateTempSubdirectory("cards-audit-");
        using var audit = ComponentAudit.UseTestStore(temp.FullName, enabled: false);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await EngineSetService.Shared.InitializeForRunAsync(timeout.Token);
        var engine = new CardEngine(new VisualComponents(new StorageSettingsStore().LoadOrCreate(), 1));
        try
        {
            var p = new CardProject { Age = 20, Beige = true };
            var other = await engine.InspectAsync(p, 0, path, timeout.Token);
            Assert.AreEqual("Cards.InspectionClothes", other.Reason);
        }
        finally
        {
            await engine.RetireAsync();
            temp.Delete(true);
        }
    }

    [TestMethod]
    [DataRow(17, false)]
    [DataRow(18, true)]
    [DataRow(24, true)]
    public void ArtistGetsStoredAgeWithoutAnyWardrobeReview(int age, bool adult)
    {
        Assert.IsTrue(CardWork.NeedsAdvisor(CardAction.Create));
        Assert.IsTrue(CardWork.NeedsAdvisor(CardAction.Import));
        Assert.IsTrue(CardWork.NeedsAdvisor(CardAction.Discuss));
        Assert.IsFalse(CardWork.NeedsAdvisor(CardAction.Dress));
        foreach (var source in Enum.GetValues<CardStyleSource>())
        {
            var prompt = CardPrompts.Dress(new() { Age = age }, "Синие туфли", source);
            StringAssert.Contains(prompt, $"{age}-year-old");
            Assert.AreEqual(!adult, prompt.Contains("fully dressed"));
            Assert.AreEqual(adult, prompt.Contains("original bust volume"));
            Assert.AreEqual(source != CardStyleSource.None, prompt.Contains("Image two"));
            Assert.AreEqual(source == CardStyleSource.SelectedLook, prompt.Contains("selected outfit"));
            Assert.AreEqual(source == CardStyleSource.Sample, prompt.Contains("sample wearer"));
        }
    }

    [TestMethod]
    public void AgeAndClothingAreReappliedAtEveryView()
    {
        var p = new CardProject { Age = 17 };
        var first = CardPrompts.View(p, 0, "curly brown hair");
        StringAssert.Contains(first, "curly brown hair");
        p.Beige = true;
        Assert.AreEqual(first, CardPrompts.View(p, 0, "curly brown hair"));
        for (var index = 0; index < 3; index++)
        {
            var text = CardPrompts.View(p, index, null);
            StringAssert.Contains(text, "17-year-old");
            StringAssert.Contains(text, "covering the torso and waist");
            StringAssert.Contains(text, "knee-length shorts");
            StringAssert.Contains(text, CardPrompts.Pose(index));
            var inspection = CardPrompts.Inspect(p, index);
            StringAssert.Contains(inspection, "opaque T-shirt");
            StringAssert.Contains(inspection, "age-appropriate knee-length shorts");
            Assert.IsFalse(inspection.Contains("crop top"));
            Assert.IsFalse(text.Contains("crop top"));
        }
        StringAssert.Contains(CardPrompts.Dress(p, "Blue jacket", CardStyleSource.None), "fully dressed");
        p.Age = 18;
        var adult = CardPrompts.View(p, 0, null);
        StringAssert.Contains(adult, "18-year-old");
        StringAssert.Contains(adult, "crop top");
        StringAssert.Contains(adult, "no padding, shaping or compression");
        var beige = CardPrompts.Outfit(p);
        var wardrobe = CardPrompts.Dress(p, "Платье", CardStyleSource.None);
        p.Beige = false;
        var defaultOutfit = CardPrompts.Outfit(p);
        Assert.IsFalse(string.IsNullOrWhiteSpace(defaultOutfit));
        Assert.AreNotEqual(beige, defaultOutfit);
        for (var index = 0; index < 3; index++)
        {
            var view = CardPrompts.View(p, index, null);
            StringAssert.Contains(view, "18-year-old");
            StringAssert.Contains(view, CardPrompts.Pose(index));
            StringAssert.Contains(view, defaultOutfit);
        }
        StringAssert.Contains(CardPrompts.View(p, 2, null), "both heels");
        Assert.AreEqual(wardrobe, CardPrompts.Dress(p, "Платье", CardStyleSource.None));
        StringAssert.Contains(wardrobe, "opaque clothing");
        p.Beige = true;
        StringAssert.Contains(CardPrompts.Inspect(p, 0), "opaque sports crop top");
        var sample = CardPrompts.Dress(p, "", CardStyleSource.Sample);
        StringAssert.Contains(sample, "Image two is a sample of clothing or style only");
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => CardPrompts.View(p, 3, null));
        p.Age = 0;
        Assert.ThrowsExactly<ArgumentException>(() => CardPrompts.View(p, 0, null));
        Assert.ThrowsExactly<ArgumentException>(() => CardPrompts.Dress(p, "Boots", CardStyleSource.None));
    }

    [TestMethod]
    public void SwimBriefsAreForAdultMaleBaseViewsOnly()
    {
        var p = new CardProject { Age = 35, Beige = true, Gender = CardGender.Male };
        foreach (var i in Enumerable.Range(0, 3))
        {
            foreach (var prompt in new[] { CardPrompts.View(p, i, null), CardPrompts.Inspect(p, i) })
            {
                StringAssert.Contains(prompt, "35-year-old male");
                StringAssert.Contains(prompt, "swim briefs");
                StringAssert.Contains(prompt, "Bare upper body");
                Assert.IsFalse(prompt.Contains("crop top"));
            }
        }
        StringAssert.Contains(CardPrompts.SideFromFront(p), "swim briefs");
        StringAssert.Contains(CardPrompts.Advisor(p, false), "35-year-old male");
        var dress = CardPrompts.Dress(p, "Свитер", CardStyleSource.None);
        Assert.IsFalse(dress.Contains("bust volume"));
        Assert.IsFalse(dress.Contains("swim briefs"));
        p.Age = 17;
        p.Beige = false;
        foreach (var i in Enumerable.Range(0, 3))
        {
            StringAssert.Contains(CardPrompts.View(p, i, null), "loose-fitting opaque cotton boxer shorts");
            StringAssert.Contains(CardPrompts.Inspect(p, i), "mid-thigh");
            Assert.IsFalse(CardPrompts.View(p, i, null).Contains("swim briefs"));
        }
        StringAssert.Contains(CardPrompts.SideFromFront(p), "boxer shorts");
        p.Gender = CardGender.Female;
        StringAssert.Contains(CardPrompts.Inspect(p, 1), "opaque T-shirt");
        StringAssert.Contains(CardPrompts.SideFromFront(p), "knee-length shorts");
        p.Gender = CardGender.Male;
        p.Beige = true;
        p.Age = 18;
        StringAssert.Contains(CardPrompts.Outfit(p), "swim briefs");
        p.Gender = CardGender.Female;
        StringAssert.Contains(CardPrompts.Outfit(p), "crop top");
        StringAssert.Contains(CardPrompts.Inspect(p, 1), "crop top");
    }

    [TestMethod]
    public void TurnUsesWholeBodyAndOnlyReinforcesEarsIdentifiedOnTheReference()
    {
        var p = new CardProject { Age = 30, Beige = true };
        var turn = CardPrompts.View(p, 1, "long wavy red hair, pointed ears, slender build");
        StringAssert.Contains(turn, "Strict side profile");
        StringAssert.Contains(CardPrompts.Inspect(p, 1), "Side view facing either left or right");
        Assert.AreEqual("Side view. Same 30-year-old person in the same clothes.", CardPrompts.SideFromFront(p));
        StringAssert.Contains(CardPrompts.SideFromFront(new() { Age = 16 }), "Age-appropriate");
        StringAssert.Contains(turn, "pointed ears clearly visible beyond the hair");
        StringAssert.Contains(CardPrompts.View(p, 2, "long red hair, elven ears"), "pointed ears clearly visible");
        Assert.IsFalse(CardPrompts.View(p, 1, "red hair, rounded ears").Contains("pointed ears"));
        Assert.IsFalse(CardPrompts.View(p, 2, null).Contains("pointed ears"));
    }

    [TestMethod]
    public void DressKeepsTheWholeCardAndRestrictsTheSampleToClothes()
    {
        var p = new CardProject { Age = 27 };
        var prompt = CardPrompts.Dress(p, "Синие туфли, платье не менять", CardStyleSource.Sample);
        StringAssert.Contains(prompt, "27-year-old");
        StringAssert.Contains(prompt, "front, side profile, back");
        StringAssert.Contains(prompt, "Синие туфли, платье не менять");
        StringAssert.Contains(prompt, "Image two is a sample of clothing or style only");
        StringAssert.Contains(prompt, "Release tension");
        Assert.IsFalse(CardPrompts.Dress(p, "Boots", CardStyleSource.None).Contains("Image two"));
        StringAssert.Contains(CardPrompts.Dress(p, "", CardStyleSource.Sample), "Apply the outfit");
        Assert.ThrowsExactly<ArgumentException>(() => CardPrompts.Dress(p, " ", CardStyleSource.None));
    }

    [TestMethod]
    public void WardrobeComparesPixelsWithoutLoadingAnAdvisorOrOpeningTheStyleExample()
    {
        var temp = Directory.CreateTempSubdirectory("cards-direct-");
        try
        {
            var a = Path.Combine(temp.FullName, "a.png");
            var b = Path.Combine(temp.FullName, "b.png");
            using var bitmap = new SkiaSharp.SKBitmap(320, 180);
            bitmap.Erase(SkiaSharp.SKColors.DarkBlue);
            using (var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100)) File.WriteAllBytes(a, png.ToArray());
            bitmap.Erase(SkiaSharp.SKColors.Gold);
            using (var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100)) File.WriteAllBytes(b, png.ToArray());

            var sample = new CardDressReferences(a, "unused-sample.png", CardStyleSource.Sample);
            Assert.IsFalse(sample.IsDuplicate(b, CancellationToken.None));
            Assert.IsTrue(sample.IsDuplicate(a, CancellationToken.None));
            var selected = new CardDressReferences(a, b, CardStyleSource.SelectedLook);
            Assert.IsTrue(selected.IsDuplicate(b, CancellationToken.None));
        }
        finally { temp.Delete(true); }
    }

    [STATestMethod]
    public void DuplicateCheckUsesArchiveSizeAndKeepsLocalChanges()
    {
        var temp = Directory.CreateTempSubdirectory("cards-pixels-");
        try
        {
            var raw = Path.Combine(temp.FullName, "render.png");
            var basis = Path.Combine(temp.FullName, "archive.png");
            using var bitmap = new SkiaSharp.SKBitmap(2048, 1152);
            bitmap.Erase(SkiaSharp.SKColors.DarkBlue);
            using var canvas = new SkiaSharp.SKCanvas(bitmap);
            using var paint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Gold };
            canvas.DrawCircle(1000, 620, 150, paint);
            void WriteRender()
            {
                using var png = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(raw, png.ToArray());
            }
            WriteRender();
            File.WriteAllBytes(basis, CardImages.Wardrobe(raw, "Автор"));
            Assert.IsTrue(CardEngine.SameCardPixels(basis, raw, CancellationToken.None));
            canvas.DrawCircle(960, 310, 5, paint);
            WriteRender();
            Assert.IsFalse(CardEngine.SameCardPixels(basis, raw, CancellationToken.None));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    [DataRow("Одень на девушке шолковое нижнее бельё.")]
    [DataRow("Одеть на девушку шелковое нижнее белье заметное под всеми углами.")]
    [DataRow("Silk briefs")]
    public void WholeOutfitIncludesRearPanelOnlyWhereRelevant(string text)
    {
        var p = new CardProject { Age = 24 };
        var prompt = CardPrompts.Dress(p, text, CardStyleSource.SelectedLook);
        StringAssert.Contains(prompt, text);
        StringAssert.Contains(prompt, "full fabric back panel");
        StringAssert.Contains(prompt, "proportions from image one only");
        Assert.IsFalse(CardPrompts.Dress(p, "Добавь дракону крылья", CardStyleSource.None).Contains("briefs"));
        Assert.ThrowsExactly<ArgumentException>(() => CardPrompts.Dress(p, "", CardStyleSource.SelectedLook));
    }

    [TestMethod]
    public void MiddleViewNeedsMoreThanATurnedHead()
    {
        const string turn = """{"torsoSide":true,"hipsSide":true,"feetFront":false}""";
        Assert.IsTrue(CardEngine.BodyTurnMatches(turn));
        Assert.IsFalse(CardEngine.BodyTurnMatches(turn.Replace("true", "false")));
        Assert.IsFalse(CardEngine.BodyTurnMatches(turn.Replace("false", "true")));
        Assert.IsFalse(CardEngine.BodyTurnMatches(turn.Replace("hipsSide\":true", "hipsSide\":false")));
        Assert.ThrowsExactly<BackgroundOperationFailedException>(() => CardEngine.BodyTurnMatches("{}"));
    }

    [TestMethod]
    public void VisionCannotSilentlySkipMissingOrFailedChecks()
    {
        const string valid = """{"pose":true,"frame":true,"clothes":true,"backdrop":true,"traits":"red curls","sourcePose":"standing"}""";
        var ok = CardEngine.ParseInspection(valid);
        Assert.IsTrue(ok.Matches);
        Assert.AreEqual("red curls", ok.Description);
        Assert.AreEqual("standing", ok.SourcePose);
        Assert.AreEqual(ok, JsonSerializer.Deserialize<CardInspection>(JsonSerializer.Serialize(ok)));
        foreach (var check in new[] { "pose", "frame", "clothes", "backdrop" })
        {
            var failed = CardEngine.ParseInspection(valid.Replace($"\"{check}\":true", $"\"{check}\":false"));
            Assert.IsFalse(failed.Matches);
            StringAssert.StartsWith(failed.Reason, "Cards.Inspection");
            Assert.ThrowsExactly<BackgroundOperationFailedException>(() => CardEngine.ParseInspection(valid.Replace(check, "absent")));
        }
        Assert.ThrowsExactly<BackgroundOperationFailedException>(() => CardEngine.ParseInspection("not JSON"));
        Assert.ThrowsExactly<BackgroundOperationFailedException>(() => CardEngine.ParseInspection(valid.Replace("true", "\"true\"")));
    }

    [TestMethod]
    public void AdvisorSeparatesSuggestionsSubmissionsAndSelectionsThroughCompression()
    {
        var p = new CardProject
        {
            Age = 26, SelectedId = "look", Looks = [new("look", "Blue dress", DateTimeOffset.UtcNow)],
            Summary = "Original idea",
            Messages = [new("a", "advisor", "Red"), new("b", "sent", "Blue", "look", "Actual blue dress"),
                new("c", "selected", "Picked", "look"), new("d", "user", "Why this colour?")]
        };
        var history = CardEngine.History(p);
        Assert.AreEqual("Advisor suggestion", history[1].Role);
        Assert.AreEqual("Sent to Realism Engine", history[2].Role);
        StringAssert.Contains(history[2].Text, "Actual blue dress");
        Assert.AreEqual("Selected look", history[3].Role);
        var compressed = CardEngine.History(p, new HashSet<string> { CardEngine.SummaryId, "a" }, "Corrected idea");
        Assert.AreEqual("Corrected idea", compressed[0].Text);
        Assert.AreEqual("b", compressed[1].Id);
        p.Hidden.Add("a");
        var messages = JsonSerializer.Serialize(CardEngine.AdvisorMessages(p, "Why this colour?", ["card", "shoes"]));
        Assert.IsFalse(messages.Contains("Red"));
        StringAssert.Contains(messages, "26-year-old");
        StringAssert.Contains(messages, "Blue dress");
        StringAssert.Contains(messages, "Actual blue dress");
        Assert.AreEqual(2, messages.Split("Why this colour?").Length);
        Assert.AreEqual(4, p.Messages.Count);
    }

    [TestMethod]
    public void ACheckpointCannotBeUsedForDifferentImagesOrSettings()
    {
        var request = new ImageGenerationRequest(Guid.NewGuid().ToString("N"), "ideogram46-realism", "test",
            2048, 1152, [943], "root", "run") { ReferenceImages = ["card.png", "sample.png"] };
        Assert.IsTrue(CardEngine.SameDraw(request, request with { ReferenceImages = [.. request.ReferenceImages] }));
        Assert.IsFalse(CardEngine.SameDraw(request, request with { ReferenceImages = ["sample.png", "card.png"] }));
        Assert.IsFalse(CardEngine.SameDraw(request, request with { Seeds = [944] }));
        Assert.IsFalse(CardEngine.SameDraw(request, request with { Prompt = "Modified" }));
        Assert.IsFalse(CardEngine.SameDraw(request, request with { SessionDirectory = "other" }));
    }

    [TestMethod]
    [DataRow(1920, 1080)]
    [DataRow(2048, 1152)]
    public void RegenerationCanExtractTheFrontViewWithoutLosingPixels(int width, int height)
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null,
                new byte[width * height], width)));
            using (var stream = File.Create(path)) png.Save(stream);
            var views = CardEngine.SplitViews(path, CancellationToken.None);
            Assert.AreEqual(3, views.Length);
            var sum = 0;
            foreach (var url in views)
            {
                using var input = new MemoryStream(Convert.FromBase64String(url.Split(',')[1]));
                var frame = BitmapFrame.Create(input);
                Assert.AreEqual(height, frame.PixelHeight);
                Assert.IsTrue(Math.Abs(width / 3d - frame.PixelWidth) < 1);
                sum += frame.PixelWidth;
            }
            Assert.AreEqual(width, sum);
        }
        finally { File.Delete(path); }
    }
}
