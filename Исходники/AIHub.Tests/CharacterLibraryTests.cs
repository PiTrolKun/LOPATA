using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Controls.Characters;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.Characters;
using AIHub.Services.Shorts;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using AIHub.Services.VisualScenario;
using SkiaSharp;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class CharacterLibraryTests
{
    [TestMethod]
    public async Task CardRequiresPrimaryAndStoresTiffAsPngWithEditableTemplate()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var root = files.File("library");
        var library = new CharacterLibrary(root);
        var performer = Performer();
        Assert.Throws<InvalidDataException>(() => library.Save(new(performer.Id, performer, null!, [])));
        var tiff = files.File("original.tiff");
        await ScenarioNavigationTests.Sta(() =>
        {
            var pixels = new byte[24 * 16 * 3];
            var bitmap = BitmapSource.Create(24, 16, 96, 96, PixelFormats.Rgb24, null, pixels, 24 * 3);
            var encoder = new TiffBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(tiff);
            encoder.Save(stream);
        });
        var localize = Russian();
        var original = localize("Characters.DefaultTemplate");
        library.SaveTemplate("Портрет {name}");
        var description = library.ReadTemplate(original).Replace(CharacterLibrary.NameToken, performer.Name, StringComparison.Ordinal);
        var image = await library.ImportAsync(tiff, CancellationToken.None);
        library.Save(new(performer.Id, performer, image with { Description = description }, []));
        File.Delete(tiff);
        var reopened = new CharacterLibrary(root);
        var card = reopened.List().Single();
        Assert.AreEqual("Портрет Эльфиера", card.Main.Description);
        Assert.HasCount(0, card.Additional);
        using var png = SKCodec.Create(reopened.ImagePath(card.Main));
        Assert.AreEqual(SKEncodedImageFormat.Png, png.EncodedFormat);
        Assert.AreEqual((24, 16), (png.Info.Width, png.Info.Height));
        reopened.SaveTemplate(null);
        Assert.AreEqual(original, reopened.ReadTemplate(original));
    }

    [TestMethod]
    public void MusicRefreshPreservesAssignmentsIncludingAfterRename()
    {
        var performer = Performer();
        var card = new CharacterCard(performer.Id, performer, null!, []);
        var preferences = new MusicPreferences();
        CharacterSelection.ApplyPerformer(preferences, card);
        preferences.Performers[0] = preferences.Performers[0] with { Name = "Имя проекта", Voice = "male", Notes = "Изменено" };
        var previous = preferences.Performers.ToArray();
        CharacterSelection.ApplyPerformer(preferences, card);
        Assert.HasCount(1, preferences.Performers);
        var current = preferences.Performers.Single();
        Assert.AreEqual(performer.Id, current.Id);
        Assert.AreEqual(performer.Voice, current.Voice);
        Assert.AreEqual(performer.Range, current.Range);
        Assert.AreEqual(performer.Language, current.Language);
        Assert.AreEqual(performer.Notes, current.Notes);
        CollectionAssert.AreEqual(performer.Timbres.ToArray(), current.Timbres.ToArray());
        CollectionAssert.AreEqual(performer.Delivery.ToArray(), current.Delivery.ToArray());
        Assert.AreEqual("[Эльфиера (Lopata)]", MusicTextEdits.PerformerMarker("Эльфиера (Lopata)", "[]"));
        var draft = "[Verse]\r\n [Имя проекта] \r\nСтрока (Имя проекта)\n(Имя проекта)\r{Имя проекта}";
        Assert.AreEqual("[Verse]\r\n [Эльфиера] \r\nСтрока (Имя проекта)\n(Эльфиера)\r{Эльфиера}",
            MusicTextEdits.RenamePerformerMarkers(draft, previous, preferences.Performers));
    }

    [TestMethod]
    public async Task VideoProjectsKeepTheirCopiesAndRepeatImportAddsOnlyUnusedExtras()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var library = new CharacterLibrary(files.File("library"));
        var card = await MakeCard(library, files);
        var localize = Russian();
        var clips = new SongClipStore(files.File("clips"));
        var clip = new SongClipProject { Name = "Клип" };
        var initial = new CharacterSelection(card, [card.Main, card.Additional[0]]);
        clip.References = await CharacterProjectImports.SongClipAsync(clips, clip, initial, false, localize, default, library);
        clip.Reference = clip.References[0].File;
        clip.References = await CharacterProjectImports.SongClipAsync(clips, clip, new(card, [card.Main, .. card.Additional]), false, localize, default, library);
        clips.Save(clip);
        var shorts = new ShortsProjects(files.File("shorts"));
        var shortProject = shorts.New(new(FromSong: true));
        var firstShort = await CharacterProjectImports.ShortsAsync(shorts, shortProject, shortProject.Workspace, new(card, [card.Main]), localize, default, library);
        Assert.HasCount(1, firstShort);
        var draft = shortProject.Workspace with { References = firstShort };
        var shortImages = await CharacterProjectImports.ShortsAsync(shorts, shortProject, draft, initial, localize, default, library);
        shorts.SaveWorkspace(shortProject, draft with { References = shortImages });
        var storyboard = new VideoPreparationProject { Title = "Сценарий", IdeaText = "Референс персонажа" };
        VideoReferences.Ensure(storyboard).Choice = "import";
        var primary = await VideoReferenceFiles.ImportAsync(library.ImagePath(card.Main), files.File("media"));
        CharacterProjectImports.AttachVideoReference(storyboard, primary, initial, card.Main, localize);
        var archive = files.File("story.lopataAIVid");
        VideoPreparationArchive.Save(storyboard, archive);

        var visualStore = new VisualProjects(files.File("visual"));
        var visual = new VisualProject { Name = "Портрет", Persistent = true };
        visual.Images.AddRange(await visualStore.PrepareCharacterAsync(visual, initial, localize, default, library));
        visualStore.Save(visual);
        library.Remove(card.Id);
        foreach (var image in card.Additional.Prepend(card.Main)) File.Delete(library.ImagePath(image));
        File.Delete(primary.Path);

        var reopened = clips.Load(clip.Id);
        CollectionAssert.AreEqual(new[] { "Лицо", "Профиль", "Костюм" }, reopened.References!.Select(item => item.Description).ToArray());
        Assert.IsTrue(reopened.References!.All(item => File.Exists(clips.Resolve(clip.Id, item.File))));
        var reopenedShort = shorts.Load(shortProject.Id);
        CollectionAssert.AreEqual(new[] { "Лицо", "Профиль" }, reopenedShort.Workspace.Images.Select(item => item.Description).ToArray());
        Assert.IsTrue(reopenedShort.Workspace.Images.All(item => File.Exists(item.Path)));
        var restored = VideoPreparationArchive.Load(archive, files.File("recovery"));
        Assert.AreEqual("Лицо", restored.References!.Bindings.Single().Notes);
        Assert.AreEqual(card.Id, restored.References.Images.Single().CharacterId);
        Assert.IsTrue(File.Exists(VideoReferences.PathFor(restored, restored.References.Images.Single())));
        var restoredVisual = visualStore.Load(visual.Id);
        Assert.AreEqual("Профиль", restoredVisual.Images[1].CharacterDescription);
        Assert.IsTrue(restoredVisual.Images.All(item => File.Exists(visualStore.ImagePath(restoredVisual, item.Id))));
    }

    [TestMethod]
    public async Task CharacterWindowsRequireMainAndOfferUncheckedExtrasOnly()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var library = new CharacterLibrary(files.File("library"));
        var card = await MakeCard(library, files);
        await ScenarioNavigationTests.Sta(() =>
        {
            var localize = Russian();
            var editor = new CharacterLibraryWindow(localize, library);
            var add = Find<Button>(editor, "Characters.New");
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Find<TextBox>(editor, "Characters.Name").Text = "Новый персонаж";
            Assert.IsFalse(Find<Button>(editor, "Characters.Save").IsEnabled);
            var first = new CharacterPickerWindow(localize, library, _ => [], false);
            Assert.IsTrue(Find<Button>(first, "Characters.Apply").IsEnabled);
            Assert.IsFalse(Find<CheckBox>(first, "Characters.Include." + card.Additional[0].Id).IsChecked == true);
            var repeated = new CharacterPickerWindow(localize, library, _ => [card.Main.Id, card.Additional[0].Id], false);
            Assert.IsFalse(Find<Button>(repeated, "Characters.Apply").IsEnabled);
            Assert.HasCount(1, ScenarioNavigationTests.LogicalDescendants(repeated).OfType<CheckBox>().ToArray());
            Find<CheckBox>(repeated, "Characters.Include." + card.Additional[1].Id).IsChecked = true;
            Assert.IsTrue(Find<Button>(repeated, "Characters.Apply").IsEnabled);
        });
    }

    [TestMethod]
    public Task CharacterListsFollowBothApplicationPalettes() => ScenarioNavigationTests.Sta(() =>
    {
        using var files = new VideoPreparationTests.TestFiles();
        var library = new CharacterLibrary(files.File("library"));
        var localize = Russian();
        var editor = new CharacterLibraryWindow(localize, library);
        var picker = new CharacterPickerWindow(localize, library, _ => [], false);
        CheckPalette(editor, Find<ListBox>(editor, "Characters.List"));
        CheckPalette(picker, Find<ListBox>(picker, "Characters.PickList"));

        static void CheckPalette(Window window, ListBox list)
        {
            foreach (var (panel, text, line) in new[]
            {
                (Color.FromRgb(22, 30, 48), Colors.WhiteSmoke, Colors.SlateGray),
                (Color.FromRgb(236, 241, 252), Colors.Black, Colors.LightSlateGray)
            })
            {
                window.Resources["PanelBrush"] = new SolidColorBrush(panel);
                window.Resources["TextPrimaryBrush"] = new SolidColorBrush(text);
                window.Resources["LineBrush"] = new SolidColorBrush(line);
                Assert.AreEqual(panel, ((SolidColorBrush)list.Background).Color);
                Assert.AreEqual(text, ((SolidColorBrush)list.Foreground).Color);
                Assert.AreEqual(line, ((SolidColorBrush)list.BorderBrush).Color);
                Assert.IsNotNull(list.ItemContainerStyle);
            }
        }
    });

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject => ScenarioNavigationTests.LogicalDescendants(root)
        .OfType<T>().Single(item => AutomationProperties.GetAutomationId(item) == id);

    private static Func<string, string> Russian()
    {
        var locale = new LocalizationService();
        locale.Load("ru");
        return locale.T;
    }

    private static MusicPerformer Performer() => new(Guid.NewGuid().ToString("N"), "Эльфиера", "female", "soprano", "russian",
        ["warm"], ["soft"], "Живое пение");

    private static async Task<CharacterCard> MakeCard(CharacterLibrary library, VideoPreparationTests.TestFiles files)
    {
        var images = new List<CharacterImage>();
        foreach (var (color, description) in new[] { (SKColors.Blue, "Лицо"), (SKColors.Red, "Профиль"), (SKColors.Green, "Костюм") })
        {
            var path = files.File(description + ".png");
            using var bitmap = new SKBitmap(32, 24);
            bitmap.Erase(color);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using (var stream = File.Create(path)) data.SaveTo(stream);
            var image = await library.ImportAsync(path, CancellationToken.None);
            images.Add(image with { Description = description });
        }
        var performer = Performer();
        var card = new CharacterCard(performer.Id, performer, images[0], images.Skip(1).ToArray());
        library.Save(card);
        return card;
    }
}
