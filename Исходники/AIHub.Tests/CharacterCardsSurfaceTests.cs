using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Controls.CharacterCards;
using AIHub.Services;
using AIHub.Services.CharacterCards;
using SkiaSharp;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class CharacterCardsSurfaceTests
{
    private static CharacterCardsControl Create(string folder, string language, Action<string>? copy = null)
    {
        var localizer = new LocalizationService();
        localizer.Load(language);
        return new(localizer.T, () => throw new AssertFailedException("Unexpected model request"), () => null, folder)
        {
            LanguageCode = () => localizer.CurrentLanguageCode,
            CopyText = copy ?? (_ => throw new AssertFailedException("Unexpected clipboard request"))
        };
    }

    [TestMethod]
    [DataRow("ru", "ru-RU")]
    [DataRow("en", "en-US")]
    public Task ComposerChecksSpellingOnlyWhileLoaded(string language, string expected) =>
        ScenarioNavigationTests.Sta(() =>
        {
            var directory = Directory.CreateTempSubdirectory("cards-spell-");
            try
            {
                var page = Create(directory.FullName, language);
                var input = page._input;
                input.Text = "шолковое платье";
                try
                {
                    input.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    Assert.IsTrue(SpellCheck.GetIsEnabled(input));
                    Assert.AreEqual(expected, input.Language.GetSpecificCulture().Name);
                    Assert.IsNull(input.ContextMenu);
                    Assert.AreEqual("шолковое платье", input.Text);
                }
                finally { input.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent)); }
                Assert.IsFalse(SpellCheck.GetIsEnabled(input));
            }
            finally { directory.Delete(true); }
        });

    [TestMethod]
    [DataRow("ru", 1884, 805)]
    [DataRow("en", 1100, 620)]
    public Task EntryIsNextToSimpleGenerationAndDoesNotStartModels(string language, int width, int height) =>
        ScenarioNavigationTests.Sta(() =>
        {
            var id = ScenarioNavigationCatalog.CharacterCards;
            var siblings = ScenarioNavigationCatalog.Children(ScenarioNavigationCatalog.Get(id).ParentId)
                .Select(s => s.Id).ToList();
            var simple = siblings.IndexOf(ScenarioNavigationCatalog.ImageGeneration);
            Assert.IsGreaterThanOrEqualTo(0, simple);
            Assert.AreEqual(id, siblings[simple + 1]);
            Assert.AreEqual(id, ScenarioNavigationCatalog.GetTag("character_wardrobe").TargetId);
            var navigation = ScenarioNavigationTests.Create(language, 1, true);
            var workspace = Create(Path.GetTempPath(), language);
            navigation.OpenCards = () => workspace;
            navigation.OpenScenario(id);
            Assert.IsTrue(navigation.IsCharacterCards);
            Assert.AreSame(workspace, navigation.Content);
            navigation.Measure(new Size(width, height));
            navigation.Arrange(new Rect(0, 0, width, height));
            navigation.UpdateLayout();
            Assert.IsFalse(workspace.InWardrobe);
            Assert.IsFalse(workspace._create.IsEnabled);
            foreach (var frame in new[] { workspace._front, workspace._turn, workspace._back })
            {
                Assert.IsGreaterThan(30d, frame.ActualHeight);
                Assert.IsInstanceOfType<ImageBrush>(((Border)frame.Child).Background);
            }
            Assert.IsTrue(workspace._female.IsChecked);
            Assert.IsFalse(workspace._male.IsChecked);
            var outfit = workspace._beige;
            outfit.ApplyTemplate();
            var knob = (FrameworkElement)outfit.Template.FindName("Knob", outfit);
            Assert.IsNotNull(knob);
            var toggle = (System.Windows.Automation.Provider.IToggleProvider)
                new System.Windows.Automation.Peers.CheckBoxAutomationPeer(outfit);
            Assert.IsFalse(outfit.IsChecked);
            Assert.AreEqual(HorizontalAlignment.Left, knob.HorizontalAlignment);
            workspace._age.Text = "17";
            Assert.IsTrue(outfit.IsChecked);
            Assert.IsFalse(outfit.IsEnabled);
            Assert.AreEqual(HorizontalAlignment.Right, knob.HorizontalAlignment);
            workspace._age.Text = "18";
            Assert.IsFalse(outfit.IsChecked);
            Assert.IsTrue(outfit.IsEnabled);
            toggle.Toggle();
            Assert.IsTrue(outfit.IsChecked);
            workspace._age.Text = "12";
            Assert.IsTrue(outfit.IsChecked);
            Assert.IsFalse(outfit.IsEnabled);
            workspace._age.Text = "28";
            Assert.IsTrue(outfit.IsChecked);
            toggle.Toggle();
            Assert.IsFalse(outfit.IsChecked);
            Assert.AreEqual(HorizontalAlignment.Left, knob.HorizontalAlignment);
            workspace._male.IsChecked = true;
            Assert.IsFalse(workspace._female.IsChecked);
            Assert.AreEqual(language == "ru" ? "Телесные плавки" : "Skin-tone briefs", outfit.Content);
            Assert.IsTrue(outfit.IsChecked);
            Assert.IsTrue(workspace._creationTab.IsChecked);
            workspace._age.Text = "17";
            Assert.IsFalse(outfit.IsEnabled);
            Assert.AreEqual(language == "ru" ? "Семейные трусы" : "Boxer shorts", outfit.Content);
            var switched = new LocalizationService();
            switched.Load(language == "ru" ? "en" : "ru");
            workspace.RefreshLanguage(switched.T);
            Assert.AreEqual(switched.T("Cards.Boxers"), outfit.Content);
            Assert.AreEqual(switched.T("Cards.Start"), workspace._status.Text);
            workspace._age.Text = "35";
            Assert.IsTrue(outfit.IsChecked);
            Assert.IsTrue(outfit.IsEnabled);
            workspace._wardrobeTab.IsChecked = true;
            Assert.IsTrue(workspace.InWardrobe);
            Assert.IsFalse(workspace._send.IsEnabled);
            Assert.IsFalse(workspace._input.IsEnabled);
            Assert.IsTrue(navigation.GoBack());
            Assert.IsFalse(navigation.IsCharacterCards);
            Assert.AreNotSame(workspace, navigation.Content);
        });

    [TestMethod]
    public Task WardrobeRestoresFromArchiveWithNoExternalPngAndPersistsDraft() =>
        ScenarioNavigationTests.Sta(() =>
        {
            var directory = Directory.CreateTempSubdirectory("cards-surface-");
            try
            {
                var store = new CardStore(directory.FullName);
                var project = new CardProject { Name = "Пивун", Age = 35, Gender = CardGender.Male, Beige = true };
                using var bitmap = new SKBitmap(32, 54);
                bitmap.Erase(SKColors.Gray);
                using var image = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                var file = Path.Combine(directory.FullName, "view.png");
                File.WriteAllBytes(file, image.ToArray());
                var png = CardImages.Assemble([file, file, file], "Test", false);
                store.Add(project, new("base", "Базовый образ", DateTimeOffset.UtcNow), png);
                const string answer = "Синий лён.\nПодойдёт и шёлк.";
                project.Messages.Add(new("answer", "advisor", answer));
                project.Messages.Add(new("suit", "sent", "Создать костюм", "suit", "Internal instructions"));
                store.Add(project, new("suit", "Костюм", DateTimeOffset.UtcNow), png);
                foreach (var copy in directory.GetFiles("*.png", SearchOption.AllDirectories)) copy.Delete();
                var workspace = Create(directory.FullName, "ru");
                Assert.IsTrue(workspace.ShowResult(project.Id));
                Assert.IsTrue(workspace.InWardrobe);
                Assert.AreEqual(project.Name, workspace._name.Text);
                Assert.AreEqual(2, workspace._looks.Children.Count);
                Assert.IsFalse(workspace._create.IsEnabled);
                Assert.IsTrue(workspace._regenerate.IsEnabled);
                Assert.IsTrue(workspace._attach.IsEnabled);
                workspace._input.Text = "Костюм из льна";
                Assert.IsTrue(workspace._send.IsEnabled);
                Assert.IsTrue(workspace.CanLeave());
                string? copied = null;
                var restored = Create(directory.FullName, "ru", value => copied = value);
                Assert.IsTrue(restored.ShowResult(project.Id));
                Assert.IsTrue(restored._male.IsChecked);
                Assert.IsTrue(restored._beige.IsChecked);
                Assert.AreEqual(workspace._input.Text, restored._input.Text);
                Assert.AreEqual("Костюм", restored._lookTitle.Text);
                Assert.IsTrue(restored._draw.IsChecked);
                StackPanel Message(int index) => (StackPanel)((Border)restored._chat.Children[index]).Child;
                Button Copy(int index) => (Button)((DockPanel)Message(index).Children[0]).Children[0];
                var field = (TextBox)Message(0).Children[1];
                Assert.IsTrue(field.IsReadOnly);
                field.Select(0, 5);
                Assert.AreEqual("Синий", field.SelectedText);
                Copy(0).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual(answer, copied);
                Copy(1).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual("Создать костюм", copied);
                Grid Preview(int index) => (Grid)((StackPanel)restored._looks.Children[index]).Children[0];
                Assert.AreEqual(1, Preview(0).Children.Count);
                Assert.IsTrue(double.IsNaN(((Button)Preview(1).Children[0]).Height));
                var remove = (Button)Preview(1).Children[1];
                Assert.AreEqual(Visibility.Hidden, remove.Visibility);
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual(1, restored._looks.Children.Count);
                Assert.AreEqual("Базовый образ", restored._lookTitle.Text);
                Assert.AreEqual("base", store.Load(project.Id).SelectedId);
                Assert.AreEqual("Костюм из льна", restored._input.Text);
            }
            finally { directory.Delete(true); }
        });
}
