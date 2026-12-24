using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using SkiaSharp;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class ImageGenerationSizeUiTests
{
    [STATestMethod(UseSTASynchronizationContext = true)]
    [DataRow("ideogram46-realism", 12, 0, "4096×4096 без масштабирования", "4096×4096 without resizing")]
    [DataRow("ideogram46-realism", 12, 3840, "генерация 4096×4096 → файл 3840×3840", "generation 4096×4096 → file 3840×3840")]
    public async Task HistorySelectionKeepsActiveSizesUntilCancellation(string model, int steps, int preset, string ru, string en)
    {
        var root = Directory.CreateTempSubdirectory("lopata-size-");
        var control = new ImageGenerationControl(new PendingPreparation(), new());
        try
        {
            var session = ImageGenerationSessionStore.Create(root.FullName);
            var previous = new ImageGenerationRequest(Guid.NewGuid().ToString("N"), "ideogram46-dev", "Blue",
                1024, 1024, [1], Path.Combine(root.FullName, "models"), session) { OutputLongestSide = 1280 };
            ImageGenerationSessionStore.AddTurn(previous);
            var path = ImageGenerationOutput.PathFor(previous, 0);
            using (var bitmap = new SKBitmap(1280, 1280))
            {
                bitmap.Erase(SKColors.SlateBlue);
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                using var file = File.Create(path);
                data.SaveTo(file);
            }
            ImageGenerationSessionStore.PutResult(previous, new(0, Path.GetFileName(path), 1));
            var current = previous with { Id = Guid.NewGuid().ToString("N"), ModelId = model, Width = 4096, Height = 4096, OutputLongestSide = preset };
            ImageGenerationSessionStore.AddTurn(current);
            var language = new LocalizationService(); language.Load("ru");
            control.ConfigureOutput(new() { OutputLongestSide = 1920 }, () => { });
            control.Configure(language.T, new StorageSettings(), 4);
            control.Restore(session);
            var operation = control.ResumeAsync(new BackgroundOperationState
            {
                Kind = ImageGenerationCatalog.BackgroundKind, Title = "Test", Input = JsonSerializer.SerializeToElement(current)
            }, CancellationToken.None);
            T Find<T>(string id) where T : DependencyObject => Descendants(control).OfType<T>()
                .Single(x => AutomationProperties.GetAutomationId(x) == "Generation." + id);
            Assert.AreEqual("Текущий запрос · " + ru, Find<TextBlock>("ActiveSize").Text);
            Assert.AreEqual("4096×4096", Find<Button>("Resolution").Content);
            Assert.IsFalse(Descendants(control).Any(x => AutomationProperties.GetAutomationId(x) == "Generation.Lora"));
            control.OnIdeogramProgress(current.Id, 1);
            Assert.AreEqual($"Ideogram · шаг 2 из {steps}", Find<TextBlock>("OperationStatus").Text);
            control.OnIdeogramProgress(previous.Id, 0);
            Find<Button>("Thumbnail." + previous.Id + ".0").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual("Выбранный кадр · генерация 1024×1024 → файл 1280×1280", Find<TextBlock>("SelectedSize").Text);
            Assert.AreEqual("Текущий запрос · " + ru, Find<TextBlock>("ActiveSize").Text);
            language.Load("en"); control.Localize(language.T, "en");
            Assert.AreEqual("Current request · " + en, Find<TextBlock>("ActiveSize").Text);
            Assert.AreEqual($"Ideogram · step 2 of {steps}", Find<TextBlock>("OperationStatus").Text);
            control.OnIdeogramProgress(current.Id, steps);
            Assert.AreEqual("Ideogram · decoding the image…", Find<TextBlock>("OperationStatus").Text);
            Find<Button>("Cancel").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await operation.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.IsFalse(Descendants(control).Any(x => AutomationProperties.GetAutomationId(x) == "Generation.ActiveSize"));
            Assert.AreEqual("Selected image · generation 1024×1024 → file 1280×1280", Find<TextBlock>("SelectedSize").Text);
            Assert.IsFalse(Find<Button>("Another.0").IsEnabled);
            Assert.IsTrue(Find<Button>("Attach").IsEnabled);
            Assert.AreEqual(language.T("Generation.Ideogram.Attach"), Find<Button>("Attach").ToolTip);
        }
        finally { control.DisposeRuntime(); root.Delete(true); }
    }

    [STATestMethod(UseSTASynchronizationContext = true)]
    public async Task RealismSavesDirectReferencesAndReusesThemWithoutBeta()
    {
        var root = Directory.CreateTempSubdirectory("lopata-realism-");
        var control = new ImageGenerationControl(new PendingPreparation(), new());
        try
        {
            var session = ImageGenerationSessionStore.Create(root.FullName);
            ImageGenerationSessionStore.AddTurn(new(Guid.NewGuid().ToString("N"), "ideogram46-realism", "First",
                1024, 1024, [1], Path.Combine(root.FullName, "models"), session));
            var language = new LocalizationService(); language.Load("ru");
            control.ConfigureOutput(new() { Folder = root.FullName }, () => { });
            control.Configure(language.T, new StorageSettings(), 4);
            control.Restore(session);
            T Find<T>(string id) where T : DependencyObject => Descendants(control).OfType<T>()
                .Single(x => AutomationProperties.GetAutomationId(x) == "Generation." + id);
            void Click(string id) => Find<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void ExpectError(string key) => Assert.IsTrue(Descendants(control).OfType<TextBlock>()
                .Any(t => t.Text == language.T("Generation.Ideogram." + key)), key);
            async Task CancelPreparationAsync()
            {
                Assert.IsFalse(control.CanChangeModel);
                Click("Cancel");
                for (var i = 0; i < 100 && !control.CanChangeModel; i++) await Task.Delay(20);
                Assert.IsTrue(control.CanChangeModel);
            }
            string MakeImage(string name, SKColor color, int width = 32, int height = 32)
            {
                var path = Path.Combine(root.FullName, name);
                using var bitmap = new SKBitmap(width, height);
                bitmap.Erase(color);
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                using var file = File.Create(path);
                data.SaveTo(file);
                return path;
            }
            var red = MakeImage("красный квадрат.png", SKColors.Red);
            var blue = MakeImage("синий квадрат.png", SKColors.Blue);
            // The direct picker must work even when no Beta service has been configured.
            Assert.IsTrue(Find<Button>("Attach").IsEnabled);
            Assert.AreEqual(language.T("Generation.Ideogram.Attach"), Find<Button>("Attach").ToolTip);
            var betaCalls = 0;
            InvalidOperationException UnexpectedBetaCall() { betaCalls++; return new("Unexpected Beta call."); }
            using var beta = new ImageReferenceAnalyzer(() => throw UnexpectedBetaCall());
            control.ConfigureReferences(beta, () => throw UnexpectedBetaCall(), _ => throw UnexpectedBetaCall(), () => throw UnexpectedBetaCall());
            const string prompt = "Два квадрата на белой бумаге";
            Find<TextBox>("Prompt").Text = prompt;
            await control.AddIdeogramReferencesAsync([red, blue, red]);
            ExpectError("ReferenceLimit");
            var narrow = MakeImage("узкая полоса.png", SKColors.Black, 16, 2048);
            await control.AddIdeogramReferencesAsync([red, narrow]);
            ExpectError("ReferenceSize");
            var broken = Path.Combine(root.FullName, "broken.png");
            File.WriteAllText(broken, "invalid image");
            await control.AddIdeogramReferencesAsync([broken]);
            ExpectError("ReferenceUnreadable");
            await control.AddIdeogramReferencesAsync([red, blue]);
            Assert.IsFalse(Find<Button>("Attach").IsEnabled);
            Assert.AreEqual(language.T("Generation.Ideogram.Detach") + " · " + Path.GetFileName(blue), Find<Button>("Detach.1").ToolTip);
            SaveReferencePreview(control);
            Click("Detach.0");
            Assert.IsTrue(Find<Button>("Attach").IsEnabled);

            var otherModel = control.ModelMenu().Items.OfType<MenuItem>()
                .Single(item => AutomationProperties.GetAutomationId(item) == "Generation.InstalledModel.krea");
            Assert.IsTrue(otherModel.IsEnabled);
            otherModel.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await CancelPreparationAsync();
            Assert.AreEqual(language.T("Generation.Ideogram.Attach"), Find<Button>("Attach").ToolTip);
            Assert.AreEqual(language.T("Generation.Ideogram.Detach") + " · " + Path.GetFileName(blue), Find<Button>("Detach.0").ToolTip);
            Assert.AreEqual(prompt, Find<TextBox>("Prompt").Text);

            await control.AddIdeogramReferencesAsync([red]);
            language.Load("en"); control.Localize(language.T, "en");
            Assert.IsFalse(Find<Button>("Attach").IsEnabled);
            Assert.AreEqual(prompt, Find<TextBox>("Prompt").Text);
            Click("Send");
            await CancelPreparationAsync();
            var saved = ImageGenerationSessionStore.Load(session).Turns.Last().Request;
            Assert.AreEqual(prompt, saved.Prompt);
            Assert.HasCount(2, saved.ReferenceImages);
            CollectionAssert.AreEqual(File.ReadAllBytes(blue), File.ReadAllBytes(saved.ReferenceImages[0]));
            CollectionAssert.AreEqual(File.ReadAllBytes(red), File.ReadAllBytes(saved.ReferenceImages[1]));
            Assert.IsTrue(saved.ReferenceImages.All(path => path.StartsWith(session + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)));
            File.Delete(red); File.Delete(blue);
            control.Restore(session);
            Assert.IsTrue(Find<Button>("Attach").IsEnabled);
            Assert.IsTrue(Descendants(control).OfType<TextBlock>().Any(t => t.Text.Contains("References · 2")));
            Click("Another.0");
            await CancelPreparationAsync();
            var repeated = ImageGenerationSessionStore.Load(session).Turns.Last().Request;
            Assert.AreNotEqual(saved.Id, repeated.Id);
            CollectionAssert.AreEqual(saved.ReferenceImages, repeated.ReferenceImages);
            Assert.AreEqual(prompt, repeated.Prompt);

            File.Copy(narrow, repeated.ReferenceImages[0], true);
            Click("Another.0");
            ExpectError("ReferenceSize");
            File.Delete(repeated.ReferenceImages[0]);
            var checkpoint = new BackgroundOperationState
            {
                Kind = ImageGenerationCatalog.BackgroundKind, Title = "Test", Phase = BackgroundOperationPhase.Paused,
                Input = JsonSerializer.SerializeToElement(repeated)
            };
            var missing = await Assert.ThrowsAsync<FileNotFoundException>(() =>
                control.ResumeAsync(checkpoint, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.AreEqual("Generation.Ideogram.ReferenceMissing", missing.Message);
            Assert.AreEqual(repeated.Id, ImageGenerationSessionStore.Load(session).Turns.Last().Request.Id);
            Assert.IsTrue(control.CanChangeModel);

            await control.AddIdeogramReferencesAsync([MakeImage("new.png", SKColors.Green)]);
            Assert.IsTrue(Find<Button>("Detach.0").IsEnabled);
            control.ClearWorkspace();
            Assert.IsFalse(Descendants(control).Any(x => AutomationProperties.GetAutomationId(x) == "Generation.Detach.0"));
            Assert.IsTrue(File.Exists(saved.ReferenceImages[1]));
            Find<TextBox>("Prompt").Text = "No references";
            Click("Send");
            await CancelPreparationAsync();
            Assert.HasCount(0, ImageGenerationSessionStore.Load(session).Turns.Last().Request.ReferenceImages);
            Assert.AreEqual(0, betaCalls);
        }
        finally { control.DisposeRuntime(); root.Delete(true); }
    }

    private static void SaveReferencePreview(FrameworkElement control)
    {
        var directory = Environment.GetEnvironmentVariable("LOPATA_GALLERY_PREVIEWS");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var background = new SolidColorBrush(Color.FromRgb(16, 24, 39));
        control.Resources["WindowBackgroundBrush"] = background;
        control.Resources["TextPrimaryBrush"] = new SolidColorBrush(Color.FromRgb(235, 239, 246));
        control.Resources["PanelBrush"] = control.Resources["SecondaryButtonBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(23, 32, 49));
        control.Resources["LineBrush"] = new SolidColorBrush(Color.FromRgb(49, 60, 77));
        control.Resources["AccentBrush"] = Brushes.RoyalBlue;
        control.Resources["UiBodyFontSize"] = 16d;
        var bounds = new Rect(0, 0, 1500, 1000);
        control.Measure(bounds.Size); control.Arrange(bounds); control.UpdateLayout();
        var result = new RenderTargetBitmap(1500, 1000, 96, 96, PixelFormats.Pbgra32);
        var backdrop = new DrawingVisual();
        using (var dc = backdrop.RenderOpen()) dc.DrawRectangle(background, null, bounds);
        result.Render(backdrop); result.Render(control);
        Directory.CreateDirectory(directory);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(result));
        using var output = File.Create(Path.Combine(directory, "ru-realism-references.png")); encoder.Save(output);
    }

    [STATestMethod]
    [DataRow("ideogram46-fusion")]
    [DataRow("ideogram46-dmd2")]
    [DataRow("ideogram46-distill4")]
    public void RetiredIdeogramHistoryIsReadableButCannotRepeatOrResume(string modelId)
    {
        var root = Directory.CreateTempSubdirectory("lopata-retired-");
        var control = new ImageGenerationControl(new PendingPreparation(), new());
        try
        {
            var session = ImageGenerationSessionStore.Create(root.FullName);
            var request = new ImageGenerationRequest(Guid.NewGuid().ToString("N"), modelId, "First",
                1024, 1024, [1], Path.Combine(root.FullName, "models"), session)
            {
                ReferenceImages = modelId == "ideogram46-fusion" ? [Path.Combine(session, "missing.png")] : []
            };
            ImageGenerationSessionStore.AddTurn(request);
            var language = new LocalizationService(); language.Load("en");
            control.Configure(language.T, new StorageSettings(), 4, "en");
            control.Restore(session);
            T Find<T>(string id) where T : DependencyObject => Descendants(control).OfType<T>()
                .Single(x => AutomationProperties.GetAutomationId(x) == "Generation." + id);
            Assert.AreEqual(request.Prompt, Find<TextBox>("SentPrompt." + request.Id).Text);
            Assert.IsFalse(Find<Button>("Another.0").IsEnabled);
            var title = ImageGenerationCatalog.DisplayName(modelId) + " · 1024×1024";
            if (request.ReferenceImages.Length > 0) title += " · References · 1";
            Assert.IsTrue(Descendants(control).OfType<TextBlock>().Any(label => label.Text == title));
            var resume = control.ResumeAsync(new BackgroundOperationState
            {
                Kind = ImageGenerationCatalog.BackgroundKind, Title = "Test", Input = JsonSerializer.SerializeToElement(request)
            }, CancellationToken.None);
            Assert.IsTrue(resume.IsFaulted, "A retired model must be rejected before starting preparation.");
            var error = resume.Exception!.GetBaseException();
            Assert.IsInstanceOfType<InvalidOperationException>(error);
            Assert.AreEqual("Generation.ModelUnavailable", error.Message);
            var saved = ImageGenerationSessionStore.Load(session).Turns.Single().Request;
            CollectionAssert.AreEqual(request.ReferenceImages, saved.ReferenceImages);
        }
        finally { control.DisposeRuntime(); root.Delete(true); }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Descendants(child)) yield return item;
    }

    private sealed class PendingPreparation : IImageGenerationPreparation
    {
        public int MaximumParallelConnections { get; set; }
        public bool IsReady(string root, string modelId) => true;
        public IReadOnlyList<ManagedModelArtifactCard> Register(string root, string modelId) => [];
        public Task<IReadOnlyList<ManagedModelArtifactCard>> CheckAsync(string root, string modelId,
            IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token) => throw new NotSupportedException();
        public async Task<IReadOnlyList<ManagedModelArtifactCard>> PrepareAsync(string root, string modelId, bool download,
            IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token);
            return [];
        }
        public void Dispose() { }
    }
}
