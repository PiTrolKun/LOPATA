using System.IO.Compression;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.CharacterCards;
using SkiaSharp;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class CharacterCardStoreTests
{
    private string _root = null!;
    private CardStore _store = null!;

    [TestInitialize]
    public void Initialize()
    {
        _root = Directory.CreateTempSubdirectory("lopata-cards-").FullName;
        _store = new(Path.Combine(_root, "Папка проектов"));
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, true);

    private static CardProject NewCharacter() => new() { Name = "Вера Соколова", Age = 24, Beige = true };
    private static CardLook Look(string id) => new(id, "Образ " + id, DateTimeOffset.UtcNow);

    private string Sample(string name, SKColor color, int width = 32, int height = 54)
    {
        var path = Path.Combine(_root, name + ".png");
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    [STATestMethod]
    public void GenderSurvivesSavingAndReplayingTheBaseOperation()
    {
        var p = new CardProject { Name = "Пивун", Age = 35, Gender = CardGender.Male, Beige = true };
        var baseline = Look("base");
        var png = Base();
        _store.Add(p, baseline, png);
        var replay = new CardProject { Id = p.Id, Name = p.Name, Age = 35, Beige = true };
        _store.Add(replay, baseline, png);
        Assert.AreEqual(CardGender.Male, replay.Gender);
        Assert.AreEqual(CardGender.Male, _store.Load(p.Id).Gender);
        Assert.AreEqual(CardGender.Unspecified, JsonSerializer.Deserialize<CardProject>("{}")!.Gender);
    }

    private byte[] Base()
    {
        var input = Sample("ракурс", SKColors.LightGray);
        return CardImages.Assemble([input, input, input], "Автор", generated: false);
    }

    [STATestMethod]
    public void ThreeColumnsKeepOrderProportionsAndTaggedOutputWithoutCopyingPrivatePrompts()
    {
        var left = Sample("перед", SKColors.Red);
        var middle = Sample("полуповорот", SKColors.Green, 16, 54);
        var right = Sample("спина", SKColors.Blue);
        PngMetadataWriter.Write(right, new Dictionary<string, string>
        {
            ["LOPATA"] = JsonSerializer.Serialize(new { ModelId = "ideogram46-realism", ModelRevision = "tested-revision", Prompt = _root })
        });
        var inspected = new OutputModelUse("advisor", "Gemma", "inspected-revision", "inspection");
        var png = CardImages.Assemble([left, middle, right], "Юлия", true, inspected);
        using var bitmap = SKBitmap.Decode(png);
        Assert.AreEqual(1920, bitmap.Width);
        Assert.AreEqual(1080, bitmap.Height);
        Assert.AreEqual(SKColors.Red, bitmap.GetPixel(300, 540));
        Assert.AreEqual(SKColors.Green, bitmap.GetPixel(950, 540));
        Assert.AreEqual(SKColors.Blue, bitmap.GetPixel(1281, 540));
        Assert.AreEqual(new SKColor(144, 144, 144), bitmap.GetPixel(760, 540));
        var preview = CardImages.Preview(png, 320);
        Assert.IsTrue(preview.IsFrozen);
        Assert.AreEqual(320, preview.PixelWidth);
        Assert.AreEqual(180, preview.PixelHeight);
        Assert.IsTrue(CardImages.Preview(left).IsFrozen);

        var output = Path.Combine(_root, "Результат.png");
        File.WriteAllBytes(output, png);
        var fields = PngTextMetadata.Read(output);
        Assert.AreEqual("LOPATA", fields["Software"]);
        Assert.IsFalse(fields["LOPATA"].Contains("Prompt", StringComparison.Ordinal));
        var facts = JsonSerializer.Deserialize<OutputProvenance>(fields["LOPATA"])!;
        Assert.AreEqual("Юлия", facts.Author);
        Assert.AreEqual("character-cards/base", facts.Scenario);
        Assert.IsNotNull(facts.CreatedUtc);
        Assert.IsTrue(facts.Models.Contains(inspected));
        Assert.AreEqual("tested-revision", facts.Models.Single(m => m.Id == "ideogram46-realism").Revision);
        Assert.Throws<InvalidDataException>(() => CardImages.Assemble([left, middle], null, true));
    }

    [TestMethod]
    public void SelectionHistoryAndAdvisorStateSurviveMissingOrReplacedLooseCopies()
    {
        var project = NewCharacter();
        var original = Base();
        _store.Add(project, Look("base"), original);
        var dressed = CardImages.Wardrobe(Sample("образ", SKColors.RoyalBlue, 2048, 1152), "Автор");
        project.Messages.Add(new("ask", "user", "Подберите платье"));
        project.Messages.Add(new("draw", "draw", "Синее", "blue", "Navy dress"));
        _store.Add(project, Look("blue"), dressed);
        Assert.AreEqual("blue", project.SelectedId);
        var folder = Directory.GetDirectories(_store.Root).Single();
        var copies = Directory.GetFiles(folder, "*.png").Order().ToArray();
        Assert.HasCount(2, copies);
        CollectionAssert.AreEqual(original, File.ReadAllBytes(copies[0]));
        CollectionAssert.AreEqual(dressed, File.ReadAllBytes(copies[1]));
        File.Delete(copies[0]);
        File.WriteAllText(copies[1], "Пользователь заменил копию");

        project.SelectedId = "base";
        project.Summary = "Предложение одобрено";
        project.Draft = "Сделай ещё один";
        project.SampleName = "образец.png";
        project.Hidden.Add("ask");
        project.AdvisorMeter = new(450, 4096);
        _store.Save(project);

        var library = new CardStore(_store.Root);
        var loaded = library.List().Single();
        Assert.AreEqual(project.Id, loaded.Id);
        Assert.AreEqual(24, loaded.Age);
        Assert.IsTrue(loaded.Beige);
        Assert.AreEqual("base", loaded.SelectedId);
        Assert.AreEqual(project.Draft, loaded.Draft);
        Assert.AreEqual(project.SampleName, loaded.SampleName);
        Assert.AreEqual(project.AdvisorMeter, loaded.AdvisorMeter);
        Assert.AreEqual(project.Summary, loaded.Summary);
        Assert.IsTrue(loaded.Hidden.Contains("ask"));
        CollectionAssert.AreEqual(project.Messages, loaded.Messages);
        CollectionAssert.AreEqual(project.Looks, loaded.Looks);
        CollectionAssert.AreEqual(original, library.Read(project.Id, "base"));
        CollectionAssert.AreEqual(dressed, library.Read(project.Id, "blue"));
        Assert.IsFalse(File.Exists(copies[0]));
        Assert.AreEqual("Пользователь заменил копию", File.ReadAllText(copies[1]));
        using var archive = ZipFile.OpenRead(Directory.GetFiles(folder, "*" + CardStore.Extension).Single());
        Assert.HasCount(3, archive.Entries);
        using var manifest = archive.GetEntry("project.json")!.Open();
        using var document = JsonDocument.Parse(manifest);
        Assert.AreEqual("LOPATA", document.RootElement.GetProperty("Provenance").GetProperty("Program").GetString());
    }

    [TestMethod]
    public void RemoveOnlyArchivedVariantAndKeepExportsAndUnrelatedHistory()
    {
        var p = NewCharacter();
        var card = Base();
        _store.Add(p, Look("base"), card);
        p.Messages.Add(new("note", "user", "Мой замысел"));
        p.Messages.Add(new("choice", "selected", "Выбран синий", "blue"));
        p.Hidden.Add("choice");
        _store.Add(p, Look("blue"), card);
        _store.Add(p, Look("last"), card);
        var folder = Directory.GetDirectories(_store.Root).Single();
        var files = Directory.GetFiles(folder, "*.png").Order().ToArray();
        File.WriteAllText(files[1], "Пользовательская копия");
        var before = files.ToDictionary(path => path, File.ReadAllBytes);
        Assert.ThrowsExactly<InvalidDataException>(() => _store.RemoveLook(p, "base"));
        Assert.ThrowsExactly<InvalidDataException>(() => _store.RemoveLook(p, "missing"));
        var updated = _store.RemoveLook(p, "blue");
        Assert.AreEqual("last", updated.SelectedId);
        Assert.AreEqual("note", updated.Messages.Single().Id);
        Assert.IsEmpty(updated.Hidden);
        Assert.ThrowsExactly<InvalidOperationException>(() => _store.RemoveLook(p, "last"));
        Assert.ThrowsExactly<InvalidDataException>(() => _store.Read(p.Id, "blue"));
        using (var zip = ZipFile.OpenRead(Directory.GetFiles(folder, "*" + CardStore.Extension).Single()))
        {
            Assert.HasCount(3, zip.Entries);
            Assert.IsFalse(zip.Entries.Any(e => e.FullName.Contains("blue")));
        }
        updated = _store.RemoveLook(updated, "last");
        Assert.AreEqual("base", _store.Load(p.Id).SelectedId);
        CollectionAssert.AreEqual(card, _store.Read(p.Id, "base"));
        Assert.HasCount(3, Directory.GetFiles(folder, "*.png"));
        _store.Add(updated, Look("new") with { Title = Look("blue").Title }, card);
        Assert.HasCount(4, Directory.GetFiles(folder, "*.png"));
        foreach (var (path, data) in before) CollectionAssert.AreEqual(data, File.ReadAllBytes(path));
    }

    [TestMethod]
    public void ArtistAlwaysGetsBaseThenSelectedOrOneImportedSample()
    {
        using var storage = ManagedWorkStorage.Use(new(_root, () => new()));
        var p = NewCharacter();
        var card = Base();
        _store.Add(p, Look("base"), card);
        CardWork Request(string? sample = null) => new(CardAction.Dress, _store.Root, p.Id,
            p.Name, p.Age, p.Beige, new CardSource?[3], LookId: p.SelectedId, Sample: sample);
        var single = Request().DressReferences(_store, p);
        Assert.AreEqual(CardStyleSource.None, single.Source);
        CollectionAssert.AreEqual(card, File.ReadAllBytes(single.Images.Single()));
        var blue = CardImages.Wardrobe(Sample("образ", SKColors.RoyalBlue, 2048, 1152), "Автор");
        _store.Add(p, Look("blue"), blue);
        _store.Add(p, Look("last"), card);
        p.SelectedId = "blue";
        _store.Save(p);
        var job = Request();
        var pair = job.DressReferences(_store, job.Project(_store));
        Assert.AreEqual(CardStyleSource.SelectedLook, pair.Source);
        Assert.HasCount(2, pair.Images);
        CollectionAssert.AreEqual(card, File.ReadAllBytes(pair.Images[0]));
        CollectionAssert.AreEqual(blue, File.ReadAllBytes(pair.Images[1]));
        var sample = Sample("пример", SKColors.Red);
        var imported = Request(sample).DressReferences(_store, p);
        Assert.AreEqual(CardStyleSource.Sample, imported.Source);
        Assert.HasCount(2, imported.Images);
        CollectionAssert.AreEqual(card, File.ReadAllBytes(imported.Images[0]));
        Assert.AreEqual(sample, imported.Images[1]);
        Assert.ThrowsExactly<InvalidDataException>(() => (job with { Age = 17 }).Project(_store));
    }

    [TestMethod]
    public void ReplayIsIdempotentAndStaleOrFailedSavesDoNotRemoveLooks()
    {
        var project = NewCharacter();
        var card = Base();
        _store.Add(project, Look("base"), card);
        var stale = _store.Load(project.Id);
        var look = Look("next");
        _store.Add(project, look, card);
        _store.Add(project, look, card);
        Assert.HasCount(2, project.Looks);
        Assert.Throws<InvalidOperationException>(() => _store.Save(stale));
        Assert.Throws<InvalidDataException>(() => _store.Add(project, Look("bad"), [1, 2, 3]));
        Assert.AreEqual("next", project.SelectedId);
        Assert.AreEqual(2L, project.Revision);
        _store.Add(stale, look, card);
        Assert.AreEqual(project.Revision, stale.Revision);
        Assert.HasCount(2, _store.Load(project.Id).Looks);
        Assert.HasCount(2, Directory.GetFiles(_store.Root, "*.png", SearchOption.AllDirectories));
        Assert.IsEmpty(Directory.GetFiles(_store.Root, "*.tmp", SearchOption.AllDirectories));
    }

    [TestMethod]
    public void ProjectAndLookPathsAreContainedAndEachCharacterHasOwnArchive()
    {
        var first = NewCharacter();
        var second = NewCharacter();
        var card = Base();
        first.Name = second.Name = @"../..\/CON. /Имя ?";
        var look = new CardLook("first", @"..\проба", DateTimeOffset.UtcNow);
        _store.Add(first, look, card);
        _store.Add(second, look, card);
        Assert.HasCount(2, Directory.GetDirectories(_store.Root));
        Assert.HasCount(2, _store.List());
        Assert.AreEqual(second.Name, _store.Load(second.Id).Name);
        Assert.Throws<InvalidDataException>(() => _store.Load("../external"));
        Assert.Throws<InvalidDataException>(() => _store.Add(first, Look("../external"), card));
        Assert.Throws<InvalidDataException>(() => _store.Read(first.Id, "../external"));
        Assert.IsFalse(File.Exists(Path.Combine(_store.Root, "проба.png")));
    }

    [TestMethod]
    public void BrokenArchiveIsNotRecreatedFromCopiesAndCannotHideOtherProjects()
    {
        var first = NewCharacter();
        var second = NewCharacter();
        var card = Base();
        _store.Add(first, Look("base"), card);
        var path = Directory.GetFiles(_store.Root, "*" + CardStore.Extension, SearchOption.AllDirectories).Single();
        _store.Add(second, Look("base"), card);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            var entry = archive.GetEntry("looks/base.png")!;
            using var stream = entry.Open();
            stream.WriteByte(0);
        }
        Assert.Throws<InvalidDataException>(() => _store.Read(first.Id, "base"));
        Assert.Throws<InvalidDataException>(() => _store.Save(first));
        File.WriteAllText(path, "corrupt");
        Assert.AreEqual(second.Id, _store.List().Single().Id);
        Assert.Throws<InvalidDataException>(() => _store.Load(first.Id));
        CollectionAssert.AreEqual(card, _store.Read(second.Id, "base"));
    }
}
