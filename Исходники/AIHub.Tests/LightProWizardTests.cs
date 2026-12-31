using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed partial class LightProWizardTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Find<T>(DependencyObject root,string id) where T:DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(root).OfType<T>().Single(x=>AutomationProperties.GetAutomationId(x)==id);
    [STATestMethod]
    public void OneFavoriteTwoEntrancesAndNoImplicitStart()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var profile = new ScenarioFavoritesStore(files.File("stars.json"));
        var control = ScenarioNavigationTests.Create("ru",1,true);
        control.ConfigureFavorites(profile);
        control.SelectDirection(ScenarioNavigationCatalog.Creation);
        var star = Find<ToggleButton>(control,"Navigation.song_clip.Favorite");
        star.IsChecked = true;
        Assert.IsFalse(control.IsSongClip);
        CollectionAssert.AreEqual(new[]{"song_clip"},profile.Load());
        Assert.IsTrue(Find<ToggleButton>(control,"Navigation.Favorites.song_clip.Favorite").IsChecked);
        Find<Button>(control,"Navigation.Favorites.song_clip.LightPro").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.IsTrue(control.IsSongClip);
        Find<Button>(control.SongClip!, "SongClip.LightPro.Back").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.IsFalse(control.IsSongClip);
        Find<Button>(control,"Navigation.song_clip").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.IsTrue(control.IsSongClip);
        Assert.IsNull(typeof(SongClipControl).GetField("_lightHost",Flags)!.GetValue(control.SongClip));
        CollectionAssert.AreEqual(new[]{"song_clip"},profile.Load());
    }
    [STATestMethod]
    public void TheLegacyShotOfferIsCheckedBeforeOneClickAndStoryEditsHaveNoFixedCuts()
    {
        foreach (var language in new[] { "ru", "en" })
        {
            using var files = new VideoPreparationTests.TestFiles();
            var l = new LocalizationService(); l.Load(language);
            var view = new SongClipControl(l.T, new SongClipStore(files.File("projects")));
            Theme(view, language == "ru");
            view.OpenLightPro();
            var draft = ((SongClipProject)typeof(SongClipControl).GetField("_project", Flags)!.GetValue(view)!).LightPro!;
            bool saved = false;
            Action applied = () => Assert.Fail("Unverified fix was applied.");
            Action kept = () => saved = true;
            var input = new TextBox();
            UIElement Review(string suggestion, bool ready, bool legacy) =>
                (UIElement)typeof(SongClipControl).GetMethod("LightReviewCard", Flags)!.Invoke(view,
                    new object[] { "!", suggestion, applied, kept, input, "shot", ready, legacy })!;
            static bool Offers(UIElement root, string id) => ScenarioNavigationTests.LogicalDescendants(root)
                .OfType<Button>().Any(b => AutomationProperties.GetAutomationId(b) == "SongClip.LightPro." + id);
            string structure = language == "ru" ? "Добавить промежуточный кадр между 5 и 6."
                : "Insert a brief transition shot between scenes 5 and 6.";
            draft.Step = 11;
            var old = Review(structure, false, true);
            Assert.IsFalse(Offers(old, "UseFix"));
            Assert.IsTrue(Offers(old, "CheckFix"));
            Assert.IsTrue(Offers(old, "OwnFix"));
            Assert.IsTrue(ScenarioNavigationTests.LogicalDescendants(old).OfType<TextBlock>()
                .Any(b => b.Text == l.T("LightPro.Director.FixedCuts")));
            Find<Button>(old, "SongClip.LightPro.Keep").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.IsTrue(saved);
            Assert.IsFalse(Offers(Review(structure, true, false), "UseFix"));
            Assert.IsTrue(Offers(Review(language == "ru" ? "Показать жест сбоку." : "Show the gesture from the side.", true, false), "UseFix"));
            draft.Step = 10;
            Assert.IsTrue(Offers(Review(structure, true, false), "UseFix"));
        }
    }

    [STATestMethod]
    public void LayersAndPendingRevealsCanBeEditedInBothLanguages()
    {
        foreach (var language in new[] { "ru", "en" })
        {
            using var files = new VideoPreparationTests.TestFiles();
            var l = new LocalizationService(); l.Load(language);
            var view = new SongClipControl(l.T, new SongClipStore(files.File("projects")));
            Theme(view, language == "ru");
            view.OpenLightPro();
            var project = (SongClipProject)typeof(SongClipControl).GetField("_project", Flags)!.GetValue(view)!;
            var draft = project.LightPro!;
            var coat = new LightCard { Name = "Alex" };
            draft.Materials.Cards.Add(coat);
            draft.Step = 3;
            typeof(SongClipControl).GetField("_lightPerson", Flags)!.SetValue(view, coat);
            void Show(int step, string name)
            {
                draft.Step = step;
                typeof(SongClipControl).GetMethod("LightRefresh", Flags)!.Invoke(view, null);
                foreach (var size in new[] { new Size(1170, 634), new Size(1580, 840) })
                {
                    view.Measure(size);
                    view.Arrange(new Rect(size));
                    view.UpdateLayout();
                    var next = Find<Button>(view, "SongClip.LightPro.Next");
                    var edge = next.TranslatePoint(new Point(next.ActualWidth, next.ActualHeight), view);
                    Assert.IsTrue(next.ActualWidth > 0 && edge.X <= size.Width + 1 && edge.Y <= size.Height + 1);
                    if (name == "layer")
                    {
                        var field = Find<TextBox>(view, "SongClip.Light.Materials.LayerName" + coat.Layers!.Single().Id);
                        var scroll = ScenarioNavigationTests.LogicalDescendants(view).OfType<ScrollViewer>()
                            .Last(s => s.IsAncestorOf(field));
                        scroll.ScrollToVerticalOffset(scroll.VerticalOffset + field.TranslatePoint(new Point(), scroll).Y - 55);
                        view.UpdateLayout();
                        var location = field.TranslatePoint(new Point(), scroll);
                        Assert.IsTrue(location.Y >= -1 && location.Y + field.ActualHeight < scroll.ActualHeight);
                    }
                    Capture(view, size, $"{language}-{name}");
                }
            }
            Show(3, "new-layer");
            Find<Button>(view, "SongClip.LightPro.Materials.AddLayer" + coat.Id)
                .RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var layer = coat.Layers!.Single();
            Find<TextBox>(view, "SongClip.Light.Materials.LayerName" + layer.Id).Text = "Coat";
            Find<TextBox>(view, "SongClip.Light.Materials.LayerLook" + layer.Id).Text = "Blue wool";
            Assert.AreEqual("Blue wool", layer.Look);
            Show(3, "layer");
            var question = new LightInquiry("layer", coat.Id, "", language == "ru" ? "Свитер" : "Sweater", "",
                language == "ru" ? "У двери Алекс снимает пальто. Что будет видно под ним в следующей сцене?"
                    : "Alex takes off the coat at the door. What should we see underneath in the next scene?",
                language == "ru" ? "Серый свитер с красным воротником." : "A grey sweater with a red collar.");
            foreach (int step in new[] { 7, 10 })
            {
                draft.DetailCheck = new(step, "check", [question]);
                Show(step, "detail-" + step);
                Assert.IsTrue(Find<Button>(view, "SongClip.LightPro.DelegateDetail").IsEnabled);
                Assert.IsTrue(Find<Button>(view, "SongClip.LightPro.DetailPhoto").IsEnabled);
                Find<TextBox>(view, "SongClip.LightPro.DetailAnswer").Text = "My answer";
                Assert.AreEqual("My answer", question.Input);
                Assert.IsFalse(ScenarioNavigationTests.LogicalDescendants(view).OfType<Button>().Any(b =>
                    AutomationProperties.GetAutomationId(b) is "SongClip.LightPro.Auto" or "SongClip.LightPro.FinishDialogue"));
            }
            draft.ResolveDetail("", true);
            Show(8, "approved-detail");
            Assert.IsTrue(ScenarioNavigationTests.LogicalDescendants(view).OfType<TextBlock>()
                .Any(b => b.Text.Contains(question.Advice)));
        }
    }

    [STATestMethod]
    public void AllStepsFitAndEarlyExitKeepsAuthorDecisions()
    {
        foreach (var language in new[]{"ru","en"})
        {
            using var files = new VideoPreparationTests.TestFiles();
            var l = new LocalizationService(); l.Load(language);
            var view = new SongClipControl(l.T,new SongClipStore(files.File("projects")));
            Theme(view, language=="ru");
            view.OpenLightPro();
            var project = (SongClipProject)typeof(SongClipControl).GetField("_project",Flags)!.GetValue(view)!;
            var draft = project.LightPro!;
            Assert.AreEqual("RV91", project.Settings.Deno!.UltraProfile);
            Assert.AreEqual(SongClipLipSync.Enhanced, project.Settings.Deno.LipSync);
            Assert.IsTrue(project.IntroEnabled && project.Credits!.Enabled);
            project.Name="A long title · Иллюстрация";
            project.Lyrics="A\nB"; project.Timings="[00:01.00]A\n[00:04.25]B";
            draft.Materials.Duration=12;
            draft.Materials.Instrumental=true;
            draft.Topics=["ending"];
            draft.Current=new("ending","What next?",[new("A","X"),new("B","Y")],"B");
            draft.Input="Final image";
            foreach (var step in Enumerable.Range(1,12))
            {
                draft.Step = step;
                typeof(SongClipControl).GetMethod("LightRefresh",Flags)!.Invoke(view,null);
                foreach (var size in new[]{new Size(1170,634),new Size(1580,840)})
                {
                    view.Measure(size);
                    view.Arrange(new Rect(size));
                    view.UpdateLayout();
                    var next = Find<Button>(view,"SongClip.LightPro.Next");
                    var edge = next.TranslatePoint(new Point(next.ActualWidth,next.ActualHeight),view);
                    Assert.IsTrue(next.ActualWidth>0 && edge.X<=size.Width+1 && edge.Y<=size.Height+1,$"{language} · {step} · {size} · {edge}");
                    Capture(view,size,$"{language}-{step}");
                }
                if (step==7)
                {
                    Find<Button>(view,"SongClip.LightPro.FinishDialogue").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.AreEqual(8,draft.Step);
                    Assert.AreEqual("Final image",draft.Decisions.Single().Answer);
                    Assert.IsFalse(draft.Automatic);
                }
            }
        }
    }

    [TestMethod]
    public void AddingMaterialPreservesPendingChoiceButInvalidatesThePreviousPlan()
    {
        var q = new LightQuestion("style", "How is the street lit?", [], "");
        var d = new LightProDraft { MaterialReturnStep = 7, Step = 3, Current = q, Asked = [q],
            PendingAnswer = "Blue", Input = "From the left", Understanding = "Previous image",
            Story = "Street", StoryChecked = true, ApprovedVersion = 1 };
        d.Trust(true, true);
        d.Change(3);
        Assert.IsFalse(d.Automatic || d.StoryChecked);
        Assert.AreEqual(0,d.ApprovedVersion);
        Assert.AreEqual("",d.Understanding);
        Assert.AreSame(q,d.Current);
        Assert.AreEqual("Blue",d.PendingAnswer);
        Assert.AreEqual("From the left",d.Input);
        Assert.IsTrue(d.NeedsRecap);
    }

    [STATestMethod]
    public void VocalTimingsAndDetachedWizardControlsFollowBothPalettes()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var l = new LocalizationService(); l.Load("ru");
        var view = new SongClipControl(l.T, new SongClipStore(files.File("projects")));
        var owner = new Window { Content = view };
        new System.Windows.Interop.WindowInteropHelper(owner).EnsureHandle();
        try
        {
            Theme(owner, true);
            view.SetResourceReference(Control.BackgroundProperty, "WindowBackgroundBrush");
            view.OpenLightPro();
            var project = (SongClipProject)typeof(SongClipControl).GetField("_project", Flags)!.GetValue(view)!;
            project.Name = "Проверка партий";
            project.Timings = "[00:01.00]Первая строка\n[00:04.25]Вторая строка\n[00:07.50]Третья строка";
            project.LightPro!.Materials.Duration = 12;
            project.LightPro.Materials.AddPart("Ж", "Исполнительница");
            project.LightPro.Materials.Assign([new LightSpan { Start = 1, End = 4.25 }], ["Ж1"]);
            project.LightPro.Step = 2;
            typeof(SongClipControl).GetMethod("LightRefresh", Flags)!.Invoke(view, null);
            var list = Find<ListBox>(view, "SongClip.Light.Materials.Lines");
            var selected = (ListBoxItem)list.Items[0];
            selected.IsSelected = ((ListBoxItem)list.Items[2]).IsSelected = true;
            var dialog = (Window)typeof(SongClipControl).GetMethod("LightDialog", Flags)!
                .Invoke(view, new object[] { owner, "Мои проекты lightPRO", 640d })!;
            try
            {
                var button = (Button)typeof(SongClipControl).GetMethod("LightButton", Flags)!
                    .Invoke(view, new object[] { "Проверка партий   ·   2/12", (Action)(() => {}), "Draft.test", false })!;
                var input = new TextBox { Text = "Текст и тайминги" };
                var choices = new ComboBox { Items = { "Фрагмент" }, SelectedIndex = 0 };
                var panel = new StackPanel { Children = { button, input, choices }, Margin = new(18) };
                panel.SetResourceReference(Panel.BackgroundProperty, "WindowBackgroundBrush");
                dialog.Content = panel;
                foreach (var dark in new[] { true, false, true })
                {
                    Theme(owner, dark);
                    var size = new Size(1580, 900);
                    view.Measure(size); view.Arrange(new Rect(size)); view.UpdateLayout();
                    panel.Measure(new Size(640, 300)); panel.Arrange(new Rect(0,0,640,300)); panel.UpdateLayout();
                    Assert.AreSame(owner.Resources["PanelBrush"], list.Background);
                    Assert.AreSame(owner.Resources["TextPrimaryBrush"], ((TextBlock)((Grid)selected.Content).Children[1]).Foreground);
                    var frame = (Border)selected.Template.FindName("ItemFrame", selected);
                    Assert.AreSame(owner.Resources["StepBadgeBrush"], frame.Background);
                    Assert.HasCount(2, list.SelectedItems);
                    Assert.AreSame(owner.Resources["WindowBackgroundBrush"], dialog.Background);
                    Assert.AreSame(owner.Resources["TextPrimaryBrush"], ((TextBlock)button.Content).Foreground);
                    foreach (var control in new Control[] { button, input, choices })
                    {
                        Assert.AreSame(owner.Resources["SecondaryButtonBackgroundBrush"], control.Background);
                        Assert.AreSame(owner.Resources["TextPrimaryBrush"], control.Foreground);
                    }
                    Capture(view, size, dark ? "lyrics-dark" : "lyrics-light");
                    Capture(panel, new Size(640, 210), dark ? "popup-dark" : "popup-light");
                }
            }
            finally { dialog.Close(); }
        }
        finally { owner.Close(); }
    }

    [STATestMethod]
    public void VoiceCardAssignsAllFortyLinesAndLeavesTheSelectionToolsInReach()
    {
        foreach (var language in new[] { "ru", "en" })
        {
            using var files = new VideoPreparationTests.TestFiles();
            var l = new LocalizationService(); l.Load(language);
            var view = new SongClipControl(l.T, new SongClipStore(files.File("projects")));
            Theme(view, language == "ru");
            view.OpenLightPro();
            var project = (SongClipProject)typeof(SongClipControl).GetField("_project", Flags)!.GetValue(view)!;
            project.Name = "A · LightPRO";
            project.Timings = string.Join("\n", Enumerable.Range(0,40).Select(i => $"[{i*3/60:00}:{i*3%60:00}.00]Line {i+1}"));
            var mat = project.LightPro!.Materials;
            mat.Duration = 123;
            mat.Title = language == "ru" ? "Проверка одной партии" : "A song with one singer";
            mat.Artist = language == "ru" ? "Исполнительница" : "Singer";
            if (language == "ru") mat.AddPart("Ж", "Исполнительница");
            project.LightPro.Step = 2;
            typeof(SongClipControl).GetMethod("LightRefresh", Flags)!.Invoke(view, null);
            Button Key(string id) => Find<Button>(view, "SongClip.LightPro.Materials." + id);
            void Click(string id) => Key(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ListBox Lines() => Find<ListBox>(view, "SongClip.Light.Materials.Lines");
            Point Start(FrameworkElement el) => el.TranslatePoint(new Point(), view);
            void Layout(Size size)
            {
                foreach (var image in ScenarioNavigationTests.LogicalDescendants(view).OfType<Image>())
                    image.Visibility = Visibility.Visible; // Keep the cover's space even without an audio file.
                view.Measure(size); view.Arrange(new Rect(size)); view.UpdateLayout();
            }
            var list = Lines();
            list.SelectAll();
            Assert.HasCount(40, list.SelectedItems);
            foreach (var size in new[] { new Size(1580, 900), new Size(1170, 634) })
            {
                Layout(size);
                Capture(view, size, $"assign-{language}");
                double right = Start(list).X + list.ActualWidth;
                var scroll = ScenarioNavigationTests.LogicalDescendants(view).OfType<ScrollViewer>()
                    .Single(s => s.Content is Grid && s.IsAncestorOf(list));
                double clip = Start(scroll).Y + scroll.ActualHeight;
                foreach (var id in new[] { "Assign", "Clear", "Solo", "Add.Female", "Add.Male" })
                {
                    var b = Key(id);
                    var pos = Start(b);
                    Assert.IsTrue(pos.X >= right - 1 && pos.X + b.ActualWidth <= size.Width + 1 &&
                        pos.Y + b.ActualHeight <= clip + 1, $"{language} · {id} · {size} · {pos} · {b.RenderSize} · {right} / {clip}");
                }
                Assert.AreEqual(Start(Key("Range")).Y, Start(Key("Silence")).Y, 1);
                Assert.IsTrue(Start(Key("Range")).X < Start(Key("Silence")).X && Start(Key("Silence")).Y < Start(list).Y);
            }
            Click("Silence");
            Assert.HasCount(40, mat.Spans);
            Click("Clear");
            Assert.IsEmpty(mat.Spans);
            Lines().UnselectAll();
            if (language == "ru") ((ListBoxItem)Lines().Items[2]).IsSelected = true;
            Click("Solo");
            if (language == "en")
            {
                Assert.IsFalse(Key("Add.Male").IsEnabled);
                Assert.IsFalse(Key("Add.Female").IsEnabled);
                Click("Cancel");
                Assert.IsTrue(Key("Add.Male").IsEnabled);
                Assert.IsEmpty(mat.Parts);
                Click("Solo");
                Layout(new Size(1170,634));
                Capture(view, new Size(1170,634), "choose-solo");
                Click("Solo.М1");
            }
            Assert.IsTrue(mat.SinglePerformer);
            string idSolo = language == "ru" ? "Ж1" : "М1";
            Assert.AreEqual(idSolo, mat.Parts.Single().Id);
            Assert.HasCount(40, mat.Spans);
            Assert.IsTrue(mat.Spans.All(x => x.Confirmed && x.Parts.SequenceEqual([idSolo])));
            Assert.IsTrue(Key("Listen" + idSolo).IsEnabled);
            foreach (var id in new[] { "Add.Female", "Add.Male", "Solo", "Undo" }) Assert.IsFalse(Key(id).IsEnabled);
            Layout(new Size(1580,900));
            Capture(view, new Size(1580,900), $"fixed-{language}");
            ((ListBoxItem)Lines().Items[0]).IsSelected = true;
            Click("Silence");
            Assert.IsEmpty(mat.Spans[0].Parts);
            Click("Assign");
            Assert.AreEqual(idSolo, mat.Spans[0].Parts.Single());
            Click("Undo");
            Assert.IsTrue(mat.SinglePerformer);
            Assert.IsEmpty(mat.Spans[0].Parts);
            Assert.IsFalse(Key("Add.Female").IsEnabled);
        }
    }

    private static void Theme(Control view, bool dark)
    {
        var surface = new SolidColorBrush(Color.FromRgb(23,32,51));
        var page = new SolidColorBrush(Color.FromRgb(17,24,39));
        view.Resources["PanelBrush"] = dark ? surface : Brushes.White;
        view.Resources["StepBadgeBrush"] = new SolidColorBrush(dark ? Color.FromRgb(30,58,95) : Color.FromRgb(234,241,255));
        view.Resources["WindowBackgroundBrush"] = dark ? page : Brushes.WhiteSmoke;
        view.Resources["SecondaryButtonBackgroundBrush"] = dark ? page : Brushes.WhiteSmoke;
        view.Resources["UiBodyFontSize"] = 16d;
        view.Resources["TextPrimaryBrush"] = dark ? Brushes.White : Brushes.Black;
        view.Resources["TextSecondaryBrush"] = dark ? Brushes.LightSteelBlue : Brushes.DimGray;
        view.Resources["LineBrush"] = Brushes.Gray;
        view.Resources["AccentBrush"] = Brushes.RoyalBlue;
        view.Background = dark ? page : Brushes.WhiteSmoke;
    }

    private static void Capture(Visual view, Size size, string name)
    {
        if (Environment.GetEnvironmentVariable("LOPATA_LIGHT_UI") is not {Length:>0} folder) return;
        Directory.CreateDirectory(folder);
        var bitmap = new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(folder,$"{name}-{size.Width}.png"));
        encoder.Save(stream);
    }

    [STATestMethod, TestCategory("InstalledRuntime")]
    public void ReopenedPhysicalDraftPassesTheWizardHandoffAndReturnsToTheExistingWorkspace()
    {
        if (Environment.GetEnvironmentVariable("AIHUB_LIGHTPRO_EXPORT") is not {Length:>0} directory)
        {
            Assert.Inconclusive("Use an isolated completed lightPRO test project.");
            return;
        }
        var store = new SongClipStore(Path.Combine(directory, "projects"));
        var project = store.List(includeHidden:true).Single();
        var draft = project.LightPro!;
        var locale = new LocalizationService(); locale.Load("ru");
        using var files = new VideoPreparationTests.TestFiles();
        var sandbox = new SongClipStore(files.File("projects"));
        var view = new SongClipControl(locale.T,sandbox);
        Theme(view,true);
        var previous = view.Content;
        view.OpenLightPro();
        typeof(SongClipControl).GetField("_project",Flags)!.SetValue(view, project);
        typeof(SongClipControl).GetField("_root",Flags)!.SetValue(view,draft.InputSnapshot!.ModelsRoot);
        typeof(SongClipControl).GetMethod("LightSettings",Flags)!.Invoke(view,null);
        var prepared = (SongClipAttempt)typeof(SongClipControl).GetMethod("LightOutput",Flags)!.Invoke(view,null)!;
        Assert.IsTrue(view.TryValidateStartAttempt(prepared));
        Assert.IsNotNull(prepared.InspectionNotes);
        Assert.AreSame(draft.Production.Script,prepared.ApprovedScript);
        Assert.IsFalse(draft.Automatic);
        // A sources/*.json entry is a project-owned pointer, not the image itself. Resolve
        // follows the pointer, so copy the actual index file first in this disposable workspace.
        foreach (var relative in (prepared.References ?? []).Select(x => x.File).Append(project.Song)
            .Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var file = RuntimeFileAudit.Contained(sandbox.Folder(project.Id), relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.Copy(RuntimeFileAudit.Contained(store.Folder(project.Id), relative), file);
            Assert.IsTrue(File.Exists(sandbox.Resolve(project.Id, relative)));
        }
        foreach (var step in new[]{10,11,12})
        {
            draft.Step = step;
            typeof(SongClipControl).GetMethod("LightRefresh",Flags)!.Invoke(view,null);
            var size = new Size(1170,634);
            view.Measure(size); view.Arrange(new Rect(size)); view.UpdateLayout();
            Capture(view,size,"live-"+step);
            if (step != 11) continue;
            Assert.IsNotNull(Find<Button>(view,"SongClip.LightPro.Scene.1"));
            var state = draft.Production;
            var saved = state.Issues;
            var original = state.Scenes.Select(s => s.Prompt).ToArray();
            var legacy = new LightIssue(1, 0, "Контроль старой правки", "Добавить промежуточный кадр между 1 и 2.", Scope: "shot");
            state.Issues = [legacy];
            draft.SceneIndex = 0;
            typeof(SongClipControl).GetMethod("LightRefresh",Flags)!.Invoke(view,null);
            Assert.IsTrue(Find<Button>(view, "SongClip.LightPro.CheckFix").IsEnabled);
            Assert.IsFalse(ScenarioNavigationTests.LogicalDescendants(view).OfType<Button>().Any(b =>
                AutomationProperties.GetAutomationId(b) == "SongClip.LightPro.UseFix"));
            Find<Button>(view, "SongClip.LightPro.Keep").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var reopened = sandbox.Load(project.Id).LightPro!;
            Assert.IsTrue(reopened.Production.Issues.Single().Accepted);
            CollectionAssert.AreEqual(original, reopened.Production.Scenes.Select(s => s.Prompt).ToArray());
            Assert.AreEqual("scene.exception", reopened.History.Last().Kind);
            state.Issues = saved;
        }
        typeof(SongClipControl).GetMethod("LightLeave",Flags)!.Invoke(view,[true]);
        Assert.AreSame(previous,view.Content);
    }

    [TestMethod]
    public void DoubleConsentIsVersionScopedEphemeralAndSingleUse()
    {
        var d = new LightProDraft();
        d.Trust(true,false); Assert.IsFalse(d.Automatic);
        d.Trust(false,true); Assert.IsFalse(d.Automatic);
        d.Trust(true,true);
        Assert.IsTrue(d.Automatic);
        Assert.IsFalse(JsonSerializer.Deserialize<LightProDraft>(JsonSerializer.Serialize(d))!.Automatic);
        d.Change(9);
        Assert.IsFalse(d.Automatic);
        d.Trust(true,true);
        d.ChangeStory("Initial story","");
        Assert.IsTrue(d.Automatic);
        d.ChangeStory("New story","edit");
        Assert.IsFalse(d.Automatic);
        d.Trust(true,true);
        Assert.IsTrue(d.Consume("abc"));
        Assert.IsFalse(d.Automatic);
        Assert.IsFalse(d.Consume("abc"));
    }
    [TestMethod]
    public void FiniteAgendaOneMainAndThreeClarifications()
    {
        var d = new LightProDraft { Topics=["roles","ending"] };
        d.Asked.Add(new("roles","Кому отдаёт ключ героиня?",[],""));
        Assert.IsFalse(d.CanAsk("roles","Кому героиня отдает ключ?"));
        Assert.IsTrue(d.CanAsk("roles","Кому героиня возвращает письмо?"));
        d.Asked.Clear();
        for(int i=1;i<=4;i++)
        {
            Assert.IsTrue(d.CanAsk("roles","Who "+i));
            d.Current = new("roles","Who "+i,[],"");
            d.Asked.Add(d.Current);
            Assert.IsFalse(d.CanAsk("roles","WHO "+i+"?"));
        }
        Assert.IsFalse(d.CanAsk("roles","A fifth question"));
        d.Decide("Actor",false);
        Assert.AreEqual("ending",d.NextTopic);
        Assert.IsFalse(d.CanAsk("roles","Again"));
        Assert.IsFalse(d.Automatic);
    }
}
