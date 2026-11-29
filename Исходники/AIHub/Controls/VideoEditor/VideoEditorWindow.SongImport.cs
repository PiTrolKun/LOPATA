using System.IO;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;

namespace AIHub.Controls.VideoEditor;

internal sealed partial class VideoEditorWindow
{
    private async Task ImportSongAsync(bool external)
    {
        if (_busy || ExternalSongImportWindow.Pick(this, _l, external) is not { } source) return;
        MusicTimedLyrics? timing;
        if (external)
        {
            if (ExternalSongImportWindow.Open(this, source, _l, _lifetime.Token) is not { } prepared) return;
            source = prepared.Path;
            timing = prepared.Timing;
        }
        else timing = await SongClipSourceMetadata.TryReadVerifiedAsync(source, _lifetime.Token);

        _busy = true;
        _localOperationCancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        try
        {
            using var audit = ComponentAudit.CaptureOperation();
            await VideoRuntime.PrepareAsync(MediaToken);
            var asset = await VideoImport.ReadAsync(source, VideoPreviewAssets.DirectoryFor(Project), MediaToken);
            if (asset.Kind != "audio") throw new InvalidDataException("VideoEditor.UnsupportedMedia");
            var at = _position;
            var title = Path.GetFileNameWithoutExtension(source);
            var subtitles = timing is null ? [] :
                CreateSongSubtitles(SongClipSourceMetadata.ConfirmedLines(timing), at, asset.Duration, asset.Id, title);
            _editing.Edit(p => { InsertSelectedMaterial(p, asset, at); p.Narration.AddRange(subtitles); });
            _dirty = true;
            await PrepareMediaAsync();
            await RefreshAsync();
            VideoProjectStore.Save(Project, VideoProjectStore.Recovery(Project.Id));
            UpdateTitle();
        }
        finally
        {
            _busy = false;
            _localOperationCancel.Dispose();
            _localOperationCancel = null;
            if (!_closed) await RefreshAsync();
        }
    }

    internal static NarrationSegment[] CreateSongSubtitles(IEnumerable<MusicPerformedLine> cues, double at, double duration, string id, string title) =>
        cues.Where(line => line.IsConfirmed && line.StartSeconds is { } start && line.EndSeconds is { } end &&
                end > start && start < duration)
            .Select(line => new NarrationSegment
            {
                Start = at + line.StartSeconds!.Value, End = at + Math.Min(line.EndSeconds!.Value, duration),
                Text = line.Text, Language = "und", SubtitleTrackId = id + "-song", SubtitleTitle = title
            }).ToArray();
}
