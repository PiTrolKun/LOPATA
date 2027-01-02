using AIHub.Services;
using AIHub.Services.Diagnostics;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;

namespace AIHub;

internal sealed partial class StandWindow
{
    // Never use component IDs supplied by an old report. Only known test revisions
    // can open the desktop's consent dialog, and only on a separate button click.
    private static bool CanReviewTerms(StandResult result)
    {
        if (result.Status != "mismatch" ||
            StandService.Cases.FirstOrDefault(c => c.Code == result.Code) is not { } selected) return false;
        var required = result.Reason switch
        {
            "ClipLicense" => "CLIP-01@1",
            "audio.license" => "AUDIO-01@1",
            "character.license" => CharacterStand.Code,
            "fit.license" => CharacterFitStand.Code,
            "pose.license" => CharacterPoseStand.Code,
            "sketch.license" => CharacterSketchStand.Code,
            "contacts.license" => CharacterContactsStand.Code,
            _ => null
        };
        return required != null && StandService.Groups(selected).Any(test => test.Code == required);
    }

    private async Task ReviewTermsAsync(StandResult result, Button button)
    {
        if (_closed || _operation != null || _result != result || !CanReviewTerms(result)) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _operation = cancel;
        _message.Text = "";
        _work.Text = T("ReviewTerms");
        button.IsEnabled = false;
        UpdateActions();
        try
        {
            string[] ids = result.Reason switch
            {
                "character.license" => CharacterStand.LicenseIds(),
                "fit.license" or "pose.license" or "sketch.license" or "contacts.license" => CharacterStand.ViewportIds(),
                _ => [MusicAudioRuntime.ComponentId]
            };
            if (result.Reason == "ClipLicense")
            {
                var (root, connections) = _settings();
                ids = await Task.Run(() => ClipStand.LicenseIds(root, connections), cancel.Token);
            }
            cancel.Token.ThrowIfCancellationRequested();
            if (ComponentLicenseGate.ConfirmAsync is null) throw new InvalidOperationException();
            await ComponentLicenseGate.EnsureAsync(ids, cancel.Token);
            button.Visibility = System.Windows.Visibility.Collapsed;
            _message.Text = T("TermsAccepted");
        }
        catch (OperationCanceledException) { _message.Text = T("TermsCancelled"); }
        catch (Exception) { _message.Text = T("TermsError"); }
        finally
        {
            _operation = null;
            button.IsEnabled = true;
            if (!_closed) UpdateActions();
        }
    }
}
