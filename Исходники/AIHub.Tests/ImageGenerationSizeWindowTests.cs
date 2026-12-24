using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Controls;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class ImageGenerationSizeWindowTests
{
    [STATestMethod]
    [DataRow("ru", true)]
    [DataRow("en", false)]
    public void FieldsUseHostThemeAndApplyOnlyValidIdeogramSizes(string language, bool dark)
    {
        var l = new LocalizationService();
        l.Load(language);
        var host = new Grid();
        var source = new Border();
        host.Children.Add(source);
        static SolidColorBrush ColorBrush(string color) => new((Color)ColorConverter.ConvertFromString(color));
        host.Resources["PanelBrush"] = ColorBrush(dark ? "#172033" : "#FFFFFF");
        host.Resources["SecondaryButtonBackgroundBrush"] = ColorBrush(dark ? "#111827" : "#F8F8F8");
        host.Resources["TextPrimaryBrush"] = ColorBrush(dark ? "#F8FAFC" : "#1F1F1F");
        host.Resources["LineBrush"] = ColorBrush(dark ? "#2D374B" : "#DADDE3");
        host.Resources["AccentBrush"] = ColorBrush("#2563EB");
        host.Resources["UiBodyFontSize"] = 19d;
        var dialog = new ImageGenerationSizeWindow(source, l.T, "ideogram46-realism", 1024, 1024);
        var w = Find<TextBox>(dialog, "Width");
        var h = Find<TextBox>(dialog, "Height");
        var apply = Find<Button>(dialog, "ApplySize");
        var cancel = Find<Button>(dialog, "CancelSize");
        var error = Find<TextBlock>(dialog, "InvalidSize");
        Assert.IsTrue(Show(dialog, () =>
        {
            Assert.AreEqual(host.Resources["PanelBrush"], dialog.Background);
            Assert.AreEqual(host.Resources["AccentBrush"], apply.Background);
            Assert.IsTrue(apply.IsDefault && cancel.IsCancel);
            Assert.IsTrue(w.TabIndex < h.TabIndex && h.TabIndex < apply.TabIndex && apply.TabIndex < cancel.TabIndex);
            foreach (var box in new[] { w, h })
            {
                var label = (TextBlock)AutomationProperties.GetLabeledBy(box);
                Assert.AreEqual(l.T(AutomationProperties.GetAutomationId(box)), label.Text);
                Assert.AreEqual(host.Resources["TextPrimaryBrush"], label.Foreground);
                Assert.AreEqual(host.Resources["TextPrimaryBrush"], box.Foreground);
                Assert.AreEqual(host.Resources["SecondaryButtonBackgroundBrush"], box.Background);
                Assert.AreEqual(box.Foreground, box.CaretBrush);
                Assert.IsTrue(box.IsVisible && !box.IsReadOnly && box.ActualWidth > 60 && box.ActualHeight > 16);
            }
            var hint = Walk(dialog).OfType<TextBlock>().Single(t => t.Text == l.T("Generation.Ideogram.Limits"));
            Assert.IsTrue(hint.IsVisible && hint.ActualHeight > 0 && hint.TextWrapping == TextWrapping.Wrap);
            Assert.AreEqual(host.Resources["TextPrimaryBrush"], hint.Foreground);
            foreach (var size in new[] { "4096×4096", "8192×2048", "2048×8192" })
                StringAssert.Contains(hint.Text, size);
            SavePreview(dialog, language);
            foreach (var (width, height) in new[] { ("", "256"), ("1024", "abc"), ("1025", "1024"),
                         ("240", "256"), ("8192", "8192"), ("8192", "256") })
            {
                w.Text = width;
                h.Text = height;
                Assert.AreEqual(Visibility.Collapsed, error.Visibility);
                Click(apply);
                Assert.IsTrue(dialog.IsVisible && error.IsVisible);
                Assert.AreEqual(l.T("Generation.Ideogram.Invalid"), error.Text);
                Assert.AreEqual((1024, 1024), dialog.Value);
            }
            w.Text = "1040";
            h.Text = "1536";
            Click(apply);
        }));
        Assert.AreEqual((1040, 1536), dialog.Value);
    }

    [STATestMethod]
    public void OtherModelsKeepTheirGridAndCancelKeepsOriginalSize()
    {
        var l = new LocalizationService();
        l.Load("ru");
        var dialog = new ImageGenerationSizeWindow(new Grid(), l.T, "z-image", 1024, 768);
        Assert.IsFalse(Show(dialog, () =>
        {
            var maximum = ImageGenerationCatalog.Get("z-image").MaximumSide;
            StringAssert.Contains(Find<TextBlock>(dialog, "SizeHint").Text, $"{maximum}×{maximum}");
            Find<TextBox>(dialog, "Width").Text = "1040";
            Click(Find<Button>(dialog, "ApplySize"));
            Assert.IsTrue(Find<TextBlock>(dialog, "InvalidSize").IsVisible);
            Find<TextBox>(dialog, "Width").Text = "1088";
            Click(Find<Button>(dialog, "CancelSize"));
            Assert.IsFalse(dialog.IsVisible);
        }));
        Assert.AreEqual((1024, 768), dialog.Value);
    }

    private static bool Show(Window dialog, Action exercise)
    {
        dialog.Opacity = 0;
        dialog.WindowStartupLocation = WindowStartupLocation.Manual;
        dialog.Left = dialog.Top = -16000;
        ExceptionDispatchInfo? error = null;
        dialog.Loaded += (_, _) =>
        {
            try { exercise(); }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
            finally { if (dialog.IsVisible) dialog.Close(); }
        };
        var result = dialog.ShowDialog();
        error?.Throw();
        return result == true;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static T Find<T>(Window root, string key) where T : FrameworkElement =>
        Walk(root).OfType<T>().Single(x => AutomationProperties.GetAutomationId(x) == "Generation." + key);

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var item in Walk(child)) yield return item;
    }

    private static void SavePreview(Window dialog, string language)
    {
        var folder = Environment.GetEnvironmentVariable("LOPATA_GALLERY_PREVIEWS");
        if (string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        var root = (FrameworkElement)dialog.Content;
        var margin = root.Margin;
        var width = root.ActualWidth + margin.Left + margin.Right;
        var height = root.ActualHeight + margin.Top + margin.Bottom;
        var canvas = new DrawingVisual();
        using (var dc = canvas.RenderOpen())
        {
            dc.DrawRectangle(dialog.Background, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(margin.Left, margin.Top, root.ActualWidth, root.ActualHeight));
        }
        var image = new RenderTargetBitmap((int)Math.Ceiling(width * 2), (int)Math.Ceiling(height * 2), 192, 192, PixelFormats.Pbgra32);
        image.Render(canvas);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Create(Path.Combine(folder, $"custom-size-{language}.png"));
        encoder.Save(output);
    }
}
