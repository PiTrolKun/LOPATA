using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Controls.ProfessionalImages;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImageCanvasZoomTests
{
    [STATestMethod]
    public void HandWheelZoomKeepsThePointerAnchorAndResetsToTheSelectedView()
    {
        var stand = Directory.CreateTempSubdirectory("LOPATA-CanvasZoom-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(stand.FullName, "projects"));
            var project = store.Create("Canvas wheel zoom", ProfessionalImageExecutor.Profiles[0]);
            store.Import(project, WriteSourceImage(stand.FullName));
            var view = new ProfessionalImageView(key => key, store: store);
            var zoom = Find<ComboBox>(view, "Zoom");
            var surface = Find<FrameworkElement>(view, "CanvasWorkSurface");
            var pan = Find<RadioButton>(view, "MousePan");
            pan.IsChecked = true;

            // Fit, pixel-accurate display and Fit with extra canvas margins.
            foreach (var mode in new[] { 0, 1, 2 })
            {
                zoom.SelectedIndex = mode;
                Arrange();
                var image = ScenarioNavigationTests.LogicalDescendants(view).OfType<Image>()
                    .Single(element => element.Source is BitmapSource);
                var initial = ImageBounds();
                var pointer = new Point(surface.ActualWidth * 0.48, surface.ActualHeight * 0.45);
                var anchorX = (pointer.X - initial.Left) / initial.Width;
                var anchorY = (pointer.Y - initial.Top) / initial.Height;

                Assert.IsTrue(view.ZoomCanvasAt(pointer, Mouse.MouseWheelDeltaForOneLine));
                Arrange();
                var increased = ImageBounds();
                Assert.AreEqual(initial.Width * 1.2, increased.Width, 1, $"Zoom mode {mode}.");
                Assert.AreEqual(pointer.X, increased.X + anchorX * increased.Width, 2, $"Horizontal anchor in zoom mode {mode}.");
                Assert.AreEqual(pointer.Y, increased.Y + anchorY * increased.Height, 2, $"Vertical anchor in zoom mode {mode}.");
                Assert.IsTrue(view.ZoomCanvasAt(pointer, -Mouse.MouseWheelDeltaForOneLine));
                Arrange();
                Assert.AreEqual(initial.Width, ImageBounds().Width, 1, $"Zoom-out in mode {mode}.");

                Assert.IsTrue(view.ZoomCanvasAt(pointer, Mouse.MouseWheelDeltaForOneLine));
                view.ResetCanvasWheelZoom();
                Arrange();
                var reset = ImageBounds();
                Assert.AreEqual(mode, zoom.SelectedIndex);
                Assert.AreEqual(initial.Left, reset.Left, 1, $"Horizontal reset in zoom mode {mode}.");
                Assert.AreEqual(initial.Top, reset.Top, 1, $"Vertical reset in zoom mode {mode}.");
                Assert.AreEqual(initial.Width, reset.Width, 1, $"Scale reset in zoom mode {mode}.");

                Rect ImageBounds() => image.TransformToAncestor(surface).TransformBounds(new Rect(image.RenderSize));
            }

            void Arrange()
            {
                view.Measure(new Size(1080, 720));
                view.Arrange(new Rect(0, 0, 1080, 720));
                view.UpdateLayout();
            }
        }
        finally { stand.Delete(recursive: true); }
    }

    private static T Find<T>(DependencyObject parent, string suffix) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(parent).OfType<T>()
            .Single(element => AutomationProperties.GetAutomationId(element) == "ProfessionalImage." + suffix);

    private static string WriteSourceImage(string directory)
    {
        const int width = 1100, height = 770;
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, new byte[width * height * 4], width * 4);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        var path = Path.Combine(directory, "source.png");
        using var output = File.Create(path);
        png.Save(output);
        return path;
    }
}
