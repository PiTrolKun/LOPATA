using AIHub.Controls;
using AIHub.Services;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SoundWorkshopThemeTests
{
    [TestMethod]
    public Task BothAxesFollowTheCurrentThemeAndKeepTheirPageCommands() => ScenarioNavigationTests.Sta(() =>
    {
        using var view = new SoundWorkshopView(key=>key,null,()=>{},_=>{});
        view.Shelf.Content = new Border { Height=2000 };
        view.Chains.Content = new Border { Width=2600, Height=48 };
        foreach (var (panel,thumb) in new[]{(Brushes.MidnightBlue,Brushes.LightGray),(Brushes.White,Brushes.DimGray)})
        {
            view.Resources["PanelBrush"]=panel;
            view.Resources["TextSecondaryBrush"]=thumb;
            view.Measure(new Size(1080,670));
            view.Arrange(new Rect(0,0,1080,670));
            view.UpdateLayout();
            Verify(view.Shelf,true,panel,thumb);
            Verify(view.Chains,false,panel,thumb);
        }
    });

    static void Verify(ScrollViewer viewer,bool vertical,Brush panel,Brush thumb)
    {
        var name=vertical ? "PART_VerticalScrollBar" : "PART_HorizontalScrollBar";
        var bar=(ScrollBar)viewer.Template.FindName(name,viewer);
        Assert.AreEqual(Visibility.Visible,bar.Visibility);
        Assert.IsTrue(bar.Maximum>0);
        var track=(Track)bar.Template.FindName("PART_Track",bar);
        Assert.AreEqual(vertical,track.IsDirectionReversed);
        Assert.AreEqual(vertical ? ScrollBar.PageUpCommand : ScrollBar.PageLeftCommand,track.DecreaseRepeatButton.Command);
        Assert.AreEqual(vertical ? ScrollBar.PageDownCommand : ScrollBar.PageRightCommand,track.IncreaseRepeatButton.Command);
        Assert.AreSame(panel,((Border)VisualTreeHelper.GetChild(bar,0)).Background);
        Assert.AreSame(thumb,((Border)VisualTreeHelper.GetChild(track.Thumb,0)).Background);
    }

    [TestMethod]
    public void EveryToolHasANameAndAUsageTipInBothLanguages()
    {
        foreach(string lang in new[]{"ru","en"})
        {
            var localizer=new LocalizationService();
            localizer.Load(lang);
            foreach(var tool in SoundTool.All)
                foreach(string suffix in new[]{"",".Help"})
                {
                    var key="SoundWorkshop."+tool.Id+suffix;
                    Assert.AreNotEqual(key,localizer.T(key),lang+" "+key);
                }
            Assert.AreEqual(12,localizer.T("SoundWorkshop.NoteNames").Split(' ').Length);
        }
    }
}
