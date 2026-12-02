using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIHub.Controls.ThrowingGames;
using Button = System.Windows.Controls.Button;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameRoundTargetControlTests
{
    [STATestMethod]
    public void GenerateLoadsReturnedImageAndMarksDraftDirty()
    {
        var folder = Directory.CreateTempSubdirectory("lopata-target-graphics-");
        var image = Path.Combine(folder.FullName, "sample.png");
        try
        {
            var bitmap = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null,
                new[] { -65536, -16711936, -16776961, -1 }, 8);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(image)) encoder.Save(stream);

            string? prompt = null;
            var editor = new ThrowingGameRoundTargetControl(key => key, new(), (text, _) =>
            {
                prompt = text;
                return Task.FromResult(image);
            });
            var changed = false;
            editor.Changed += () => changed = true;
            var window = new Window { Content = editor, Width = 800, Height = 550, Left = -16000, Top = -16000, ShowInTaskbar = false, ShowActivated = false };
            try
            {
                window.Show();
                editor.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var button = FindButton(editor, ThrowingGameRoundTargetControl.Prefix + "Generate");
                Assert.IsNotNull(button);
                Assert.IsTrue(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                Assert.AreEqual(ThrowingGameRoundTargetControl.Prefix + "PromptDefault", prompt);
                Assert.AreEqual(image, editor.FaceImportPath);
                Assert.IsTrue(changed);
                Assert.IsFalse(editor.RestoreGeneratedImage(Path.Combine(folder.FullName, "older.png")));
                Assert.AreEqual(image, editor.FaceImportPath);
            }
            finally { window.Close(); }
        }
        finally
        {
            File.Delete(image);
            folder.Delete();
        }
    }

    private static Button? FindButton(DependencyObject root, string id)
    {
        if (root is Button button && AutomationProperties.GetAutomationId(button) == id) return button;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            if (FindButton(VisualTreeHelper.GetChild(root, index), id) is { } child) return child;
        return null;
    }
}
