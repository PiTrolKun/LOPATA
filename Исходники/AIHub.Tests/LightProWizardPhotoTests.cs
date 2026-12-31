using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

public sealed partial class LightProWizardTests
{
    private static async Task ImportDetailSongAsync(string song, SongClipStore store, SongClipProject project)
    {
        // The real wizard reaches this page only after a song has been imported.
        using (var stream = new BinaryWriter(File.Create(song)))
        {
            MusicPcm16.WriteHeader(stream, 48000, 192000);
            stream.Write(new byte[192000]);
        }
        project.Song = await store.ImportAsync(project.Id, song, CancellationToken.None);
    }

    [STATestMethod(UseSTASynchronizationContext = true)]
    [DataRow("ru", 7, false)]
    [DataRow("ru", 10, true)]
    [DataRow("en", 7, true)]
    [DataRow("en", 10, false)]
    public async Task AnsweringOnEitherPageRetainsOnlyTheChosenVersionAcrossReopening(
        string locale, int step, bool delegateChoice)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var labels = new LocalizationService();
        labels.Load(locale);
        var view = new SongClipControl(labels.T, store);
        Theme(view, true);
        view.OpenLightPro();
        var project = (SongClipProject)typeof(SongClipControl).GetField("_project", Flags)!.GetValue(view)!;
        await ImportDetailSongAsync(files.File("audio.wav"), store, project);
        var draft = project.LightPro!;
        var owner = new LightCard { Name = "Alex" };
        draft.Materials.Cards.Add(owner);
        draft.Step = step;
        var item = new LightInquiry("layer", owner.Id, "", "Shirt", "opens coat",
            "What is under the coat?", "A white shirt with a green collar.");
        var next = new LightInquiry("prop", "", "", "Package", "opens package",
            "What is in it?", "A wristwatch.");
        draft.DetailCheck = new(step, "check", [item, next]);
        typeof(SongClipControl).GetMethod("LightRefresh", Flags)!.Invoke(view, null);
        var size = new Size(1170, 634);
        view.Measure(size);
        view.Arrange(new Rect(size));
        view.UpdateLayout();
        const string answer = "A plain cream shirt, fitted at the cuffs.";
        Find<TextBox>(view, "SongClip.LightPro.DetailAnswer").Text = answer;
        Assert.AreEqual(answer, item.Input);
        var action = delegateChoice ? "DelegateDetail" : "Next";
        Find<Button>(view, "SongClip.LightPro." + action).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.AreSame(next, draft.Inquiry);
        var reopened = store.Load(project.Id).LightPro!;
        var layer = reopened.Materials.Cards.Single().Wardrobe.Single();
        Assert.AreEqual("", layer.File);
        Assert.IsNotNull(layer.Accepted);
        Assert.AreEqual(delegateChoice, layer.Accepted.Delegated);
        Assert.AreEqual(delegateChoice ? item.Advice : answer, layer.Accepted.Answer);
        Assert.AreEqual(owner.Id, layer.Accepted.CardId);
        Assert.AreEqual(step, reopened.Step);
        Assert.AreEqual(next.Question, reopened.Inquiry!.Question);
        Assert.IsFalse(reopened.Automatic);
    }

    [STATestMethod(UseSTASynchronizationContext = true)]
    public async Task AnsweringWithAPhotoKeepsTheOriginalCastAndRestoresTheSeparateLayer()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var labels = new LocalizationService();
        labels.Load("ru");
        var view = new SongClipControl(labels.T, store);
        Theme(view, true);
        view.OpenLightPro();
        var project = (SongClipProject)typeof(SongClipControl).GetField("_project", Flags)!.GetValue(view)!;
        var draft = project.LightPro!;
        async Task<string> ImportChip(string name, byte blue)
        {
            string path = files.File(name + ".png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32,
                null, new byte[] { blue, 91, 28, 255 }, 4)));
            using (var stream = File.Create(path)) encoder.Save(stream);
            return await store.ImportAsync(project.Id, path, CancellationToken.None);
        }
        await ImportDetailSongAsync(files.File("audio.wav"), store, project);
        var original = await ImportChip("человек", 100);
        var other = await ImportChip("место", 210);
        var photo = await ImportChip("свитер", 177);
        var owner = new LightCard { Name = "Алекс", Files = [original] };
        draft.Materials.Cards.Add(owner);
        draft.Materials.Cards.Add(new LightCard { Name = "Дом", Category = "location", Files = [other] });
        draft.Step = 7;
        var choice = new LightInquiry("layer", owner.Id, "", "Свитер", "снимает пальто",
            "Что будет видно под пальто?", "Серый свитер.") { Photo = photo };
        var pending = new LightInquiry("prop", "", "", "Коробка", "открывает коробку",
            "Что внутри коробки?", "Часы.");
        draft.DetailCheck = new(7, "check", [choice, pending]);
        void Draw()
        {
            typeof(SongClipControl).GetMethod("LightRefresh", Flags)!.Invoke(view, null);
            var size = new Size(1170, 634);
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();
        }
        Draw();
        Assert.IsTrue(Find<Button>(view, "SongClip.LightPro.DropDetailPhoto").IsEnabled);
        var answer = typeof(SongClipControl).GetMethod("LightAnswerDetailAsync", Flags)!;
        await (Task)answer.Invoke(view, [choice, false])!;
        Assert.AreSame(pending, draft.Inquiry);
        var restored = store.Load(project.Id);
        var cast = SongClipReferences.For(restored);
        CollectionAssert.AreEqual(new[] { original, other, photo }, cast.Select(r => r.File).ToArray());
        var layer = restored.LightPro!.Materials.Cards[0].Wardrobe.Single();
        Assert.AreEqual(photo, layer.File);
        Assert.IsTrue(File.Exists(store.Resolve(restored.Id, layer.File)));
        Assert.AreEqual("appearance", cast.Last().Direction!.Category);
        Assert.AreEqual(layer.Id, cast.Last().Direction!.EntityId);
        Assert.IsNotNull(layer.Accepted);
        Assert.IsFalse(layer.Accepted.Delegated);
        Assert.AreEqual("", layer.Accepted.Answer);
        Assert.AreEqual("Коробка", restored.LightPro.Inquiry!.Item);
        typeof(SongClipControl).GetField("_project", Flags)!.SetValue(view, restored);
        restored.LightPro.Step = 8;
        Draw();
        var photos = (UIElement)typeof(SongClipControl).GetMethod("LightDetailPhotos", Flags)!.Invoke(view, null)!;
        var thumbnail = ScenarioNavigationTests.LogicalDescendants(photos).OfType<Image>().Single();
        var bitmap = new FormatConvertedBitmap((BitmapSource)thumbnail.Source, PixelFormats.Bgra32, null, 0);
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
        Assert.AreEqual((byte)177, pixel[0]);
    }
}
