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
        var player = (StackPanel)viewbox.Child;
        var surface = player.Children.OfType<Grid>().Single();
        var rack = player.Children.OfType<StackPanel>().Single();
        Assert.AreEqual("Shorts.Dice", AutomationProperties.GetAutomationId(rack.Children[0]));
        var roll = ((Panel)rack.Children[1]).Children.OfType<TextBox>().Single();
        Assert.AreEqual("Shorts.Roll", AutomationProperties.GetAutomationId(roll));
        Assert.IsTrue(roll.IsReadOnly);
        Assert.AreEqual("—", roll.Text);
        var editor = workspace.Children.OfType<ScrollViewer>().Single();

        Assert.AreEqual("Shorts.LivePreview", AutomationProperties.GetAutomationId(surface));
        Assert.AreEqual(9d / 16, surface.Width / surface.Height, .00001);
        Assert.IsTrue(surface.ClipToBounds);
        Assert.AreEqual(0, Grid.GetColumn(viewbox));
        Assert.AreEqual(1, Grid.GetColumn(editor));
        Assert.AreEqual(Visibility.Collapsed, surface.Children.OfType<Border>().Single().Visibility);
    });
}
