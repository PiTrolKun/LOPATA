using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIHub.Controls.VideoEditor;
using AIHub.Services;
using AIHub.Services.VideoEditor;
using Point = System.Windows.Point;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class VideoMontageTimelineTests
{
    [TestMethod]
    public Task NewTrackDropShowsBothRowsAndKeepsOneUndo() => OnTimeline((timeline, editing) =>
    {
        var project = editing.Project;
        var originalVideo = project.Tracks[0].Id;
        var originalAudio = project.Tracks[1].Id;
        var video = project.Tracks[0].Clips[0];
        var audio = project.Tracks[1].Clips[0];
        var subtitle = project.Narration[0];
        var anchor = new VideoItemId(video.Id);
        timeline.SelectItems([anchor]);
        var start = Center(timeline, anchor);
        var drop = new Point(start.X, 32);
        SaveShot(timeline, "move-before");

        timeline.SelectionDown(start, ModifierKeys.None);
        timeline.SelectionMove(drop);
        Assert.HasCount(2, project.Tracks, "The preview must not create real rows.");
        Assert.IsFalse(editing.CanUndo, "Previewing is not a history action.");
        Assert.IsTrue(timeline.Height > 300, "Both new rows must be visible while dragging a linked pair.");
        SaveShot(timeline, "move-preview");
        timeline.SelectionUp(drop);

        Assert.HasCount(4, project.Tracks);
        Assert.AreEqual(video.Id, project.Tracks[0].Clips.Single().Id);
        var newAudio = project.Tracks.Single(track => track.Id != originalAudio && track.Kind == "audio");
        Assert.IsTrue(project.Tracks.IndexOf(newAudio) < project.Tracks.FindIndex(track => track.Id == originalAudio));
        Assert.AreEqual(audio.Id, newAudio.Clips.Single().Id);
        Assert.AreEqual(video.LinkId, audio.LinkId);
        Assert.AreEqual(2d, video.Start);
        Assert.AreEqual(2d, audio.Start);
        Assert.AreEqual(2d, video.SourceIn);
        Assert.AreEqual(2d, VideoSubtitles.Cues(project).Single(cue => cue.Id == subtitle.Id).Start);
        Assert.IsNull(subtitle.SubtitleStart);
        Assert.AreEqual(project.Tracks[0].Id, timeline.SelectedTrack);
        SaveShot(timeline, "move-after");
        SaveReload(project, video.Id, audio.Id);

        editing.Undo();
        Assert.HasCount(2, editing.Project.Tracks);
        Assert.AreEqual(video.Id, editing.Project.Tracks.Single(track => track.Id == originalVideo).Clips[0].Id);
        Assert.IsFalse(editing.CanUndo, "A new lane and both transfers must be undone together.");
        editing.Redo();
        Assert.HasCount(4, editing.Project.Tracks);
        Assert.AreEqual(video.Id, editing.Project.Tracks[0].Clips.Single().Id);
    });

    [TestMethod]
    public Task ExistingLockedIncompatibleAndCancelledTargetsKeepTheSelectionAndProjectConsistent() =>
        OnTimeline((timeline, editing) =>
        {
            var project = editing.Project;
            var video = project.Tracks[0].Clips[0]; var other = project.Tracks[0].Clips[1];
            var audio = project.Tracks[1].Clips[0];
            var allowed = new VideoTrack { Name = "Видео 2" };
            var locked = new VideoTrack { Name = "Видео 3", Locked = true };
            project.Tracks.AddRange([allowed, locked]);
            timeline.Refresh();
            var anchor = new VideoItemId(video.Id);
            timeline.SelectItems([anchor, new(other.Id)], anchor);
            var start = Center(timeline, anchor);

            Drag(timeline, start, new Point(50, 30 + 65 + 30));
            var rejected = new Point(start.X + 55, 30 + 3 * 65 + 30);
            timeline.SelectionDown(start, ModifierKeys.None);
            timeline.SelectionMove(rejected);
            SaveShot(timeline, "move-rejected");
            timeline.SelectionUp(rejected);
            Assert.IsFalse(editing.CanUndo, "A rejected drop must not move any clip horizontally.");
            Assert.AreEqual(2d, video.Start);
            Assert.AreEqual(10d, other.Start);
            Assert.AreEqual(2d, audio.Start);

            timeline.SelectionDown(start, ModifierKeys.None);
            timeline.SelectionMove(new Point(start.X, 32));
            Assert.IsTrue(timeline.CancelTrackGesture());
            Assert.HasCount(4, project.Tracks);
            Assert.IsFalse(editing.CanUndo);
            Assert.IsTrue(timeline.Selection.Contains(new(other.Id)));

            Drag(timeline, start, new Point(start.X + 55, 30 + 2 * 65 + 30));
            CollectionAssert.AreEqual(new[] { video.Id, other.Id }, allowed.Clips.Select(clip => clip.Id).ToArray());
            Assert.AreEqual(3d, video.Start);
            Assert.AreEqual(11d, other.Start);
            Assert.AreEqual(3d, audio.Start);
            Assert.IsTrue(project.Tracks[1].Clips.Contains(audio));
        });

    [TestMethod]
    public Task DropInBlankAreaCreatesAudioAndSubtitleRowsWithoutChangingTiming() => OnTimeline((timeline, editing) =>
    {
        var project = editing.Project;
        timeline.SynchronizeSelection = false;
        timeline.Refresh();
        var audio = project.Tracks[1].Clips[0];
        audio.LinkId = project.Tracks[0].Clips[0].LinkId = null;
        var audioItem = new VideoItemId(audio.Id);
        var from = Center(timeline, audioItem);
        Drag(timeline, from, new Point(from.X, timeline.ActualHeight - 12));
        Assert.HasCount(3, project.Tracks);
        Assert.AreEqual(audio.Id, project.Tracks.First(track => track.Kind == "audio").Clips.Single().Id);
        Assert.AreEqual(2d, audio.Start);
        Assert.AreEqual(2d, project.Tracks[0].Clips[0].Start);
        Assert.HasCount(1, project.Narration.Select(VideoSubtitles.RowKey).Distinct().ToArray());

        var subtitle = project.Narration[0];
        var trackId = subtitle.SubtitleTrackId;
        var cueItem = new VideoItemId(subtitle.Id, true);
        var cueFrom = Center(timeline, cueItem);
        var target = new Point(cueFrom.X, timeline.ActualHeight - 10);
        timeline.SelectionDown(cueFrom, ModifierKeys.None);
        timeline.SelectionMove(target);
        SaveShot(timeline, "subtitle-new-row-preview");
        Assert.AreEqual(trackId, subtitle.SubtitleTrackId);
        timeline.SelectionUp(target);
        Assert.AreNotEqual(trackId, subtitle.SubtitleTrackId);
        Assert.AreEqual("ru", subtitle.Language);
        Assert.AreEqual(2d, VideoSubtitles.Cues(project).Single(cue => cue.Id == subtitle.Id).Start);
        Assert.HasCount(2, project.Narration.Select(VideoSubtitles.RowKey).Distinct().ToArray());
        SaveShot(timeline, "subtitle-new-row-applied");

        var path = Path.Combine(Path.GetTempPath(), "lopata-subtitle-move-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            VideoProjectStore.Save(project, path);
            Assert.AreEqual(subtitle.SubtitleTrackId, VideoProjectStore.Load(path).Narration.Single(cue => cue.Id == subtitle.Id).SubtitleTrackId);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
        editing.Undo();
        Assert.AreEqual(trackId, editing.Project.Narration.Single(cue => cue.Id == subtitle.Id).SubtitleTrackId);
        Assert.HasCount(3, editing.Project.Tracks);
    });

    [TestMethod]
    public void TrimToCursorKeepsLinkedClipsAndCaptionInOneUndo()
    {
        var p = VideoSelectionTests.Fixture();
        var editing = new VideoEditing(p);
        var video = p.Tracks[0].Clips[0];
        var audio = p.Tracks[1].Clips[0];
        var cue = p.Narration[0];
        VideoItemId[] selection = [new(video.Id), new(cue.Id, true)];
        editing.Edit(project => VideoSelectionEditing.TrimAtCursor(project, selection, 3, true));
        Assert.AreEqual(3d, video.Start);
        Assert.AreEqual(3d, audio.Start);
        Assert.AreEqual(3d, video.SourceIn);
        Assert.AreEqual(3d, VideoSubtitles.Cues(p).Single(n => n.Id == cue.Id).Start);
        Assert.AreEqual(video.LinkId, audio.LinkId);
        editing.Undo();
        Assert.AreEqual(2d, editing.Project.Tracks[0].Clips[0].Start);
        Assert.IsNull(editing.Project.Narration[0].SubtitleStart);
        Assert.IsFalse(editing.CanUndo);
    }

    [TestMethod]
    public void SeriesAndMultiRowSelectionResolveDifferentTrackTransfers()
    {
        var project = VideoSelectionTests.Fixture();
        var anchor = new VideoItemId(project.Tracks[0].Clips[0].Id);
        project.Tracks[0].Clips[0].SeriesNumbers = [21];
        project.Tracks[1].Clips[0].SeriesNumbers = [21];
        project.Narration[0].SeriesNumbers = [21];
        project.SelectBySeries = true;
        var upper = new VideoTrack { Name = "Other video" };
        project.Tracks.Insert(0, upper);
        var items = VideoSeries.Expand(project, [anchor]);
        var trackMove = VideoTrackMoves.Plan(project, items, anchor, upper.Id, false);
        Assert.IsNull(trackMove.Error);
        Assert.HasCount(1, trackMove.Transfers);
        Assert.AreEqual(upper.Id, trackMove.Transfers[0].TargetId);
        VideoTrackMoves.Apply(project, items, anchor, 0, upper.Id, false, kind => kind);
        Assert.AreEqual(anchor.Id, upper.Clips.Single().Id);
        Assert.AreEqual(2d, upper.Clips.Single().Start);

        project.SelectBySeries = false;
        VideoItemId[] group = [anchor, new(project.Tracks[1].Clips[0].Id)];
        var overflow = VideoTrackMoves.Plan(project, group, anchor, project.Tracks[1].Id, false);
        Assert.AreEqual("MoveGroupOutside", overflow.Error);
    }

    [TestMethod]
    public Task CornerDragPreviewsLinkedFadeAndAppliesItWithOneUndo() => OnTimeline((timeline, editing) =>
    {
        var project = editing.Project;
        var video = project.Tracks[0].Clips[0];
        var audio = project.Tracks[1].Clips[0];
        var videoItem = new VideoItemId(video.Id);
        timeline.SelectItems([videoItem]);
        var bounds = timeline.Blocks().Single(block => block.Item == videoItem).Bounds;
        var right = new Point(bounds.Right - 6, bounds.Top + 8);
        var oneSecond = right - new Vector(timeline.Zoom, 0);
        VideoClipEnvelope[] lastPreview = [];
        timeline.EnvelopePreviewChanged += values => lastPreview = values;

        SaveShot(timeline, "fade-before");
        timeline.SelectionDown(right, ModifierKeys.None);
        timeline.SelectionMove(oneSecond);
        CollectionAssert.AreEquivalent(new[] { video.Id, audio.Id }, lastPreview.Select(value => value.Id).ToArray());
        Assert.IsTrue(lastPreview.All(value => value.FadeOut == 1));
        Assert.AreEqual(0d, video.FadeOut);
        Assert.IsFalse(editing.CanUndo);
        SaveShot(timeline, "fade-linked-preview");
        timeline.SelectionUp(oneSecond);
        Assert.AreEqual(1d, video.FadeOut);
        Assert.AreEqual(1d, audio.FadeOut);
        Assert.AreEqual(4d, video.Duration);
        Assert.AreEqual(2d, video.Start);
        Assert.HasCount(0, lastPreview);
        SaveReload(project, video.Id, audio.Id);

        editing.Undo();
        Assert.AreEqual(0d, editing.Project.Tracks[0].Clips[0].FadeOut);
        Assert.AreEqual(0d, editing.Project.Tracks[1].Clips[0].FadeOut);
        Assert.IsFalse(editing.CanUndo);
        editing.Redo();
        Assert.AreEqual(1d, editing.Project.Tracks[1].Clips[0].FadeOut);
    });

    [TestMethod]
    public Task DetachedFadeAndLevelAreIndependentAndEscapeDiscardsLivePreview() => OnTimeline((timeline, editing) =>
    {
        var project = editing.Project;
        var video = project.Tracks[0].Clips[0];
        var audio = project.Tracks[1].Clips[0];
        video.LinkId = audio.LinkId = null;
        timeline.SynchronizeSelection = false;
        timeline.Refresh();
        var videoItem = new VideoItemId(video.Id);
        timeline.SelectItems([videoItem]);
        var bounds = timeline.Blocks().Single(block => block.Item == videoItem).Bounds;
        var left = new Point(bounds.Left + 6, bounds.Top + 8);
        VideoClipEnvelope[] lastPreview = [];
        timeline.EnvelopePreviewChanged += values => lastPreview = values;
        timeline.SelectionDown(left, ModifierKeys.None);
        timeline.SelectionMove(left + new Vector(timeline.Zoom, 0));
        Assert.HasCount(1, lastPreview);
        Assert.AreEqual(video.Id, lastPreview.Single().Id);
        Assert.IsTrue(timeline.CancelTrackGesture());
        Assert.AreEqual(0d, video.FadeIn);
        Assert.HasCount(0, lastPreview);
        Assert.IsFalse(editing.CanUndo);

        Drag(timeline, left, left + new Vector(timeline.Zoom, 0));
        Assert.AreEqual(1d, video.FadeIn);
        Assert.AreEqual(0d, audio.FadeIn);
        SaveShot(timeline, "fade-detached");
        var level = new Point(bounds.Left + bounds.Width / 2, bounds.Top + 17);
        Drag(timeline, level, level + new Vector(0, (bounds.Height - 24) / 2));
        Assert.AreEqual(.5, video.Opacity);
        Assert.AreEqual(1d, audio.Volume);
        Assert.AreEqual(1d, video.FadeIn);
        SaveShot(timeline, "fade-level");
    });

    private static Point Center(VideoTimeline timeline, VideoItemId item)
    {
        var bounds = timeline.Blocks().Single(block => block.Item == item).Bounds;
        return new(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
    }

    private static void Drag(VideoTimeline timeline, Point from, Point to)
    {
        timeline.SelectionDown(from, ModifierKeys.None);
        timeline.SelectionMove(to);
        timeline.SelectionUp(to);
    }

    private static Task OnTimeline(Action<VideoTimeline, VideoEditing> verify)
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            Window? window = null;
            try
            {
                var localization = new LocalizationService(); localization.Load("ru");
                var editing = new VideoEditing(VideoSelectionTests.Fixture());
                // Render a real timeline while keeping desktop input out of the scripted gestures.
                var timeline = new VideoTimeline { Project = editing.Project, IsEnabled = false, IsHitTestVisible = false, Focusable = true, Snap = false,
                    MoveText = key => localization.T("VideoEditor." + key), SubtitleLabel = "Субтитры" };
                timeline.EditRequested += edit => { editing.Edit(edit); timeline.Project = editing.Project; timeline.Refresh(); };
                timeline.Refresh();
                var scroll = new System.Windows.Controls.ScrollViewer { Content = timeline };
                timeline.AttachViewport(scroll);
                timeline.SelectionPointer = _ => new Point(400, 180);
                window = new Window { Width = 1120, Height = 510, Content = scroll, ShowInTaskbar = false, ShowActivated = false };
                window.Show(); window.UpdateLayout();
                verify(timeline, editing);
                result.SetResult();
            }
            catch (Exception error) { result.SetException(error); }
            finally { window?.Close(); Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    private static void SaveShot(VideoTimeline timeline, string name)
    {
        var folder = Environment.GetEnvironmentVariable("LOPATA_VIDEO_MONTAGE_EVIDENCE");
        if (string.IsNullOrEmpty(folder)) return;
        Directory.CreateDirectory(folder);
        timeline.UpdateLayout();
        var bitmap = new RenderTargetBitmap(1050, 380, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(timeline);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(folder, name + ".png"));
        png.Save(output);
    }

    private static void SaveReload(VideoProject project, string videoId, string audioId)
    {
        var path = Path.Combine(Path.GetTempPath(), "lopata-montage-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            VideoProjectStore.Save(project, path);
            var reopened = VideoProjectStore.Load(path);
            var video = reopened.Tracks.SelectMany(track => track.Clips).Single(clip => clip.Id == videoId);
            var audio = reopened.Tracks.SelectMany(track => track.Clips).Single(clip => clip.Id == audioId);
            Assert.AreEqual(video.LinkId, audio.LinkId);
            Assert.AreEqual(video.Start, audio.Start);
            Assert.AreEqual(project.Tracks.SelectMany(track => track.Clips).Single(clip => clip.Id == videoId).FadeOut, video.FadeOut);
            Assert.AreEqual(project.Tracks.SelectMany(track => track.Clips).Single(clip => clip.Id == audioId).FadeOut, audio.FadeOut);
            Assert.AreEqual(project.Tracks[0].Id, reopened.Tracks[0].Id);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
