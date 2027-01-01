using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class StandAppearanceTests
{
    internal static Window TestOwner([CallerFilePath] string source = "")
    {
        // Use the shell's XAML and theme function without constructing MainWindow or loading any user project.
        var shell = XDocument.Load(Path.Combine(Path.GetDirectoryName(source)!, "..", "AIHub", "MainWindow.xaml")).Root!;
        var dictionary = new XElement(shell.Name.Namespace + "ResourceDictionary",
            shell.Attributes().Where(a => a.IsNamespaceDeclaration),
            shell.Element(shell.Name.Namespace + "Window.Resources")!.Elements().Select(e => new XElement(e)));
        var owner = new Window
        {
            ShowInTaskbar = false, ShowActivated = false, Left = -20000, Top = -20000,
            WindowStartupLocation = WindowStartupLocation.Manual, Width = 100, Height = 100,
            FontFamily = new FontFamily((string)shell.Attribute("FontFamily")!),
            Resources = (ResourceDictionary)XamlReader.Parse(dictionary.ToString(SaveOptions.DisableFormatting))
        };
        MainWindow.ApplyShellColors(owner.Resources, true);
        return owner;
    }

    internal static T OffScreen<T>(T window) where T : Window
    {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Top = window.Left = -20000;
        window.Opacity = 0;
        return window;
    }

    [STATestMethod, DataRow("ru"), DataRow("en")]
    public void ShellBrushesSwitchWhileWindowStaysOpen(string language)
    {
        var labels = new LocalizationService();
        labels.Load(language);
        var owner = OffScreen(TestOwner());
        owner.Show();
        try
        {
            var dialog = OffScreen(new StandWindow(owner, labels.T, () => throw new AssertFailedException()));
            dialog.Show();
            var children = ScenarioNavigationTests.LogicalDescendants(dialog).ToArray();
            T Find<T>(string id) where T : DependencyObject => children.OfType<T>()
                .Single(x => AutomationProperties.GetAutomationId(x) == "Stand." + id);
            var search = Find<TextBox>("Search");
            var run = Find<Button>("Run");
            var header = children.OfType<TextBlock>().First(b => b.Text == labels.T("Stand.Heading"));
            foreach (var dark in new[] { true, false })
            {
                MainWindow.ApplyShellColors(owner.Resources, dark);
                dialog.ApplyTitleTheme();
                dialog.UpdateLayout();
                Assert.AreEqual(owner.Resources["WindowBackgroundBrush"], dialog.Background);
                Assert.AreEqual(owner.Resources["TextPrimaryBrush"], header.Foreground);
                Assert.AreEqual(owner.Resources["SecondaryButtonBackgroundBrush"], search.Background);
                Assert.AreEqual(owner.Resources["TextPrimaryBrush"], search.CaretBrush);
                Assert.AreEqual(owner.Resources["PrimaryButtonStyle"], run.Style);
                Assert.AreEqual(dark, ((SolidColorBrush)dialog.Background).Color.R < 128);
                Assert.AreEqual(dark, ((SolidColorBrush)header.Foreground).Color.R > 128);
                Assert.IsTrue(header.ActualWidth > 100 && run.ActualWidth > 60);
                if (Environment.GetEnvironmentVariable("LOPATA_STAND_PREVIEW") is {Length: > 0} folder)
                {
                    var view = (FrameworkElement)dialog.Content;
                    var image = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight),
                        96, 96, PixelFormats.Pbgra32);
                    var drawing = new DrawingVisual();
                    using (var ctx = drawing.RenderOpen())
                    {
                        var rect = new Rect(view.RenderSize);
                        ctx.DrawRectangle(dialog.Background, null, rect);
                        ctx.DrawRectangle(new VisualBrush(view), null, rect);
                    }
                    image.Render(drawing);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    Directory.CreateDirectory(folder);
                    using var file = File.Create(Path.Combine(folder, $"{language}-{(dark ? "dark" : "light")}.png"));
                    encoder.Save(file);
                }
            }
            dialog.Close();
        }
        finally { owner.Close(); }
    }
}
