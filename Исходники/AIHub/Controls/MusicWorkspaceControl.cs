using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AIHub.Services;
using AIHub.Controls.Characters;
using AIHub.Services.Characters;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls;

public sealed class MusicWorkspaceControl : UserControl, IDisposable
{
    public MusicLyricsEditor Editor { get; } = new();
    public MusicWishesControl Wishes { get; } = new();
    public MusicTextActionsControl TextActions { get; }
    public MusicPlayerControl Player { get; }
    public MusicTracksControl Tracks { get; } = new();
    public MusicStatusControl Status { get; } = new();
    public MusicGenerationControl Generation { get; }
    public MusicGenerationSession Session { get; }
    public MusicProjectController Projects { get; }
    public MusicLyricsPlaybackController LyricsPlayback { get; }
    public MusicRhymeController Rhyme { get; }
    public MusicCoverController Covers { get; }
    public LyricLibraryController Library { get; }
    public MusicLoraController Lora { get; }
    public MusicAudioTaskController AudioTask { get; }
    public MusicMelodyController Melody { get; }
    public MusicScoreController Scores {get;}
    public MusicAceIdeaController AceIdeas {get;}
    internal MusicResingController Resing { get; }
    private bool _outputConfigured;
    private Func<string, string> _characterLocalize = key => key;
    private readonly Border _statusCard, _generationCard;
    private readonly MusicFlashHeader _flashHeader;
    private readonly TextBlock _experimentalBanner = new()
    {
        FontSize = 26, FontWeight = FontWeights.SemiBold, Foreground = System.Windows.Media.Brushes.Crimson,
        TextAlignment = TextAlignment.Center, Margin = new(0, 0, 0, 4), Visibility = Visibility.Collapsed
    };
    public MusicWorkspaceControl(MusicProjects? projects = null, MusicGenerationJobs? jobs = null, MusicOutputPreferences? outputPreferences = null,
        IMusicLyricsSynchronization? synchronizeLyrics = null, IMusicAudioPlayer? audioPlayer = null, MusicCoverStore? coverStore = null)
    {
        Player = audioPlayer is null ? new() : new(audioPlayer);
        Generation = new(outputPreferences);
        Generation.CharacterButton.Click += (_, _) =>
        {
            if (CharacterPickerWindow.Pick(Window.GetWindow(this), _characterLocalize) is not { } selection) return;
            var preferences = Wishes.State;
            CharacterSelection.ApplyPerformer(preferences, selection.Card);
            Wishes.ApplyPerformerChanges(preferences);
        };
        Wishes.PerformersEdited += (previous, current) =>
        {
            var lyrics = Editor.Lyrics;
            var updated = MusicTextEdits.RenamePerformerMarkers(lyrics, previous, current);
            if (lyrics != updated) Editor.Lyrics = updated;
        };
        AutomationProperties.SetAutomationId(this, "Music.Workspace");
        Services.VoiceNotifications.VoiceNotificationContext.Bind(this, () => Projects?.Current.Id);
        var grid = new Grid { Margin = new(8) };
        var editorWidth = new ColumnDefinition { Width = new(360), MinWidth = 250 };
        grid.ColumnDefinitions.Add(editorWidth);
        grid.ColumnDefinitions.Add(new() { Width = new(12) });
        grid.ColumnDefinitions.Add(new() { Width = new(140) });
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star), MinWidth = 220 });
        grid.ColumnDefinitions.Add(new() { Width = new(1.4, GridUnitType.Star), MinWidth = 330 });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = new(110) });
        grid.RowDefinitions.Add(new() { Height = new(190) });
        grid.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        Add(Card(Editor), 0, 0, 3);
        var divider = new Thumb { Cursor = System.Windows.Input.Cursors.SizeWE, Width = 10,
            VerticalAlignment = VerticalAlignment.Stretch, Opacity = .6 };
        divider.SetResourceReference(BackgroundProperty, "LineBrush");
        AutomationProperties.SetAutomationId(divider, "Music.EditorDivider");
        divider.DragDelta += (_, e) => editorWidth.Width = new(Math.Clamp(editorWidth.ActualWidth + e.HorizontalChange, 250, MaximumWidth()));
        grid.SizeChanged += (_, _) =>
        { if (grid.ActualWidth > 0) editorWidth.Width = new(Math.Clamp(editorWidth.Width.Value, 250, MaximumWidth())); };
        Add(divider, 1, 0, 3);
        Add(Card(Wishes), 2, 0, 3);
        _statusCard = Card(Status);
        Add(_statusCard, 3, 0, 1, 2);
        Add(Card(Player), 3, 1);
        var tracks = new Grid(); tracks.ColumnDefinitions.Add(new() { Width = new(54) }); tracks.ColumnDefinitions.Add(new());
        TextActions = new MusicTextActionsControl(Editor, () => Wishes.State.Performers);
        Projects = new(this, projects ?? MusicProjects.Default, jobs ?? MusicGenerationJobs.Default);
        Library = new(this);
        Editor.AttachHistory(Projects.History);
        var tools = new DockPanel(); DockPanel.SetDock(Projects.ManageButton, Dock.Bottom);
        tools.Children.Add(Projects.ManageButton); tools.Children.Add(TextActions);
        var textActions = Card(tools); tracks.Children.Add(textActions);
        var results = Card(Tracks); Grid.SetColumn(results, 1); tracks.Children.Add(results);
        Tracks.Selected += (track, play) => Player.Select(track, play);
        Tracks.FolderChanged += Player.ConfigureFolder;
        Player.PlaybackChanged += () => Tracks.SetPlaying(Player.IsPlaying);
        Add(tracks, 3, 2);
        _generationCard = Card(Generation);
        Add(_generationCard, 4, 1, 2);
        _flashHeader = new(this);
        var banner = new DockPanel();
        Grid.SetColumnSpan(banner, grid.ColumnDefinitions.Count);
        AutomationProperties.SetAutomationId(_experimentalBanner, "Music.Ftw.Experimental");
        banner.Children.Add(_flashHeader);
        banner.Children.Add(_experimentalBanner);
        grid.Children.Add(banner);
        Generation.OptionsChanged += RefreshExperimentalBanner;
        Player.TrackChanged += track => {
            Generation.Tuning.SetPerformedScoreSeed(track?.ScoreSeed);
            _flashHeader.Refresh();
        };
        RefreshExperimentalBanner();
        Content = grid;
        Session = new(this, jobs);
        LyricsPlayback = new(this, jobs ?? MusicGenerationJobs.Default, synchronizeLyrics);
        Rhyme = new(this);
        Covers = new(this, jobs ?? MusicGenerationJobs.Default, coverStore);
        Lora = new(this);
        AudioTask = new(this);
        Melody = new(this);
        Scores=new(this,jobs??MusicGenerationJobs.Default);
        AceIdeas=new(this,jobs??MusicGenerationJobs.Default);
        Resing = new(this, grid, jobs ?? MusicGenerationJobs.Default);
        double MaximumWidth() => Math.Max(250, grid.ActualWidth - 140 - 12 - 220 - 330);
        void Add(UIElement element, int column, int row, int rowSpan = 1, int columnSpan = 1)
        { Grid.SetColumn(element, column); Grid.SetRow(element, row + 1); Grid.SetRowSpan(element, rowSpan); Grid.SetColumnSpan(element, columnSpan); grid.Children.Add(element); }
    }
    public void Localize(Func<string, string> localize)
    {
        _characterLocalize = localize;
        _experimentalBanner.Text = localize("Music.Ftw.Badge");
        RefreshExperimentalBanner();
        _flashHeader.Localize(localize);
        Editor.Localize(localize);
        Wishes.Localize(localize);
        TextActions.Localize(localize);
        Library.Localize(localize);
        Player.Localize(localize);
        Tracks.Localize(localize);
        Status.Localize(localize);
        Generation.Localize(localize);
        Projects.Localize(localize);
        LyricsPlayback.Localize(localize);
        Rhyme.Localize(localize);
        Covers.Localize(localize);
        Lora.Localize(localize);
        AudioTask.Localize(localize);
        Melody.Localize(localize);
        Scores.Localize(localize);
        AceIdeas.Localize(localize);
        Resing.Localize(localize);
        var grid = (Grid)Content;
        var divider = (Thumb)grid.Children[1]; divider.ToolTip = localize("Music.Editor.Resize");
        AutomationProperties.SetName(divider, localize("Music.Editor.Resize"));
    }
    private void RefreshExperimentalBanner()
    {
        var ftw = MusicFtwCatalog.IsFtw(Generation.Variation);
        var hybrid = MusicHybridCatalog.IsHybrid(Generation.Variation);
        _flashHeader.Refresh();
        _experimentalBanner.ToolTip = _characterLocalize(hybrid ? "Music.Models.Hybrid.Title" : "Music.Ftw.Title");
        _experimentalBanner.Visibility = ftw || hybrid ? Visibility.Visible : Visibility.Collapsed;
        // FTW uses the full height of its column for the two tuning surfaces.
        Grid.SetColumnSpan(_statusCard, ftw ? 1 : 2);
        Grid.SetRow(_generationCard, ftw ? 1 : 2);
        Grid.SetRowSpan(_generationCard, ftw ? 3 : 2);
    }
    private static Border Card(UIElement child)
    {
        var border = new Border { Child = child, CornerRadius = new(12), BorderThickness = new(1), Margin = new(4) };
        border.SetResourceReference(BackgroundProperty, "PanelBrush"); border.SetResourceReference(Border.BorderBrushProperty, "LineBrush"); return border;
    }
    public void ConfigureOutput(string folder, Action<string> save)
    { if (_outputConfigured) return; _outputConfigured = true;
        Tracks.ConfigureFolder(folder, save); Player.ConfigureFolder(folder); Projects.RememberDefaults(); }
    public void ConfigureGeneration(string modelsRoot, Func<string, string> localize)
    { Lora.Configure(modelsRoot); Scores.Configure(modelsRoot); AceIdeas.Configure(modelsRoot); Session.Configure(modelsRoot, localize); LyricsPlayback.Configure(localize); }
    public void Dispose() { Resing.Dispose(); AceIdeas.Dispose(); Scores.Dispose(); Lora.Dispose(); Covers.Dispose(); Rhyme.Dispose(); LyricsPlayback.Dispose(); Session.Dispose(); Editor.Dispose(); Player.Dispose(); Status.Dispose(); }
}
