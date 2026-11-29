using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.Shorts;

namespace AIHub.Tests;

[TestClass]
public sealed class ShortsLivePreviewTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task PortraitPreviewStaysBesideTheScrollableEditor(bool fromSong) => ScenarioNavigationTests.Sta(() =>
    {
        using var files = new VideoPreparationTests.TestFiles();
        var localizer = new LocalizationService();
        localizer.Load("ru");
        var control = new ShortsControl(localizer.T, new(FromSong: fromSong), new ShortsProjects(files.File("shorts")));
        var workspace = (Grid)control.Content;
        var viewbox = workspace.Children.OfType<Viewbox>().Single();
        var surface = (Grid)viewbox.Child;
        var editor = workspace.Children.OfType<ScrollViewer>().Single();

        Assert.AreEqual("Shorts.LivePreview", AutomationProperties.GetAutomationId(surface));
        Assert.AreEqual(9d / 16, surface.Width / surface.Height, .00001);
        Assert.IsTrue(surface.ClipToBounds);
        Assert.AreEqual(0, Grid.GetColumn(viewbox));
        Assert.AreEqual(1, Grid.GetColumn(editor));
        Assert.AreEqual(Visibility.Collapsed, surface.Children.OfType<Border>().Single().Visibility);
    });
}
