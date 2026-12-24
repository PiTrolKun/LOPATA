using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Controls.ProfessionalImages;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImageViewTests
{
    [STATestMethod]
    public void RealismSelectionUpdatesTheGridAndAlphaControlsIncludingPerToolOverrides()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ProfessionalImageStore(files.File("projects"));
        var project = store.Create("Canvas", ProfessionalImageExecutor.Profiles[0]);
        var view = new ProfessionalImageView(key => key, store: store,
            components: () => throw new AssertFailedException("Invalid dimensions must be rejected before preparation."));
        var picker = FindElement<ComboBox>(view, "MainModel");
        var alpha = FindElement<CheckBox>(view, "WithoutBackground");
        alpha.IsChecked = true;
        picker.SelectedItem = picker.Items.Cast<object>().Single(item =>
            item.ToString() == ImageGenerationCatalog.DisplayName(IdeogramSession.ModelId));
        Assert.AreEqual(IdeogramSession.ModelId, store.Open(project.RootFolder).ModelId);
        Assert.AreEqual(ImageGenerationCatalog.DisplayName(IdeogramSession.ModelId), view.PromptInput?.ModelName);
        Assert.IsFalse(alpha.IsEnabled);
        Assert.IsFalse(alpha.IsChecked == true);
        Assert.AreEqual("ProfessionalImage.IdeogramOpaque", alpha.ToolTip);
        Assert.AreEqual(16d, FindElement<Slider>(view, "Width.Slider").TickFrequency);
        Assert.AreEqual(8192d, FindElement<Slider>(view, "Height.Slider").Maximum);
        FindElement<TextBox>(view, "Width").Text = "8192";
        FindElement<TextBox>(view, "Height").Text = "8192";
        FindPrompt(view).Text = "An apple";
        var action = FindButton(view, "ToolAction");
        action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.AreEqual("Generation.Ideogram.Limits", FindElement<TextBlock>(view, "Status").Text);
        ((MenuItem)action.ContextMenu!.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.IsTrue(alpha.IsEnabled);
        Assert.AreEqual(64d, FindElement<Slider>(view, "Width.Slider").TickFrequency);
        Assert.AreEqual(ImageGenerationCatalog.DisplayName(ProfessionalImageExecutor.Profiles[0]), view.PromptInput?.ModelName);

        var saved = store.Open(project.RootFolder);
        store.Import(saved, WriteSourceImage(files.Root));
        Assert.IsTrue(view.OpenBackgroundResult(saved.RootFolder));
        var tools = FindElement<ComboBox>(view, "TaskPreset");
        tools.SelectedItem = tools.Items.Cast<object>().Single(item => item.ToString() == "ProfessionalImage.ToolOverlay");
        Assert.IsFalse(action.IsEnabled);
        Assert.AreEqual(Visibility.Visible, action.Visibility);
        Assert.IsTrue(ContextMenuService.GetShowOnDisabled(action));
        Assert.AreEqual("ProfessionalImage.IdeogramOpaque", FindElement<TextBlock>(view, "TaskPresetHint").Text);
        ((MenuItem)action.ContextMenu!.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.AreEqual("ProfessionalImage.TaskNeedArea", FindElement<TextBlock>(view, "TaskPresetHint").Text);
        Assert.AreEqual(IdeogramSession.ModelId, store.Open(saved.RootFolder).ModelId);
    }

    [STATestMethod]
    public void EmbeddedSceneRetainsItsRealismChoiceAndOffersOnlySupportedTools()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ProfessionalImageStore(files.File("scene"));
        var project = store.Create("Scene", ProfessionalImageExecutor.Profiles[0]);
        store.Import(project, WriteSourceImage(files.Root));
        var view = new ProfessionalImageView(key => key, store: store, sceneRefinement: true);
        view.OpenSceneProject(project);
        var picker = Find<ComboBox>("Model");
        picker.SelectedItem = picker.Items.Cast<object>().Single(item =>
            item.ToString() == ImageGenerationCatalog.DisplayName(IdeogramSession.ModelId));
        Assert.AreEqual(IdeogramSession.ModelId, store.Open(project.RootFolder).ModelId);
        Assert.IsFalse(Find<Button>("Add").IsEnabled);
        Assert.AreEqual("ProfessionalImage.IdeogramOpaque", Find<Button>("Add").ToolTip);
        Assert.IsTrue(Find<Button>("Remove").IsEnabled);
        picker.SelectedIndex = 0;
        Assert.IsTrue(Find<Button>("Add").IsEnabled);

        T Find<T>(string id) where T : DependencyObject => ScenarioNavigationTests.LogicalDescendants(view)
            .OfType<T>().Single(element => AutomationProperties.GetAutomationId(element) == "ThrowingGames.Refine." + id);
    }

    [STATestMethod]
    public void PinsRenderTheActiveThemeAndHistoryOpensOnlyWhenThereAreEntries()
    {
        var stand = Directory.CreateTempSubdirectory("LOPATA-ProTheme-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(stand.FullName, "projects"));
            var view = new ProfessionalImageView(key => key, store: store);
            var pins = FindElement<ListBox>(view, "Pins");
            Assert.AreEqual("ProfessionalImage.Pins", AutomationProperties.GetName(pins));
            var history = FindButton(view, "History");

            VerifyPalette(dark: true, hasProject: false);
            VerifyPalette(dark: false, hasProject: false);

            var model = ProfessionalImageExecutor.Profiles[0];
            var project = store.Create("Theme", model);
            var imagePath = WriteSourceImage(stand.FullName);
            var source = store.Import(project, imagePath);
            store.AddPin(project, new(0, 0, 1, 1), "Detail");
            var candidate = store.AddCandidate(project, source, imagePath, new("edit", model, "local", "Check the palette"));
            Assert.IsTrue(view.OpenBackgroundResult(project.RootFolder));

            VerifyPalette(dark: true, hasProject: true);

            var context = FindElement<TextBlock>(view, "CanvasContext");
            var showPins = FindElement<CheckBox>(view, "ShowPins");
            var changes = ScenarioNavigationTests.LogicalDescendants(view).OfType<CheckBox>()
                .Single(box => Equals(box.Content, "ProfessionalImage.Changes"));
            var overlay = FindElement<Canvas>(view, "ProtectionOverlay");
            Assert.AreEqual("ProfessionalImage.CanvasBasis", context.Text);
            Assert.AreEqual(1, overlay.Children.Count);
            Assert.IsTrue(view.OpenBackgroundResult(project.RootFolder, candidate.Id));
            Assert.AreEqual("ProfessionalImage.VariantNumber", context.Text);
            Assert.IsFalse(showPins.IsChecked == true);
            Assert.AreEqual(0, overlay.Children.Count);
            changes.IsChecked = true;
            Assert.AreEqual(0, overlay.Children.Count);
            showPins.IsChecked = true;
            Assert.AreEqual(1, overlay.Children.Count);
            Assert.IsTrue(changes.IsChecked == true);
            FindButton(view, "ViewAccepted").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual("ProfessionalImage.CanvasBasis", context.Text);

            VerifyPalette(dark: false, hasProject: true);
            VerifyPalette(dark: true, hasProject: true);

            void VerifyPalette(bool dark, bool hasProject)
            {
                var panel = dark ? Color.FromRgb(23, 32, 51) : Colors.White;
                var line = dark ? Color.FromRgb(45, 55, 75) : Color.FromRgb(218, 221, 227);
                var text = dark ? Color.FromRgb(248, 250, 252) : Color.FromRgb(31, 31, 31);
                view.Resources["PanelBrush"] = new SolidColorBrush(panel);
                view.Resources["LineBrush"] = new SolidColorBrush(line);
                view.Resources["TextPrimaryBrush"] = new SolidColorBrush(text);
                view.Measure(new Size(1280, 1000));
                view.Arrange(new Rect(0, 0, 1280, 1000));
                view.UpdateLayout();
                RenderTargetBitmap? rendered = null;
                if (!hasProject)
                {
                    rendered = new RenderTargetBitmap(1280, 1000, 96, 96, PixelFormats.Pbgra32);
                    rendered.Render(view);
                }
                Assert.AreEqual(hasProject, history.IsEnabled);
                Assert.AreEqual(hasProject, pins.IsEnabled);
                Assert.AreEqual(hasProject ? 1 : 0, pins.Items.Count);
                var frame = (Border)pins.Template.FindName("ListFrame", pins);
                Assert.AreEqual(panel, ((SolidColorBrush)frame.Background).Color);
                Assert.AreEqual(line, ((SolidColorBrush)frame.BorderBrush).Color);
                if (hasProject)
                    Assert.AreEqual(text, ((SolidColorBrush)((ListBoxItem)pins.ItemContainerGenerator.ContainerFromIndex(0)).Foreground).Color);
                else
                    Assert.AreEqual(panel, SampleListCenter(rendered!, pins, view));
            }
        }
        finally
        {
            stand.Delete(recursive: true);
        }
    }

    [STATestMethod]
    public void AreaToolWithNoSelectionShowsGuidanceAndDoesNotStart()
    {
        var stand = Directory.CreateTempSubdirectory("LOPATA-ProEditGuard-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(stand.FullName, "projects"));
            var project = store.Create("Protected image", ProfessionalImageExecutor.Profiles[0]);
            store.Import(project, WriteSourceImage(stand.FullName));
            using var audit = ComponentAudit.UseTestStore(Path.Combine(stand.FullName, "audit"), enabled: false);
            var componentFactoryCalled = false;
            var view = new ProfessionalImageView(key => key, components: () =>
            {
                componentFactoryCalled = true;
                throw new InvalidOperationException("Edit validation must run before component preparation.");
            }, store: store);
            var tools = FindElement<ComboBox>(view, "TaskPreset");
            tools.SelectedItem = tools.Items.Cast<object>().Single(item => item.ToString() == "ProfessionalImage.TaskRemove");
            var prompt = FindPrompt(view);
            prompt.Text = "Change the colour of the coat";

            var edit = FindButton(view, "ToolAction");
            Assert.IsFalse(edit.IsEnabled);
            Assert.AreEqual(Visibility.Collapsed, edit.Visibility);
            var dispatcherThread = Environment.CurrentManagedThreadId;
            var reportedFailures = 0;
            ComponentAuditFailures.Failure += CountFailureOnDispatcher;
            try
            {
                edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally { ComponentAuditFailures.Failure -= CountFailureOnDispatcher; }

            Assert.AreEqual("ProfessionalImage.TaskNeedArea", FindElement<TextBlock>(view, "TaskPresetHint").Text);
            Assert.IsFalse(componentFactoryCalled);
            Assert.AreEqual(0, reportedFailures);
            Assert.IsTrue(view.CanLeave());

            void CountFailureOnDispatcher(Exception _)
            {
                if (Environment.CurrentManagedThreadId == dispatcherThread) reportedFailures++;
            }
        }
        finally { stand.Delete(recursive: true); }
    }

    [STATestMethod]
    public void LongDescriptionKeepsTheContextActionReachableInShortWindow()
    {
        var stand = Directory.CreateTempSubdirectory("LOPATA-ProLaunch-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(stand.FullName, "projects"));
            var project = store.Create("Long description", ProfessionalImageExecutor.Profiles[0]);
            store.Import(project, WriteSourceImage(stand.FullName));
            var longHint = string.Join(" ", Enumerable.Repeat("Drag to pan the image and turn the wheel to zoom.", 10));
            var view = new ProfessionalImageView(key => key == "ProfessionalImage.PanCanvasHint" ? longHint : key, store: store);
            var prompt = FindPrompt(view);
            var launch = new[] { FindButton(view, "ToolAction") };
            var canvas = FindElement<Border>(view, "Canvas");
            var hint = FindElement<TextBlock>(view, "CanvasMouseHint");
            var toolActions = FindElement<Grid>(view, "ToolActions");
            var back = FindButton(view, "Back");
            var viewport = new Rect(0, 0, 960, 590);
            prompt.Text = "Change the colour of the coat.";
            Arrange();
            var firstPositions = launch.Select(Position).ToArray();
            var firstBackPosition = Position(back);
            var firstCanvasPosition = Position(canvas);

            prompt.Text = string.Join(Environment.NewLine, Enumerable.Repeat("Change the colour of the coat.", 64));
            FindElement<RadioButton>(view, "MousePan").IsChecked = true;
            Arrange();

            Assert.IsTrue(prompt.ActualHeight < viewport.Height / 2, "The description must scroll inside its own field.");
            Assert.AreEqual(ScrollBarVisibility.Auto, prompt.VerticalScrollBarVisibility);
            Assert.IsTrue(canvas.ActualHeight > 240);
            Assert.AreEqual(firstCanvasPosition, Position(canvas), "A long hint must not reduce the canvas.");
            Assert.AreEqual(firstBackPosition, Position(back));
            Assert.AreEqual(TextWrapping.NoWrap, hint.TextWrapping);
            Assert.AreNotEqual(TextTrimming.None, hint.TextTrimming);
            Assert.AreEqual(longHint, hint.Text);
            Assert.AreEqual(longHint, hint.ToolTip);
            var hintPosition = Position(hint);
            Assert.IsTrue(hintPosition.Width > 0 && viewport.Contains(hintPosition));
            Assert.IsTrue(viewport.Contains(firstBackPosition));
            Assert.IsTrue(hintPosition.Right <= firstBackPosition.Left, "The hint must leave room for Back.");
            Assert.IsTrue(Position(toolActions).Bottom <= Position(canvas).Top, "Tool actions belong beside the canvas.");
            Assert.AreEqual(firstBackPosition.Top + firstBackPosition.Height / 2,
                hintPosition.Top + hintPosition.Height / 2, 1.5, "The hint and Back must align on one line.");

            var modelKeys = new[] { "Pause", "Resume", "Stop" };
            var modelIds = modelKeys.Select(key => "ProfessionalImage." + key).ToHashSet();
            Assert.IsFalse(ScenarioNavigationTests.LogicalDescendants(view).OfType<Button>()
                .Any(button => modelIds.Contains(AutomationProperties.GetAutomationId(button))));
            var modelControls = view.ModelControls;
            Assert.IsNull(LogicalTreeHelper.GetParent(modelControls));
            var footerArea = new Rect(0, 0, 160, 44);
            modelControls.Measure(footerArea.Size);
            modelControls.Arrange(footerArea);
            modelControls.UpdateLayout();
            var colors = new HashSet<Color>();
            var modelRows = new List<Rect>();
            foreach (var key in modelKeys)
            {
                var button = FindButton(modelControls, key);
                Assert.IsInstanceOfType<TextBlock>(button.Content);
                var icon = (TextBlock)button.Content;
                Assert.AreEqual(TextWrapping.NoWrap, icon.TextWrapping);
                Assert.IsFalse(string.IsNullOrEmpty(icon.Text));
                Assert.IsInstanceOfType<SolidColorBrush>(icon.Foreground);
                var color = ((SolidColorBrush)icon.Foreground).Color;
                Assert.IsTrue(color.A > 0 && (color.R != color.G || color.G != color.B));
                Assert.IsTrue(colors.Add(color), "Model controls must have distinct colors.");
                var bounds = button.TransformToAncestor(modelControls).TransformBounds(new Rect(button.RenderSize));
                Assert.IsTrue(bounds.Width > 0 && bounds.Height > 0 && footerArea.Contains(bounds));
                modelRows.Add(bounds);
            }
            Assert.IsTrue(modelRows.Zip(modelRows.Skip(1)).All(pair =>
                pair.First.Right <= pair.Second.Left && Math.Abs(pair.First.Top - pair.Second.Top) <= 1.5));

            for (var index = 0; index < launch.Length; index++)
            {
                var button = launch[index];
                var bounds = Position(button);
                Assert.IsTrue(button.IsEnabled && button.Focusable);
                Assert.IsTrue(bounds.Width > 0 && bounds.Height > 0 && viewport.Contains(bounds));
                Assert.AreEqual(firstPositions[index], bounds);
                var center = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                var node = VisualTreeHelper.HitTest(view, center)?.VisualHit;
                while (node is not null && !ReferenceEquals(node, button)) node = VisualTreeHelper.GetParent(node);
                Assert.AreSame(button, node, "The visible launch button must accept a click.");
            }

            var wentBack = false;
            view.BackRequested += () => wentBack = true;
            back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsTrue(wentBack);

            void Arrange()
            {
                view.Measure(viewport.Size);
                view.Arrange(viewport);
                view.UpdateLayout();
            }

            Rect Position(FrameworkElement element) =>
                element.TransformToAncestor(view).TransformBounds(new Rect(element.RenderSize));
        }
        finally { stand.Delete(recursive: true); }
    }

    [STATestMethod]
    public void TaskPresetsKeepIndependentDraftsAndExplainMissingSelectionsWithoutPreparingModels()
    {
        var stand = Directory.CreateTempSubdirectory("LOPATA-ProTaskPreset-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(stand.FullName, "projects"));
            var project = store.Create("Preset validation", ProfessionalImageExecutor.Profiles[0]);
            var source = store.Import(project, WriteSourceImage(stand.FullName));
            var projectFile = Path.Combine(project.RootFolder, "professional-image.json");
            var before = File.ReadAllBytes(projectFile);
            using var audit = ComponentAudit.UseTestStore(Path.Combine(stand.FullName, "audit"), enabled: false);
            var componentFactoryCalls = 0;
            var view = new ProfessionalImageView(key => key, components: () =>
            {
                componentFactoryCalls++;
                throw new InvalidOperationException("Task validation must run before component preparation.");
            }, store: store);
            var presets = FindElement<ComboBox>(view, "TaskPreset");
            var hint = FindElement<TextBlock>(view, "TaskPresetHint");
            var prompt = FindPrompt(view);
            var edit = FindButton(view, "ToolAction");
            var failures = 0;
            var testThread = Environment.CurrentManagedThreadId;
            var choices = presets.Items.Cast<object>().ToDictionary(item => item.ToString()!);
            CollectionAssert.AreEquivalent(new[]
            {
                "ProfessionalImage.TaskManual", "ProfessionalImage.TaskFullBody", "ProfessionalImage.TaskExpand",
                "ProfessionalImage.TaskBackground", "ProfessionalImage.TaskRemove", "ProfessionalImage.TaskReplace",
                "ProfessionalImage.TaskRetouch", "ProfessionalImage.TaskLight", "ProfessionalImage.ToolCreate",
                "ProfessionalImage.ToolOverlay", "ProfessionalImage.ToolFill", "ProfessionalImage.ToolRestyle", "ProfessionalImage.ToolCutout"
            }, choices.Keys.ToArray());
            Assert.AreEqual("ProfessionalImage.TaskManual", presets.SelectedItem?.ToString());
            const string manualDraft = "Put the scene in a gallery at sunset.";
            prompt.Text = manualDraft;

            ComponentAuditFailures.Failure += CountFailureOnTestThread;
            try
            {
                CheckMissingSelection("TaskExpand", "TaskNeedOutside");
                var expansionPrompt = prompt.Text;
                Assert.IsFalse(string.IsNullOrWhiteSpace(expansionPrompt));

                CheckMissingSelection("TaskBackground", "TaskNeedObject");
                Assert.IsFalse(string.IsNullOrWhiteSpace(prompt.Text));
                Assert.AreNotEqual(expansionPrompt, prompt.Text);
                Assert.AreEqual(0, componentFactoryCalls);

                presets.SelectedItem = choices["ProfessionalImage.TaskRetouch"];
                Assert.AreEqual("ProfessionalImage.TaskRetouchPrompt", prompt.Text);
                const string retouchDraft = "Soften the reflection on the glass.";
                prompt.Text = retouchDraft;
                presets.SelectedItem = choices["ProfessionalImage.TaskFullBody"];
                Assert.AreEqual("ProfessionalImage.TaskFullBodyPrompt", prompt.Text);
                presets.SelectedItem = choices["ProfessionalImage.TaskRetouch"];
                Assert.AreEqual(retouchDraft, prompt.Text);
                presets.SelectedItem = choices["ProfessionalImage.TaskManual"];
                Assert.AreEqual(manualDraft, prompt.Text);
            }
            finally { ComponentAuditFailures.Failure -= CountFailureOnTestThread; }

            Assert.AreEqual(0, componentFactoryCalls);
            Assert.AreEqual(0, failures);
            Assert.IsTrue(view.CanLeave());
            Assert.AreEqual(source.Id, store.Open(project.RootFolder, makeCurrent: false).CurrentVersionId);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(projectFile));

            void CheckMissingSelection(string task, string requirement)
            {
                presets.SelectedItem = choices["ProfessionalImage." + task];
                var message = "ProfessionalImage." + requirement;
                Assert.AreEqual(message, hint.Text);
                Assert.IsFalse(edit.IsEnabled);
                Assert.AreEqual(Visibility.Collapsed, edit.Visibility);
            }

            void CountFailureOnTestThread(Exception _)
            {
                if (Environment.CurrentManagedThreadId == testThread) failures++;
            }
        }
        finally { stand.Delete(recursive: true); }
    }

    [STATestMethod]
    public void SaveWithoutSelectionStoresTheWholeDisplayedVariantAndItsOrigin()
    {
        var stand = Directory.CreateTempSubdirectory("LOPATA-ProVariantLibrary-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(stand.FullName, "projects"));
            var library = new ProfessionalImageObjectLibrary(Path.Combine(stand.FullName, "objects"));
            var model = ProfessionalImageExecutor.Profiles[0];
            var project = store.Create("Variant library", model);
            var source = store.Import(project, WriteSourceImage(stand.FullName));
            var variantPixels = new byte[] { 1, 2, 3, 255, 4, 5, 6, 255, 7, 8, 9, 255, 10, 11, 12, 255 };
            var variantPath = WriteSourceImage(stand.FullName, "variant.png", variantPixels);
            var candidate = store.AddCandidate(project, source, variantPath, new("edit", model, "local", "Change right side"),
                allowedRect: new(1, 0, 1, 2));
            var view = new ProfessionalImageView(key => key == "ProfessionalImage.VariantNumber" ? "Variant {0}" : key,
                store: store, library: library);
            Assert.IsTrue(view.OpenBackgroundResult(project.RootFolder, candidate.Id));

            var owner = new Window { Content = view, Width = 960, Height = 620, ShowInTaskbar = false };
            try
            {
                owner.Show();
                var save = FindButton(view, "SaveObject");
                Assert.IsTrue(save.IsEnabled);
                Assert.IsFalse(FindButton(view, "ClearRegion").IsEnabled);
                ConfirmDialog(save, "SaveVariantToLibrary", dialog =>
                {
                    Assert.AreEqual("ProfessionalImage.LibraryWholeVariant", FindElement<TextBlock>(dialog, "LibrarySaveScope").Text);
                    Assert.AreEqual("Variant 1", FindElement<TextBox>(dialog, "LibraryObjectName").Text);
                });
                Assert.AreEqual("ProfessionalImage.VariantSavedToLibrary", FindElement<TextBlock>(view, "Status").Text);
                var item = library.List().Single();
                Assert.AreEqual("Variant 1", item.Name);
                Assert.AreEqual(project.Id, item.Origin.SourceProjectId);
                Assert.AreEqual(source.Id, item.Origin.SourceVersionId);
                Assert.AreEqual(candidate.Id, item.Origin.SourceCandidateId);
                Assert.AreEqual(new ProfessionalImageRegion(0, 0, 2, 2), item.Origin.SourceRegion);
                Assert.AreEqual((2, 2), (item.Width, item.Height));

                var pixels = new byte[16];
                library.GetImage(item.Id).CopyPixels(pixels, 8, 0);
                CollectionAssert.AreEqual(new byte[] { 30, 40, 50, 255, 4, 5, 6, 255, 90, 100, 110, 255, 10, 11, 12, 255 }, pixels);

                Assert.AreEqual(source.Id, store.Open(project.RootFolder, makeCurrent: false).CurrentVersionId);
                FindButton(view, "AcceptFull").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsFalse(owner.OwnedWindows.OfType<Window>().Any(window => window.IsVisible));
                Assert.AreEqual("ProfessionalImage.CanvasBasis", FindElement<TextBlock>(view, "CanvasContext").Text);
                Assert.AreEqual(Visibility.Collapsed, FindButton(view, "ViewAccepted").Visibility);
                var accepted = store.Open(project.RootFolder, makeCurrent: false).CurrentVersion;
                Assert.AreEqual(source.Id, accepted?.ParentId);

                void ConfirmDialog(Button command, string dialogKey, Action<Window> check)
                {
                    Exception? dialogFailure = null;
                    var confirm = owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                    {
                        var dialog = owner.OwnedWindows.OfType<Window>().FirstOrDefault(window => window.IsVisible);
                        try
                        {
                            Assert.IsNotNull(dialog);
                            Assert.AreEqual($"ProfessionalImage.{dialogKey}.Dialog", AutomationProperties.GetAutomationId(dialog));
                            check(dialog);
                            FindButton(dialog, "Confirm").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        }
                        catch (Exception error)
                        {
                            dialogFailure = error;
                            dialog?.Close();
                        }
                    }));
                    try { command.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
                    finally { if (confirm.Status == DispatcherOperationStatus.Pending) confirm.Abort(); }

                    Assert.AreEqual(DispatcherOperationStatus.Completed, confirm.Status);
                    Assert.IsNull(dialogFailure, dialogFailure?.ToString());
                }
            }
            finally { owner.Close(); }
        }
        finally { stand.Delete(recursive: true); }
    }

    [STATestMethod]
    public void ProjectModelAndRightClickOverridesHaveIndependentDurableScopes()
    {
        var root = Path.Combine(Path.GetTempPath(), "LOPATA-ProView-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(root, "projects"));
            var profiles = ProfessionalImageExecutor.Profiles;
            var project = store.Create("ЛЁД И ПЕПЕЛ", profiles[0]);
            store.Import(project, WriteSourceImage(root));
            var view = new ProfessionalImageView(key => key == "ProfessionalImage.LaunchExecutors" ? "{0} / {1}"
                : key == "ProfessionalImage.LaunchEditExecutor" ? "{0}" : key, store: store);
            view.Resources["PanelBrush"] = Brushes.Black;
            view.Resources["TextPrimaryBrush"] = Brushes.White;
            view.Measure(new Size(960, 590));
            view.Arrange(new Rect(0, 0, 960, 590));
            view.UpdateLayout();
            var generate = FindButton(view, "ToolAction");
            var edit = generate;
            var presets = FindElement<ComboBox>(view, "TaskPreset");
            var dimensions = FindElement<WrapPanel>(view, "NewGenerationSize");
            Assert.AreEqual(Visibility.Collapsed, dimensions.Visibility);
            SelectPreset("ToolCreate");
            Assert.AreEqual(Visibility.Visible, dimensions.Visibility);
            var menu = generate.ContextMenu!;
            Assert.AreEqual(profiles.Count + 1, menu.Items.Count);
            Assert.IsTrue(((MenuItem)menu.Items[0]).IsChecked);

            ((MenuItem)menu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            project = store.Open(project.RootFolder);
            Assert.AreEqual(profiles[0], project.ModelId);
            Assert.AreEqual(profiles[1], project.Overrides["Generate"]);
            Assert.IsFalse(project.Overrides.ContainsKey("Edit"));
            Assert.IsTrue(((MenuItem)generate.ContextMenu!.Items[2]).IsChecked);
            ((MenuItem)generate.ContextMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.IsEmpty(store.Open(project.RootFolder).Overrides);

            SelectPreset("TaskManual");
            ((MenuItem)edit.ContextMenu!.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            SelectPreset("TaskExpand");
            Assert.IsTrue(((MenuItem)edit.ContextMenu!.Items[0]).IsChecked);
            Assert.AreEqual(Visibility.Collapsed, dimensions.Visibility);
            ((MenuItem)edit.ContextMenu!.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.IsTrue(((MenuItem)edit.ContextMenu!.Items[2]).IsChecked);
            var reopened = store.Open(project.RootFolder);
            Assert.AreEqual(profiles[1], reopened.Overrides["Edit"]);
            Assert.AreEqual(profiles[1], reopened.Overrides["Edit.Expand"]);

            Assert.IsTrue(view.OpenBackgroundResult(project.RootFolder));
            SelectPreset("TaskBackground");
            Assert.IsTrue(((MenuItem)edit.ContextMenu!.Items[0]).IsChecked);
            SelectPreset("TaskExpand");
            Assert.IsTrue(((MenuItem)edit.ContextMenu!.Items[2]).IsChecked);
            ((MenuItem)edit.ContextMenu!.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.IsTrue(((MenuItem)edit.ContextMenu!.Items[0]).IsChecked);
            CollectionAssert.AreEquivalent(new[] { "Edit" }, store.Open(project.RootFolder).Overrides.Keys.ToArray());

            var applyMove = FindButton(view, "ApplyObjectPlacement");
            Assert.IsTrue(((MenuItem)applyMove.ContextMenu!.Items[0]).IsChecked);
            ((MenuItem)applyMove.ContextMenu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            reopened = store.Open(project.RootFolder);
            Assert.AreEqual(profiles[1], reopened.Overrides["Edit.MoveObject"]);
            Assert.IsTrue(((MenuItem)edit.ContextMenu!.Items[0]).IsChecked);
            Assert.IsTrue(view.OpenBackgroundResult(project.RootFolder));
            Assert.IsTrue(((MenuItem)applyMove.ContextMenu!.Items[2]).IsChecked);

            void SelectPreset(string key) => presets.SelectedItem = presets.Items.Cast<object>()
                .Single(item => item.ToString() == "ProfessionalImage." + key);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [STATestMethod]
    public void CanvasMouseToolsStayVisibleAndSwitchWithoutChangingZoomOrBasis()
    {
        var stand = Directory.CreateTempSubdirectory("LOPATA-ProMouseTools-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(stand.FullName, "projects"));
            var project = store.Create("Canvas mouse tools", ProfessionalImageExecutor.Profiles[0]);
            var basis = store.Import(project, WriteSourceImage(stand.FullName));
            var view = new ProfessionalImageView(key => key switch
            {
                "ProfessionalImage.MouseSelect" => "Выделение",
                "ProfessionalImage.MousePan" => "Рука",
                "ProfessionalImage.MouseMoveObject" => "Переместить объект",
                _ => key
            }, store: store);
            var viewport = new Rect(0, 0, 960, 590);
            var canvas = FindElement<Border>(view, "Canvas");
            var select = FindElement<RadioButton>(view, "MouseSelect");
            var pan = FindElement<RadioButton>(view, "MousePan");
            var objectTool = FindElement<RadioButton>(view, "MouseMoveObject");
            var hint = FindElement<TextBlock>(view, "CanvasMouseHint");
            var zoom = FindElement<ComboBox>(view, "Zoom");
            var originalZoom = zoom.Items[^1];
            zoom.SelectedItem = originalZoom;

            Assert.AreEqual(true, select.IsChecked);
            Assert.AreEqual(false, pan.IsChecked);
            Assert.AreEqual("ProfessionalImage.SelectFrameHint", hint.Text);
            VerifyToolPositions();
            var selectIcon = VerifyToolIcon(select, "Выделение");
            var panIcon = VerifyToolIcon(pan, "Рука");
            var objectIcon = VerifyToolIcon(objectTool, "Переместить объект");
            Assert.AreNotEqual(selectIcon.Drawing, panIcon.Drawing);
            Assert.AreNotEqual(selectIcon.Color, panIcon.Color);
            Assert.AreNotEqual(objectIcon.Color, selectIcon.Color);
            Assert.AreNotEqual(objectIcon.Color, panIcon.Color);

            pan.IsChecked = true;
            Assert.AreEqual(false, select.IsChecked);
            Assert.AreEqual("ProfessionalImage.PanCanvasHint", hint.Text);
            Assert.AreEqual(originalZoom, zoom.SelectedItem);
            Assert.IsFalse(FindButton(view, "ClearRegion").IsEnabled);
            FindElement<CheckBox>(view, "LeftIcons").IsChecked = false;
            FindElement<CheckBox>(view, "RightIcons").IsChecked = false;
            VerifyToolPositions();

            objectTool.IsChecked = true;
            Assert.AreEqual(false, select.IsChecked);
            Assert.AreEqual(false, pan.IsChecked);
            Assert.AreEqual("ProfessionalImage.MoveObjectPickHint", hint.Text);
            Assert.IsFalse(FindButton(view, "ApplyObjectPlacement").IsEnabled);
            VerifyToolPositions();

            select.IsChecked = true;
            Assert.AreEqual(false, pan.IsChecked);
            Assert.AreEqual(false, objectTool.IsChecked);
            Assert.AreEqual("ProfessionalImage.SelectFrameHint", hint.Text);
            Assert.AreEqual(originalZoom, zoom.SelectedItem);
            Assert.AreEqual(basis.Id, store.Open(project.RootFolder, makeCurrent: false).CurrentVersionId);

            var menus = new (RadioButton Button, int Count)[]
            {
                (select, 4), (pan, 3), (objectTool, 3),
                (FindElement<RadioButton>(view, "ToolEllipse"), 8), (FindElement<RadioButton>(view, "ToolLasso"), 2),
                (FindElement<RadioButton>(view, "ToolMaskBrush"), 3), (FindElement<RadioButton>(view, "ToolPencil"), 7),
                (FindElement<RadioButton>(view, "ToolPipette"), 4)
            };
            foreach (var (tool, count) in menus)
            {
                Assert.IsNotNull(tool.ContextMenu);
                Assert.HasCount(count, tool.ContextMenu.Items);
                Assert.HasCount(1, tool.ContextMenu.Items.OfType<MenuItem>().Where(item => item.IsChecked).ToArray());
            }

            var pencil = FindElement<RadioButton>(view, "ToolPencil");
            var line = Choose(pencil, "ModeDashedLine");
            Assert.IsFalse(select.IsChecked);
            StringAssert.Contains(hint.Text, "ModeDashedLine");
            Choose(FindElement<RadioButton>(view, "ToolEllipse"), "ModeTriangle");
            Assert.IsTrue(line.IsChecked);
            pencil.IsChecked = true;
            StringAssert.Contains(hint.Text, "ModeDashedLine");
            Choose(pan, "ModeAxisVertical");
            StringAssert.Contains(hint.Text, "ModePanVerticalHelp");

            var lasso = FindElement<RadioButton>(view, "ToolLasso");
            Choose(lasso, "ModePolygonLasso");
            view.UpdateLayout();
            const System.Reflection.BindingFlags instance =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var bounds = (Rect)typeof(ProfessionalImageView).GetMethod("ImageScreenBounds", instance)!.Invoke(view, null)!;
            var start = Vertex(.1, .1);
            var click = typeof(ProfessionalImageView).GetMethod("BeginCanvasStroke", instance)!;
            foreach (var vertex in new[] { start, Vertex(.9, .1), Vertex(.1, .9) })
                Assert.AreEqual(true, click.Invoke(view, [vertex, 1]));
            Assert.IsFalse(FindButton(view, "ClearRegion").IsEnabled);
            Assert.AreEqual(true, click.Invoke(view, [start, 1]));
            Assert.IsTrue(FindButton(view, "ClearRegion").IsEnabled);

            FindElement<RadioButton>(view, "TransformTool").IsChecked = true;
            view.UpdateLayout();
            var transform = FindElement<Canvas>(view, "TransformHandles");
            Assert.AreEqual(Visibility.Visible, transform.Visibility);
            Assert.HasCount(10, transform.Children);
            var warp = FindElement<RadioButton>(view, "WarpTool");
            Assert.HasCount(9, warp.ContextMenu.Items);
            Choose(warp, "WarpShift");
            StringAssert.Contains(hint.Text, "WarpShiftHint");
            Choose(warp, "WarpAttract");
            Assert.AreEqual(Visibility.Collapsed, transform.Visibility);
            Assert.IsTrue(FindElement<Slider>(view, "WarpRadius").IsEnabled);
            StringAssert.Contains(hint.Text, "WarpAttractHint");

            Point Vertex(double x, double y) => new(bounds.Left + x * bounds.Width, bounds.Top + y * bounds.Height);

            static MenuItem Choose(RadioButton tool, string key)
            {
                var item = tool.ContextMenu.Items.OfType<MenuItem>().Single(row =>
                    AutomationProperties.GetAutomationId(row).EndsWith("." + key, StringComparison.Ordinal));
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.IsTrue(tool.IsChecked);
                Assert.IsTrue(item.IsChecked);
                Assert.HasCount(1, tool.ContextMenu.Items.OfType<MenuItem>().Where(row => row.IsChecked).ToArray());
                return item;
            }

            static (string Drawing, Color Color) VerifyToolIcon(RadioButton tool, string name)
            {
                Assert.AreEqual(name, AutomationProperties.GetName(tool));
                Assert.IsTrue(tool.ToolTip is string tooltip && tooltip.Contains(name, StringComparison.Ordinal));
                Assert.IsInstanceOfType<Grid>(tool.Content);
                var icon = ((Grid)tool.Content).Children.OfType<System.Windows.Shapes.Path>().First();
                Assert.IsTrue(icon.ActualWidth > 0 && icon.ActualHeight > 0);
                Assert.IsTrue(icon.Data is { Bounds.IsEmpty: false });
                Assert.IsInstanceOfType<SolidColorBrush>(icon.Stroke);
                var color = ((SolidColorBrush)icon.Stroke).Color;
                Assert.IsTrue(color.A > 0 && (color.R != color.G || color.G != color.B));
                return (icon.Data!.ToString(), color);
            }

            void VerifyToolPositions()
            {
                view.Measure(viewport.Size);
                view.Arrange(viewport);
                view.UpdateLayout();
                var canvasBounds = canvas.TransformToAncestor(view).TransformBounds(new Rect(canvas.RenderSize));
                foreach (var tool in new[] { select, pan, objectTool })
                {
                    var bounds = tool.TransformToAncestor(view).TransformBounds(new Rect(tool.RenderSize));
                    Assert.IsTrue(tool.IsEnabled && tool.Visibility == Visibility.Visible && tool.Focusable);
                    Assert.IsTrue(bounds.Width > 0 && bounds.Height > 0 && viewport.Contains(bounds));
                    Assert.IsTrue(bounds.Top < canvasBounds.Top && bounds.Bottom <= canvasBounds.Top);
                }
            }
        }
        finally { stand.Delete(recursive: true); }
    }

    [STATestMethod]
    public void TextButtonOffersThreeModesAndEnablesPointPathOnABlankProject()
    {
        var stand = Directory.CreateTempSubdirectory("LOPATA-ProText-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(stand.FullName, "projects"));
            var project = store.Create("Text test", ProfessionalImageExecutor.Profiles[0]);
            var view = new ProfessionalImageView(key => key, store: store);
            var tool = FindButton(view, "TextTool");
            Assert.IsTrue(tool.IsEnabled);
            Assert.IsNotNull(tool.ContextMenu);
            Assert.AreSame(FlatListTemplates.Menu, tool.ContextMenu.Template);
            Assert.IsTrue(tool.ContextMenu.Items.Cast<MenuItem>().All(item => ReferenceEquals(item.Template, FlatListTemplates.Item)));
            CollectionAssert.AreEqual(new[] { "TextPlain", "TextDescribe", "TextContour" },
                tool.ContextMenu.Items.Cast<MenuItem>().Select(item => AutomationProperties.GetAutomationId(item)["ProfessionalImage.".Length..]).ToArray());
            var plain = (MenuItem)tool.ContextMenu.Items[0];
            plain.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.AreEqual("ProfessionalImage.TextPlaceHint", FindElement<TextBlock>(view, "CanvasMouseHint").Text);
            Assert.IsNotNull(store.Open(project.RootFolder, makeCurrent: false).CurrentVersion);
            ((MenuItem)tool.ContextMenu.Items[2]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.AreEqual("ProfessionalImage.TextPencilHint", FindElement<TextBlock>(view, "CanvasMouseHint").Text);
            FindButton(view, "TextPathPoints").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual("ProfessionalImage.TextPointsHint", FindElement<TextBlock>(view, "CanvasMouseHint").Text);
            Assert.IsFalse(FindButton(view, "TextPathContinue").IsEnabled);
        }
        finally { stand.Delete(recursive: true); }
    }

    [STATestMethod]
    public void TextRetryOpensSavedContourWithTheOriginalFields()
    {
        var stand = Directory.CreateTempSubdirectory("LOPATA-ProTextRetry-");
        var owner = new Window { Width = 960, Height = 620, ShowInTaskbar = false };
        try
        {
            var store = new ProfessionalImageStore(stand.FullName);
            var project = store.Create("Text retry", ProfessionalImageExecutor.Profiles[0]);
            var basis = store.EnsureTextCanvas(project, 640, 480, "Blank");
            var saved = new ProfessionalImageTextDraft("Лёд и пепел", "Georgia", 71, "Серебряное тиснение");
            store.SaveTextDraft(project, new(Guid.NewGuid().ToString("N"), basis.Id, saved,
                new Rect(0, 0, 640, 480), [new(40, 200), new(320, 130), new(600, 200)], true));
            var view = new ProfessionalImageView(key => key, store: store);
            owner.Content = view;
            owner.Show();
            var retry = FindButton(view, "TextEditAndRetry");
            Assert.AreEqual(Visibility.Visible, retry.Visibility);
            (string Title, string Text, string Font, string Size, string Description)? displayed = null;
            var capture = owner.Dispatcher.BeginInvoke(() =>
            {
                if (owner.OwnedWindows.OfType<ProfessionalImageTextDialog>().FirstOrDefault() is not { } dialog)
                    return;
                try
                {
                    displayed = (dialog.Title, FindElement<TextBox>(dialog, "TextValue").Text,
                        (string)FindElement<ComboBox>(dialog, "TextFont").SelectedItem!,
                        FindElement<TextBox>(dialog, "TextSize").Text, FindElement<TextBox>(dialog, "TextStyle").Text);
                }
                finally { dialog.Close(); }
            });
            retry.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            capture.Task.GetAwaiter().GetResult();
            Assert.IsNotNull(displayed);
            Assert.AreEqual(("ProfessionalImage.TextContour", saved.Text, saved.Font, "71", saved.Description), displayed.Value);
            Assert.IsNotNull(store.LoadTextDraft(project));
        }
        finally { owner.Close(); stand.Delete(recursive: true); }
    }

    [STATestMethod]
    public void TextDialogRendersThemedFieldsAndFontDropdownInBothThemes()
    {
        foreach (var (panel, field, ink) in new[]
        {
            (Color.FromRgb(21, 30, 48), Color.FromRgb(17, 24, 39), Colors.White),
            (Color.FromRgb(244, 247, 250), Colors.White, Colors.Black)
        })
        {
            var owner = new Window();
            owner.Resources["PanelBrush"] = new SolidColorBrush(panel);
            owner.Resources["SecondaryButtonBackgroundBrush"] = new SolidColorBrush(field);
            owner.Resources["TextPrimaryBrush"] = new SolidColorBrush(ink);
            owner.Resources["LineBrush"] = new SolidColorBrush(panel);
            owner.Resources["UiBodyFontSize"] = 16d;
            _ = new System.Windows.Interop.WindowInteropHelper(owner).EnsureHandle();
            var dialog = new ProfessionalImageTextDialog(owner, key => key, ai: true, curved: false, suggestedSize: 48);
            try
            {
                var body = (FrameworkElement)dialog.Content;
                var area = new Rect(0, 0, 560, 610);
                body.Measure(area.Size);
                body.Arrange(area);
                body.UpdateLayout();
                var rendered = new RenderTargetBitmap(560, 610, 96, 96, PixelFormats.Pbgra32);
                rendered.Render(body);
                foreach (var id in new[] { "TextValue", "TextSize", "TextStyle", "TextFont" })
                {
                    var input = FindElement<Control>(dialog, id);
                    Assert.AreEqual(ink, ((SolidColorBrush)input.Foreground).Color);
                    var point = input.TranslatePoint(new Point(input.ActualWidth * .70, input.ActualHeight * .65), body);
                    var pixel = new byte[4];
                    rendered.CopyPixels(new Int32Rect((int)point.X, (int)point.Y, 1, 1), pixel, 4, 0);
                    Assert.AreEqual(field, Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]), id);
                }
                var font = FindElement<ComboBox>(dialog, "TextFont");
                Assert.AreEqual(-1, font.SelectedIndex);
                FindButton(dialog, "TextStyleGold").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual(-1, font.SelectedIndex);
                font.SelectedIndex = 2;
                Assert.IsNotNull(font.SelectedItem);
                font.SelectedIndex = 0;
                Assert.AreEqual(-1, font.SelectedIndex);
                var dropdown = (System.Windows.Controls.Primitives.Popup)font.Template.FindName("PART_Popup", font);
                Assert.AreEqual(panel, ((SolidColorBrush)((Border)dropdown.Child).Background).Color);
            }
            finally { dialog.Close(); owner.Close(); }
        }
    }

    [STATestMethod]
    public void PencilAndPipetteShareThePaletteWithIndependentBrightnessAndTransparency()
    {
        var stand = Directory.CreateTempSubdirectory("LOPATA-ProPalette-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(stand.FullName, "projects"));
            var project = store.Create("Palette", ProfessionalImageExecutor.Profiles[0]);
            var basis = store.Import(project, WriteSourceImage(stand.FullName));
            var view = new ProfessionalImageView(key => key, store: store);
            FindElement<RadioButton>(view, "ToolPencil").IsChecked = true;
            var swatch = FindButton(view, "StrokeColor");
            Assert.IsTrue(swatch.IsEnabled && swatch.Visibility == Visibility.Visible);
            swatch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var popup = ScenarioNavigationTests.LogicalDescendants(view).OfType<System.Windows.Controls.Primitives.Popup>()
                .Single(item => ReferenceEquals(item.PlacementTarget, swatch));
            try
            {
                var palette = (ProfessionalImagePalette)popup.Child;
                var wheel = FindElement<Canvas>(palette, "PaletteWheel");
                var brightness = FindElement<Slider>(palette, "PaletteBrightness");
                var transparency = FindElement<Slider>(palette, "PaletteTransparency");
                Assert.IsTrue(wheel.Focusable);
                Assert.AreEqual(100d, brightness.Value);
                Assert.AreEqual(0d, transparency.Value);
                var wheelBitmap = (BitmapSource)wheel.Children.OfType<Image>().Single().Source;
                var center = WheelPixel(wheelBitmap.PixelWidth / 2, wheelBitmap.PixelHeight / 2);
                var top = WheelPixel(wheelBitmap.PixelWidth / 2, 2);
                Assert.IsTrue(center is { R: > 250, G: > 250, B: > 250, A: 255 });
                Assert.IsTrue(top is { R: 255, G: < 20, B: < 20, A: 255 });

                Color WheelPixel(int x, int y)
                {
                    var pixel = new byte[4];
                    wheelBitmap.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
                    return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
                }

                var sample = (Border)((Border)swatch.Content).Child;
                Color Ink() => ((SolidColorBrush)sample.Background).Color;
                transparency.Value = 50;
                Assert.AreEqual(Color.FromArgb(128, 0, 191, 255), Ink());
                brightness.Value = 0;
                Assert.AreEqual(Color.FromArgb(128, 0, 0, 0), Ink());
                brightness.Value = 100;
                Assert.AreEqual(Color.FromArgb(128, 0, 191, 255), Ink());

                FindElement<RadioButton>(view, "ToolPipette").IsChecked = true;
                Assert.AreEqual(Visibility.Visible, swatch.Visibility);
                Assert.AreEqual(50d, transparency.Value);
                popup.IsOpen = false;
                var viewport = new Rect(0, 0, 1280, 820);
                view.Measure(viewport.Size);
                view.Arrange(viewport);
                view.UpdateLayout();
                const System.Reflection.BindingFlags instance =
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var bounds = (Rect)typeof(ProfessionalImageView).GetMethod("ImageScreenBounds", instance)!.Invoke(view, null)!;
                var point = new Point(bounds.Left + bounds.Width / 4, bounds.Top + bounds.Height / 4);
                Assert.AreEqual(true, typeof(ProfessionalImageView).GetMethod("BeginCanvasStroke", instance)!.Invoke(view, [point, 1]));
                Assert.AreEqual(Color.FromArgb(128, 50, 40, 30), Ink());
                swatch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual(50d, transparency.Value);
                FindElement<RadioButton>(view, "ToolEllipse").IsChecked = true;
                Assert.IsFalse(popup.IsOpen);
                Assert.AreEqual(basis.Id, project.CurrentVersionId);
            }
            finally { popup.IsOpen = false; }
        }
        finally { stand.Delete(recursive: true); }
    }

    [STATestMethod]
    public void SingleHistoryWindowPreviewsVariantsAndVersionsAndPreservesTheWorkingBaseUntilContinued()
    {
        var stand = Directory.CreateTempSubdirectory("LOPATA-ProContextMenus-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(stand.FullName, "projects"));
            var model = ProfessionalImageExecutor.Profiles[0];
            var project = store.Create("Context menus", model);
            var imagePath = WriteSourceImage(stand.FullName);
            var first = store.Import(project, imagePath);
            var basis = store.Import(project, imagePath);
            store.AddPin(project, new(0, 0, 1, 1));
            store.AddCandidate(project, basis, imagePath, new("edit", model, "local", "Change the coat"));
            var view = new ProfessionalImageView(key => key switch
            {
                "ProfessionalImage.VariantNumber" => "Variant {0}",
                "ProfessionalImage.RevisionNumber" => "Version {0}",
                "ProfessionalImage.HistoryCurrentBase" => "current base",
                _ => key
            }, store: store);
            var canvas = FindElement<FrameworkElement>(view, "CanvasWorkSurface");
            var history = FindButton(view, "History");
            var context = FindElement<TextBlock>(view, "CanvasContext");
            var pins = FindElement<ListBox>(view, "Pins");

            var owner = new Window { Content = view, Width = 960, Height = 620, ShowInTaskbar = false };
            try
            {
                owner.Show();
                Assert.IsTrue(history.IsEnabled);
                Assert.IsFalse(Action(canvas, "Canvas", "Pin").IsEnabled);
                Assert.IsTrue(Action(canvas, "Canvas", "Import").IsEnabled);
                Assert.IsTrue(Action(canvas, "Canvas", "ObjectLibrary").IsEnabled);
                Assert.IsFalse(Action(canvas, "Canvas", "AcceptFull").IsEnabled);
                WithHistory((dialog, list) =>
                {
                    Assert.HasCount(3, list.Items);
                    Assert.AreSame(Row(list, "Version 2 · current base"), list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem));
                    Assert.IsFalse(FindButton(dialog, "HistoryContinue").IsEnabled);
                    var variant = Row(list, "Variant 1");
                    RightPress(variant);
                    Assert.IsTrue(variant.IsSelected);
                    Assert.IsTrue(FindElement<System.Windows.Controls.Image>(dialog, "HistoryPreview").Source is BitmapSource);
                    Assert.IsTrue(HasThumbnail(variant));
                    Assert.IsTrue(HasThumbnail(Row(list, "Version 1")));
                    Action(list, "HistoryItems", "HistoryOpen").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                });
                Assert.AreEqual("Variant 1", context.Text);
                Assert.IsTrue(Action(canvas, "Canvas", "AcceptFull").IsEnabled);
                Assert.IsFalse(Action(canvas, "Canvas", "AcceptPart").IsEnabled);
                Assert.IsTrue(Action(canvas, "Canvas", "SaveObject").IsEnabled);

                WithHistory((dialog, list) =>
                {
                    Assert.IsTrue(Row(list, "Variant 1").IsSelected);
                    Row(list, "Version 1").IsSelected = true;
                    FindButton(dialog, "Cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
                Assert.AreEqual("Variant 1", context.Text);

                WithHistory((dialog, list) =>
                {
                    Row(list, "Version 1").IsSelected = true;
                    FindButton(dialog, "HistoryOpen").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
                Assert.AreEqual("Version 1", context.Text);
                Assert.IsTrue(Action(canvas, "Canvas", "Branch").IsEnabled);
                Assert.AreEqual(basis.Id, store.Open(project.RootFolder, makeCurrent: false).CurrentVersionId);

                WithHistory((dialog, list) =>
                {
                    Assert.IsTrue(Row(list, "Version 1").IsSelected);
                    FindButton(dialog, "HistoryContinue").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                });
                Assert.AreEqual("ProfessionalImage.CanvasBasis", context.Text);
                Assert.AreEqual(first.Id, store.Open(project.RootFolder, makeCurrent: false).CurrentVersionId);

                Assert.IsFalse(Action(pins, "Pins", "Unpin").IsEnabled);
                pins.SelectedIndex = 0;
                var unpin = Action(pins, "Pins", "Unpin");
                Assert.IsTrue(unpin.IsEnabled);
                unpin.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.AreEqual(0, store.Open(project.RootFolder, makeCurrent: false).Pins.Count);
            }
            finally { owner.Close(); }

            void WithHistory(Action<Window, ListBox> check)
            {
                Exception? failure = null;
                var inspect = owner.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    var dialog = owner.OwnedWindows.OfType<Window>().SingleOrDefault(window => window.IsVisible);
                    try
                    {
                        Assert.IsNotNull(dialog);
                        Assert.AreEqual("ProfessionalImage.History.Dialog", AutomationProperties.GetAutomationId(dialog));
                        check(dialog, FindElement<ListBox>(dialog, "HistoryItems"));
                    }
                    catch (Exception error)
                    {
                        failure = error;
                        dialog?.Close();
                    }
                }));
                try { history.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
                finally { if (inspect.Status == DispatcherOperationStatus.Pending) inspect.Abort(); }
                Assert.AreEqual(DispatcherOperationStatus.Completed, inspect.Status);
                Assert.IsNull(failure, failure?.ToString());
            }

            static ListBoxItem Row(ListBox list, string title) => Enumerable.Range(0, list.Items.Count)
                .Select(index => (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index))
                .Single(item => AutomationProperties.GetName(item).StartsWith(title + " · ", StringComparison.Ordinal));

            static bool HasThumbnail(DependencyObject element) =>
                element is System.Windows.Controls.Image { Source: BitmapSource } ||
                Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(element))
                    .Any(index => HasThumbnail(VisualTreeHelper.GetChild(element, index)));

            static void RightPress(UIElement target) => target.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Right)
            { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent });

            static MenuItem Action(FrameworkElement target, string menuKey, string actionKey)
            {
                var menu = target.ContextMenu;
                Assert.IsNotNull(menu);
                var id = "ProfessionalImage." + menuKey + ".Menu";
                Assert.AreEqual(id, AutomationProperties.GetAutomationId(menu));
                return menu.Items.OfType<MenuItem>().Single(item =>
                    AutomationProperties.GetAutomationId(item) == id + "." + actionKey);
            }
        }
        finally { stand.Delete(recursive: true); }
    }

    [STATestMethod]
    public void CompactToolbarLeavesMoreRoomForTheCanvasAndSynchronizesDimensions()
    {
        var stand = Directory.CreateTempSubdirectory("LOPATA-ProToolbar-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(stand.FullName, "projects"));
            store.Create("Compact toolbar", ProfessionalImageExecutor.Profiles[0]);
            var view = new ProfessionalImageView(key => key, store: store);
            var viewport = new Size(1280, 800);
            view.Measure(viewport);
            view.Arrange(new Rect(viewport));
            view.UpdateLayout();

            var canvas = FindElement<Border>(view, "Canvas");
            var canvasTop = canvas.TranslatePoint(new Point(), view).Y;
            Assert.IsTrue(canvas.ActualWidth > viewport.Width * .65, $"Canvas width is {canvas.ActualWidth}.");

            foreach (var action in new[] { "NewProject", "Projects", "Import", "Export" })
            {
                var button = FindButton(view, action);
                var caption = "ProfessionalImage." + action;
                Assert.AreEqual(caption, AutomationProperties.GetName(button));
                Assert.IsNotNull(button.ToolTip);
                Assert.IsFalse(button.Content is TextBlock text && text.Text == caption);
                Assert.IsTrue(button.TranslatePoint(new Point(0, button.ActualHeight), view).Y <= canvasTop);
            }

            var left = FindElement<CheckBox>(view, "LeftIcons");
            var right = FindElement<CheckBox>(view, "RightIcons");
            Assert.IsTrue(left.IsChecked == true && right.IsChecked == true);
            VerifySidebarMode(showIcons: false, "AcceptFull");
            VerifySidebarMode(showIcons: true, "Pin", "AcceptPart", "Undo");
            left.IsChecked = false;
            VerifySidebarMode(showIcons: false, "Pin");
            VerifySidebarMode(showIcons: true, "AcceptPart", "Undo");
            left.IsChecked = true;
            right.IsChecked = false;
            VerifySidebarMode(showIcons: true, "Pin");
            VerifySidebarMode(showIcons: false, "AcceptPart", "AcceptFull", "Undo");

            VerifyDimension("Width");
            VerifyDimension("Height");

            void VerifySidebarMode(bool showIcons, params string[] actions)
            {
                foreach (var action in actions)
                {
                    var button = FindButton(view, action);
                    var caption = "ProfessionalImage." + action;
                    Assert.AreEqual(caption, AutomationProperties.GetName(button));
                    Assert.AreEqual(!showIcons, button.Content is TextBlock text && text.Text == caption, action);
                }
            }

            void VerifyDimension(string dimension)
            {
                var slider = FindElement<Slider>(view, dimension + ".Slider");
                var input = FindElement<TextBox>(view, dimension);
                Assert.IsTrue(slider.IsEnabled);
                Assert.IsTrue(input.IsEnabled);
                Assert.IsTrue(slider.TranslatePoint(new Point(0, slider.ActualHeight), view).Y <= canvasTop);
                Assert.AreEqual(256d, slider.Minimum);
                Assert.AreEqual(2048d, slider.Maximum);
                Assert.AreEqual(64d, slider.SmallChange);
                Assert.AreEqual(1024d, slider.Value);
                Assert.AreEqual("1024", input.Text);

                slider.Value = 1536;
                Assert.AreEqual("1536", input.Text);
                input.Text = "1312";
                Assert.AreEqual(1312d, slider.Value);
                Assert.AreEqual("1312", input.Text);
            }
        }
        finally
        {
            stand.Delete(recursive: true);
        }
    }

    private static Button FindButton(DependencyObject root, string key) => FindElement<Button>(root, key);

    private static TextBox FindPrompt(DependencyObject root) =>
        ScenarioNavigationTests.LogicalDescendants(root).OfType<TextBox>()
            .Single(input => AutomationProperties.GetName(input) == "ProfessionalImage.Prompt");

    private static T FindElement<T>(DependencyObject root, string key) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(root).OfType<T>()
            .Single(element => AutomationProperties.GetAutomationId(element) == "ProfessionalImage." + key);

    private static string WriteSourceImage(string folder, string fileName = "source.png", byte[]? pixels = null)
    {
        var path = Path.Combine(folder, fileName);
        pixels ??= [30, 40, 50, 255, 60, 70, 80, 255, 90, 100, 110, 255, 110, 120, 130, 255];
        var bitmap = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null, pixels, 8);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    private static Color SampleListCenter(RenderTargetBitmap rendered, ListBox list, FrameworkElement root)
    {
        var center = list.TranslatePoint(new Point(list.ActualWidth / 2, list.ActualHeight / 2), root);
        var pixel = new byte[4];
        rendered.CopyPixels(new Int32Rect((int)center.X, (int)center.Y, 1, 1), pixel, 4, 0);
        return Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]);
    }
}
