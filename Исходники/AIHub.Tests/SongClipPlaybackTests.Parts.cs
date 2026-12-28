using System.IO;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Tests;

public sealed partial class SongClipPlaybackTests
{
    private static async Task<SongClipCreditsWindow> EditCreditsAsync(Fixture f)
    {
        _ = f.Owner.Dispatcher.BeginInvoke(() => Click(f.Control, "Credits.Settings"));
        SongClipCreditsWindow? VisibleEditor() => f.Owner.OwnedWindows.OfType<SongClipCreditsWindow>()
            .FirstOrDefault(w => w.IsVisible);
        await UntilAsync(() => VisibleEditor() != null, "Credits editor did not open.");
        return VisibleEditor()!;
    }

    [TestMethod]
    public Task SongCreditsAreEditableBeforeTheFirstVideo() => WithFixture(async f =>
    {
        using var files = new VideoPreparationTests.TestFiles();
        var job = new MusicGenerationJobs(files.File("music")).Create(files.Root, files.Root, "Проба", 1, 30, "rock", "[Verse]\nТолько тест");
        var tags = new Dictionary<string, string>(MusicSongMetadata.Create(job, job.Variants[0], 0)) { ["artist"] = "Голос Теста" };
        string file = files.File("generated.wav");
        SongClipV21Signal.WriteWav(file);
        await AudioMetadataWriter.AttachAsync(file, MusicAudioFormat.Wav, tags, [], default);
        var project = await SongClipImport.AddSongAsync(f.Store, new(), file, default);
        f.Store.Save(project);
        f.Control.OpenProject(project.Id);
        Assert.AreEqual(0, f.Results.Items.Count);
        var editor = await EditCreditsAsync(f);
        try
        {
            var artist = Find<TextBox>(editor, "SongClip.Credits.Artists");
            var song = Find<TextBox>(editor, "SongClip.Credits.SongInfo");
            StringAssert.Contains(artist.Text, "Голос Теста");
            StringAssert.Contains(song.Text, "Песня создана в");
            StringAssert.Contains(song.Text, tags["LOPATA_MODEL"]);
            artist.Text = "Ручная правка";
            Click(editor, "Credits.Save");
        }
        finally { if (editor.IsVisible) editor.Close(); }
        await UntilAsync(() => f.Store.Load(project.Id).Credits != null, "Draft was not saved.");
        f.Control.OpenProject(f.OtherProject.Id);
        project = f.Store.Load(project.Id);
        Assert.IsNull(project.Credits!.Song, "An untouched section should remain automatic.");
        await AddShortClip(f, project);
        f.Control.OpenProject(project.Id);
        editor = await EditCreditsAsync(f);
        try
        {
            Assert.AreEqual("Ручная правка", Find<TextBox>(editor, "SongClip.Credits.Artists").Text);
            StringAssert.Contains(Find<TextBox>(editor, "SongClip.Credits.SongInfo").Text, tags["LOPATA_MODEL"]);
        }
        finally { editor.Close(); }
    });

    [TestMethod]
    public Task ConvertedSongRetainsTheOriginalCreditsAsAutomaticBeforeVideo() => WithFixture(async f =>
    {
        using var files = new VideoPreparationTests.TestFiles();
        var original = files.File("source.wav");
        var prepared = files.File("prepared.wav");
        SongClipV21Signal.WriteWav(original);
        var tags = new Dictionary<string, string>
        {
            ["artist"] = "Алиса", ["album_artist"] = "Квартет", ["composer"] = "Композитор Теста",
            ["LOPATA_MODEL"] = "Music Test", ["LOPATA_JOB"] = "private-job-id"
        };
        await AudioMetadataWriter.AttachAsync(original, MusicAudioFormat.Wav, tags, [], default);
        await VideoRuntime.PrepareAsync(default);
        await VideoRuntime.RunAsync(false, ["-nostdin", "-v", "error", "-i", original, "-map", "0:a:0", "-vn",
            "-map_metadata", "0", "-ar", "48000", "-ac", "2", "-c:a", "pcm_s16le", prepared], default);
        var project = await SongClipImport.AddSongAsync(f.Store, new(), prepared, default);
        var localization = new LocalizationService();
        localization.Load("ru");
        await CreditMetadata.RememberExternalSongAsync(project, original, localization.T, default);
        f.Store.Save(project);
        File.Delete(original);
        f.Control.OpenProject(project.Id);
        var editor = await EditCreditsAsync(f);
        try
        {
            var artist = Find<TextBox>(editor, "SongClip.Credits.Artists").Text;
            var song = Find<TextBox>(editor, "SongClip.Credits.SongInfo").Text;
            StringAssert.Contains(artist, "Алиса");
            StringAssert.Contains(artist, "Квартет");
            StringAssert.Contains(song, "Композитор Теста");
            StringAssert.Contains(song, "Music Test");
            Assert.IsFalse(song.Contains("private-job-id"));
            Click(editor, "Credits.Save");
        }
        finally { if (editor.IsVisible) editor.Close(); }
        await UntilAsync(() => f.Store.Load(project.Id).Credits?.Defaults != null, "Credits were not saved.");
        var saved = f.Store.Load(project.Id).Credits!.Portable();
        Assert.IsNull(saved.Song);
        Assert.IsNull(saved.Artists);
        var metadata = await CreditMetadata.ReadAsync(prepared, null, new(), localization.T, default);
        StringAssert.Contains(metadata.Text.Apply(saved, null).Artists, "Квартет");
        Assert.AreEqual("", metadata.Text.Apply(saved with { Artists = "" }, null).Artists);
    });

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task PreviewPlaysTheOriginalBetweenSeparateParts(bool opening) => WithFixture(async f =>
    {
        var project = await SongClipImport.AddSongAsync(f.Store, new(), f.FirstPath, default);
        project.IntroEnabled = project.IntroAge18 = opening;
        project.Credits = new SongClipCredits(true, 200, "Тест", "", new CreditDetails("", ""));
        var original = await AddShortClip(f, project);
        f.Control.OpenProject(project.Id);
        f.Results.SelectedIndex = 0;
        var media = f.Preview;
        media.Volume = 0;
        Click(f.Control, "Play");
        if (opening)
        {
            await WaitForPlaybackAsync(media);
            Assert.AreNotEqual(original, media.Source?.LocalPath);
            // WPF can round NaturalDuration to whole seconds. Check the stream itself.
            using var openingData = await VideoRuntime.ProbeAsync(media.Source!.LocalPath, default);
            var duration = openingData.RootElement.GetProperty("format").GetProperty("duration").GetString();
            Assert.AreEqual(9.21, double.Parse(duration!, System.Globalization.CultureInfo.InvariantCulture), .08);
            media.Position = TimeSpan.FromSeconds(8.65);
            await UntilAsync(() => media.Source?.LocalPath == original, "The original clip did not follow the intro.");
        }
        else Assert.AreEqual(original, media.Source?.LocalPath, "The original should play without waiting for credits.");
        await UntilAsync(() => media.Source != null && media.Source.LocalPath != original, "Missing end credits.");
        await WaitForPlaybackAsync(media);
        Assert.IsTrue(media.NaturalDuration.TimeSpan.TotalSeconds < 5);
        var ending = media.Source!;
        f.Control.OpenProject(f.OtherProject.Id);
        AssertReleased(media);
        Assert.IsTrue(File.Exists(original));
        await UntilAsync(() => !File.Exists(ending.LocalPath), "Generated credits were not released.");
    });

    private static async Task<string> AddShortClip(Fixture f, SongClipProject project)
    {
        const string relative = "results/original.mp4";
        string file = f.Store.Resolve(project.Id, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await VideoRuntime.PrepareAsync(default);
        await VideoRuntime.RunAsync(false, ["-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=c=blue:s=640x360:r=24:d=1",
            "-i", f.FirstPath, "-t", "1", "-c:v", "libopenh264", "-b:v", "2000000", "-c:a", "aac", "-ac", "2", "-ar", "48000", file], default);
        project.Results.Add(new(Guid.NewGuid().ToString("N"), relative, "glitchframe", 1, DateTimeOffset.UtcNow));
        f.Store.Save(project);
        return file;
    }
}
