namespace AIHub;

public partial class MainWindow
{
    internal async void OpenWorkshopSongClip(string path)
    {
        try { await OpenSongClip().ImportWorkshopSongAsync(path); }
        catch (Exception error) { StatusText.Text = error.Message; }
    }
}
