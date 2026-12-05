using System.Globalization;
using AIHub.Models;

namespace AIHub.Services;

internal static class BackgroundWorkNotice
{
    internal const string Key = "Background.WorkBlocked";

    internal static bool IsConflict(string key) => key is Key
        or "Another background operation requires attention or is running."
        or "Another model operation is active."
        or "Resume or discard the pending operation first."
        or "Music.Poetry.OtherOperation" or "Music.Generation.OtherOperation"
        or "SongClip.OtherOperation" or "LyricVideo.OtherOperation" or "RagBooks.OtherOperation"
        or "Finance.Discussion.OtherOperation" or "ProfessionalImage.JobBusy"
        or "LetItOut.Busy" or "LetItOut.Preparation.Busy" or "Vector.Editor.Error.Busy" or "ChatSpeech.Busy"
        or "VideoEditor.Busy" or "Arcade.Busy" or "Music.Score.WaitPlans";

    internal static string Format(BackgroundOperationState? blocker, Func<string, string> localize)
    {
        if (blocker is null || string.IsNullOrWhiteSpace(blocker.Title)) return localize(Key);
        var key = blocker.RequiresDecision ? "Background.WorkBlocked.Decision"
            : blocker.Phase is BackgroundOperationPhase.Running or BackgroundOperationPhase.Pausing
                ? "Background.WorkBlocked.Running" : "Background.WorkBlocked.Waiting";
        return string.Format(CultureInfo.CurrentCulture, localize(key), blocker.Title);
    }
}
