using AIHub.Controls;
using AIHub.Services;
using System.Windows;

namespace AIHub;

public partial class MainWindow
{
    SoundWorkshopView? _soundWorkshop;
    bool _workshopFromMusic;

    internal void OpenSoundWorkshop(SoundWorkshopSource? source = null)
    {
        if (_soundWorkshop != null) return;
        _workshopFromMusic = MusicPage.Visibility == Visibility.Visible;
        var view = new SoundWorkshopView(L, source, () => CloseSoundWorkshop(true), path =>
        {
            CloseSoundWorkshop(false);
            PrepareScenarioNavigation(ScenarioNavigationCatalog.SongClip);
            OpenWorkshopSongClip(path);
        });
        _soundWorkshop = view;
        ScenarioNavigationPage.Visibility = MusicPage.Visibility = Visibility.Collapsed;
        System.Windows.Controls.Grid.SetRowSpan(view, 2);
        WorkStartPage.Children.Add(view);
        RefreshScenarioNavigationState();
    }

    void CloseSoundWorkshop(bool back)
    {
        if (_soundWorkshop is not { } view) return;
        _soundWorkshop = null;
        view.Dispose();
        WorkStartPage.Children.Remove(view);
        if (!back) return;
        if (_workshopFromMusic) MusicPage.Visibility = Visibility.Visible;
        else
        {
            ScenarioNavigationPage.Visibility = Visibility.Visible;
            ScenarioNavigationPage.ReturnFromScenario();
        }
        RefreshScenarioNavigationState();
    }
}
