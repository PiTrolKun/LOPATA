using System.IO;
using AIHub.Models;

namespace AIHub.Services;

internal static class ExternalSongRecognition
{
    // A filename is a hint, never a reason to force the decoder language.
    internal static string? WhisperLanguage(ExternalSongRequest request)
    {
        var supplied = !string.IsNullOrWhiteSpace(request.Lyrics);
        var text = supplied ? request.Lyrics : Path.GetFileNameWithoutExtension(request.Source);
        if (!text.Any(ChineseSongTiming.IsHan)) return null;
        if (!supplied || text.Any(c => c is >= '\u3040' and <= '\u30ff' or >= '\uac00' and <= '\ud7af')
            || text.Count(ChineseSongTiming.IsHan) * 2 < text.Count(char.IsLetter)) return "auto";
        return "zh";
    }

    internal static async Task<MusicLyricsAlignmentResult> AnalyzeAsync(ExternalSongRequest request, string stagedWave,
        string folder, double duration, IProgress<string>? progress, CancellationToken token,
        Func<long, CancellationToken, Task>? confirmDownload = null)
    {
        if (request.UsesQwen)
            return await QwenSongTiming.AnalyzeAsync(request, stagedWave, folder, duration, progress, token, confirmDownload);
        var language = WhisperLanguage(request);
        if (language is not null)
        {
            var result = await Whisper(language, prepare: true);
            if (language == "zh" || result.Performance!.Entries.Length > 0) return result;
        }

        var original = await new MusicLyricsAlignmentService().AlignExternalAsync(stagedWave, request.Lyrics, folder, progress, token);
        if (language is not null || request.Lyrics.Length != 0 ||
            original.Performance!.Entries.Any(line => line.IsSpoken)) return original;

        // An untitled recording may still be Chinese. Do not fetch a second
        // recognizer for arbitrary instrumental tracks without a language hint.
        var available = new ComponentManager().GetStatus().Where(s => s.IsAvailable).Select(s => s.Entry.Id).ToHashSet();
        if (!MusicSourceLyrics.Components.All(available.Contains)) return original;
        var detected = await Whisper("auto", prepare: false);
        return detected.Performance!.Entries.Length > 0 ? detected : original;

        async Task<MusicLyricsAlignmentResult> Whisper(string mode, bool prepare)
        {
            using var audit = ComponentAudit.CaptureOperation();
            progress?.Report("ExternalSong.Components");
            await MusicSourceLyrics.PrepareAsync(prepare, null, token);
            var work = Directory.CreateDirectory(Path.Combine(folder, "whisper-" + Guid.NewGuid().ToString("N"))).FullName;
            var wave = Path.Combine(work, "audio.wav");
            try
            {
                await MusicAudioRuntime.Default.RunAsync(false, ["-nostdin", "-v", "error", "-n", "-i", stagedWave,
                    "-map", "0:a:0", "-map_metadata", "-1", "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", wave], token);
                progress?.Report("ExternalSong.Whisper");
                var json = await MusicSourceLyrics.TranscribeAsync(wave, Path.Combine(work, "alignment"), mode, token);
                progress?.Report("ExternalSong.Timing");
                var result = ChineseSongTiming.Read(json, request.Lyrics, duration, token);
                OwnedProcessRegistry.Log("external_song_alignment", "Music.LyricsAlignment.Whisper", detail: result.Diagnostics);
                return result;
            }
            finally { if (File.Exists(wave)) File.Delete(wave); }
        }
    }
}
