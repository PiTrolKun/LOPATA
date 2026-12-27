using System.ComponentModel;
using System.Windows;
using AIHub.Services.SongClip;

namespace AIHub.Controls;

internal sealed class SongClipLibraryCard(SongClipLibraryEntry entry, Func<string, string> localize) : INotifyPropertyChanged
{
    internal SongClipLibraryEntry Entry { get; } = entry;
    public bool CanEdit { get; init; } = true;
    public bool HasHistory { get; init; }
    public Visibility HistoryVisible => HasHistory ? Visibility.Visible : Visibility.Collapsed;
    public bool CanExportHistory => HasHistory && Entry.Status != ClipLibraryStatus.Running;
    public string HistoryLabel => L("History");
    public string HistoryHint => L(CanExportHistory ? "HistoryHint" : "RunningShare");
    public string HistoryId => "SongClip.Library.History." + Project.Id;
    internal SongClipProject Project => Entry.Project;
    internal SongClipStore.Footprint? Footprint { get; private set; }
    private string? _version;
    private bool _measured;
    public event PropertyChangedEventHandler? PropertyChanged;
    private string L(string key) => localize("SongClip.Library." + key);
    public string Name => string.IsNullOrWhiteSpace(Project.Name) ? localize("SongClip.Draft") : Project.Name;
    public string Status => L(Entry.Status.ToString());
    public string Date => Project.UpdatedUtc.ToLocalTime().ToString("g");
    public string Summary => string.Join(" · ", new[] { Name, Status, Date, Size, Generation, Note }.Where(x => x.Length > 0));
    public string Size => Footprint is { } value ? FormatSize(value.Bytes, localize) : _measured ? L("Unavailable") : "…";
    public string Note => Entry.LegacyExport ? L("OldExport") : Entry.Intermediate ? L("Intermediate") : "";
    public Visibility NoteVisible => Note.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public Visibility GenerationVisible => Generation.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public string Generation
    {
        get
        {
            if (Entry.Run is not { } run) return "";
            var engine = SongClipControl.EngineName(run.Model);
            if (run.Profile is { } profile && SongClipUltra.IsValid(profile))
                engine = SongClipUltra.Label(profile, run.Resolution, localize);
            else if (run.Model == H3MusicRunner.ModelId)
                engine += " · " + (run.Mode == SongClipDeno.Mode ? SongClipDeno.Title :
                    localize(SongClipModes.IsMontage(run.Mode) ? "SongClip.MontageMode" : "SongClip.ConnectedMode"));
            var data = new List<string> { run.StartedUtc.ToLocalTime().ToString("g"), engine,
                (run.Version ?? _version) is { } version ? L("App") + " " + version : L("OldVersion") };
            if (run.Computer is { Length: > 0 } host) data.Add(host);
            if (Entry.Result?.Seconds is > 0 and < 86400)
                data.Add(TimeSpan.FromSeconds(Entry.Result.Seconds).ToString(Entry.Result.Seconds < 3600 ? @"mm\:ss" : @"h\:mm\:ss"));
            return L("LastRun") + "  " + string.Join(" · ", data);
        }
    }

    public string AutomationId => "SongClip.Library.Project." + Project.Id;
    public string PinId => "SongClip.Library.Pin." + Project.Id;
    public string ShareId => "SongClip.Library.Share." + Project.Id;
    public string RemoveId => "SongClip.Library.Remove." + Project.Id;
    public string PinLabel => Project.Pinned ? L("Unpin") : localize("SongClip.Pin");
    public string Star => Project.Pinned ? "#F7B733" : "Transparent";
    public bool CanShare => Project.LibraryVersion == 1 && Entry.Status != ClipLibraryStatus.Running && Project.Song.Length > 0;
    public string ShareLabel => L("Share");
    public string ShareHint => L(Project.LibraryVersion != 1 ? "LegacyShare" : Project.Song.Length == 0 ? "MissingSong"
        : Entry.Status == ClipLibraryStatus.Running ? "RunningShare" : "Share");
    public string RemoveLabel => L(Project.Hidden ? "Restore" : "Remove");
    public string RemoveIcon => Project.Hidden ? "M9,2 L3,8 9,14 M3,8 L14,8 C23,8 23,21 14,21 L7,21"
        : "M3,6 L21,6 M9,6 L9,3 15,3 15,6 M5,6 L6,21 18,21 19,6 M10,10 L10,17 M14,10 L14,17";

    public string Symbol => Entry.Status switch
    {
        ClipLibraryStatus.Completed => "M2,15 L2,21 22,21 22,15 M12,2 L12,16 M6,10 L12,16 18,10",
        ClipLibraryStatus.Ready => "M2,12 L9,19 22,4",
        ClipLibraryStatus.Paused => "M4,3 L8,3 8,21 4,21 Z M16,3 L20,3 20,21 16,21 Z",
        ClipLibraryStatus.Stopped => "M4,4 L20,4 20,20 4,20 Z",
        ClipLibraryStatus.Failed => "M12,2 L23,21 1,21 Z M12,9 L12,14 M12,17 L12,18",
        ClipLibraryStatus.Running => "M5,2 L21,12 5,22 Z",
        _ => "M4,2 L14,2 20,8 20,22 4,22 Z M14,2 L14,8 20,8 M8,13 L16,13 M8,17 L14,17"
    };

    internal void Update(SongClipStore.Footprint? measure, string? version)
    {
        _measured = true;
        Footprint = measure;
        _version = version;
        Refresh();
    }

    internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    internal static string FormatSize(long bytes, Func<string, string> l)
    {
        double value = bytes;
        int n = 0;
        while (value >= 1024 && n < 4) { value /= 1024; n++; }
        return $"{value:0.##} " + l("SongClip.Library.Unit" + n);
    }
}
