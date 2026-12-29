using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class LightProMaterialsUiTests
{
    [STATestMethod]
    public void WizardPagesRetainBindingsAndOnlyOfferNewPartsBeforePortraitImport()
    {
        foreach (var language in new[] { "ru", "en" })
        {
            using var files = new VideoPreparationTests.TestFiles();
            var local = new LocalizationService();
            local.Load(language);
            var project = SongClipProject.CreateDraft();
            project.LightPro = new();
            var mat = project.LightPro.Materials;
            var control = new SongClipControl(local.T, new SongClipStore(files.File("projects")));
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(SongClipControl);
            type.GetField("_project", flags)!.SetValue(control, project);
            UIElement Page(int step)
            {
                project.LightPro.Step = step;
                var page = (UIElement)type.GetMethod("LightMaterialPage", flags)!.Invoke(control, [step])!;
                foreach (var width in new[] { 1170d, 1580d })
                {
                    page.Measure(new(width, 630));
                    page.Arrange(new Rect(0, 0, width, 630));
                }
                return page;
            }
            static Button[] Buttons(UIElement page, string key) => ScenarioNavigationTests.LogicalDescendants(page)
                .OfType<Button>().Where(b => AutomationProperties.GetAutomationId(b) == "SongClip.LightPro.Materials." + key).ToArray();
            Assert.HasCount(1, Buttons(Page(1), "Local"));
            project.Song = "attachments/song.wav";
            project.Name = "Test title";
            project.Lyrics = "Alpha\nBeta";
            project.Timings = "[00:01.00]Alpha\n[00:04.25]Beta";
            mat.Duration = 12;
            var detail = Buttons(Page(1), "Detail").Single();
            Assert.IsFalse(detail.IsEnabled);
            Assert.AreEqual(local.T("SongClip.Light.Materials.DetailWhy"), detail.ToolTip?.ToString());
            var voices = Page(2);
            foreach (var id in new[] { "Add.Female", "Add.Male" })
                Buttons(voices, id).Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CollectionAssert.AreEqual(new[] { "Ж1", "М1" }, mat.Parts.Select(x => x.Id).ToArray());
            Buttons(Page(3), "AddPerson").Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var card = mat.Cards.Single();
            card.Name = "A";
            mat.Bind(card, ["Ж1"]);
            var import = Page(3);
            Assert.IsEmpty(Buttons(import, "Add.Female"));
            Assert.IsEmpty(Buttons(import, "Add.Male"));
            Assert.HasCount(1, Buttons(import, "BackToVoices"));
            var next = type.GetMethod("AdvanceMaterials", flags)!;
            Assert.IsFalse((bool)next.Invoke(control, [3])!);
            Assert.IsTrue((bool)next.Invoke(control, [3])!);
            var list = Page(4);
            foreach (var id in new[] { "Increase.location", "Increase.costume" })
                Buttons(list, id).Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsFalse((bool)next.Invoke(control, [4])!);
            foreach (var item in mat.Cards.Skip(1))
            {
                Assert.HasCount(1, Buttons(Page(4), "AttachTime"));
                item.Name = item.Category;
                Assert.AreEqual(item == mat.Cards.Last(), (bool)next.Invoke(control, [4])!);
            }
            Assert.HasCount(1, Buttons(Page(5), "AddMaterial"));
            CollectionAssert.AreEqual(new[] { "Ж1" }, card.Parts);
        }
    }
}
