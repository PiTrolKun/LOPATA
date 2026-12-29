using System.Windows;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub;

public partial class MainWindow
{
    private void ConfigureSongClip(SongClipControl control)
    {
        control.Configure(L,_storageSettings.Models.Locations.Select(l=>l.Path).FirstOrDefault(p=>!string.IsNullOrWhiteSpace(p))??"",_appSettings.ModelDownloads?.MaximumParallelConnections??0);
        control.EditorRequested -= SongClipEditor;
        control.EditorRequested += SongClipEditor;
    }
    private async void SongClipEditor(string file, MusicPerformedLine[]? cues)
    {
        try { OpenVideoEditorUtility();if(_videoEditor is not null)await _videoEditor.ImportGeneratedAsync(file,cues); }
        catch(Exception error){StatusText.Text=error.Message;}
    }
    internal void ReturnToSongClip()
    {
        RestoreFromTray();
        OpenSongClip();
    }

    private SongClipControl OpenSongClip()
    {
        ShowBackgroundScenarioPage(WorkStartPage);
        foreach(var page in new FrameworkElement[]{FinancialPage,CapturePage,GenerationPage,ImageUtilityPage,MusicPage,VectorPage,RagBooksPageHost})page.Visibility=Visibility.Collapsed;
        ScenarioNavigationPage.Visibility=Visibility.Visible;
        if(!ScenarioNavigationPage.IsSongClip)ScenarioNavigationPage.OpenScenario(ScenarioNavigationCatalog.SongClip);
        var control=ScenarioNavigationPage.SongClip!;ConfigureSongClip(control);return control;
    }
    private Task ResumeSongClipAsync(BackgroundOperationState state, CancellationToken token)
    {
        if (SongClipAttemptRetirement.RetiredAttempt(state) is not null)
        {
            SongClipAttemptRetirement.StopQueued(_backgroundOperations!, new SongClipStore());
            return Task.CompletedTask;
        }
        return OpenSongClip().ResumeAsync(state, token);
    }

    private void RegisterSongClipBackgroundOperations()
    {
        _backgroundOperations!.Register(SongClipAttempt.Kind,ResumeSongClipAsync);
        _backgroundOperations.Register(H3MusicRunner.Kind,ResumeSongClipAsync);
        _backgroundOperations.Register(SongClipScreenwriter.Kind,(state,token)=>OpenSongClip().ResumeScreenwriterAsync(state,token));
        _backgroundOperations.Register(LightProDraft.Kind,(state,token)=>OpenSongClip().ResumeLightProAsync(state, token));
        _backgroundOperations.Register(SongClipReferenceVisionJob.Kind,
            (state, token) => OpenSongClip().ResumeDirectionVisionAsync(state, token));
        _backgroundOperations.Register(InfiniteTalkRunner.Kind,ResumeSongClipAsync);
    }
}
