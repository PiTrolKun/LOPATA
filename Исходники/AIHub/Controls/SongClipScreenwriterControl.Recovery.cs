using System.Diagnostics;
using System.IO;
using System.Windows;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;

namespace AIHub.Controls;

internal sealed partial class SongClipScreenwriterControl
{
    private readonly Button _finish, _openReport;
    private string? _reportPath;
    private TaskCompletionSource? _settled;

    internal static string RejectedScene(SongClipReferenceIssue issue, int saved, Func<string, string> text)
    {
        string Photos(IEnumerable<int> numbers) => numbers.Any() ? string.Join(", ", numbers) : text("NoPictures");
        var missing = issue.Mentioned.Except(issue.Selected).ToArray();
        var reason = issue.Key switch
        {
            "MissingPerformer" or "HiddenPerformer" or "UnresolvedVisibility" => string.Format(text("Draft" + issue.Key), issue.Pictures),
            "UnlinkedPicture" => string.Format(text("DraftUnlinkedPicture"),
                missing.Length > 1 ? string.Join(", ", missing.Select(n => $"<Subject {n}>")) : issue.Marker,
                missing.Length > 1 ? Photos(missing) : issue.Pictures),
            "UnknownPicture" => string.Format(text("DraftUnknownPicture"), issue.Marker, Photos(issue.Available)),
            "MalformedSubject" => text("DraftMalformedSubject"),
            "VocalConflict" or "VocalUnlinked" or "VocalNoRoom" => string.Format(text(issue.Key), issue.Scene, issue.Pictures),
            "CastConflict" or "CastUnclear" or "CastCount" or "CastStyle" => text("DraftCast"),
            "InvalidPortrayal" => string.Format(text("DraftInvalidPortrayal"), issue.Marker, Photos(issue.Performers)),
            _ => text("DraftInvalid")
        };
        return string.Format(text("RejectedScene"), issue.Scene, reason, saved, saved + 1);
    }

    private string ChangedLinks(SongClipScriptVersion version, int scene)
    {
        var shots = version.CurrentPlan().Shots;
        var result = "";
        foreach (var next in new[] { scene, scene + 1 })
        {
            if (next < 2 || next > shots.Length || shots[next - 1].Transition != "fresh"
                || version.BasePlan!.Shots[next - 1].Transition == "fresh") continue;
            var before = shots[next - 2];
            var after = shots[next - 1];
            var reason = after.ReferenceIndices.Length >= SongClipReferences.MaximumCount ? T("CutCapacity")
                : before.PerformerVisible != after.PerformerVisible ? T("CutVisibility")
                : !before.ReferenceIndices.SequenceEqual(after.ReferenceIndices)
                    ? string.Format(T("CutPictures"), Photos(before), Photos(after)) : T("CutPortrayal");
            result += " " + string.Format(T("SeparateShot"), next - 1, next, reason);
            _script.History(version)?.Record(SongClipWriterJournal.Action.SeparateShot, shot: after, prior: before);
        }
        return result;

        string Photos(SongClipMontageShot shot) => shot.ReferenceIndices.Length == 0 ? T("NoPictures") : string.Join(", ", shot.ReferenceIndices);
    }

    private void ShowReport(Exception error)
    {
        if (SongClipRecovery.Attempts(error, _l) is { Length: > 0 } attempts)
        {
            _status.Text = attempts + _status.Text;
            Append(_userLog, _status.Text);
        }
        if (error.Data[VideoFailureReport.SavedPath] is not string path) return;
        if (path.Length == 0)
        {
            _status.Text += " " + T("ReportFailed");
            Append(_userLog, T("ReportFailed"));
            return;
        }
        _reportPath = path;
        _openReport.Visibility = Visibility.Visible;
        _openReport.ToolTip = path;
        Append(_userLog, string.Format(T("ReportSaved"), path));
    }

    private void OpenReport()
    {
        if (_reportPath is not { } path || !File.Exists(path)) { _status.Text = T("ReportMissing"); return; }
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
    }

    internal static bool CanLeaveJob(BackgroundOperationState job) =>
        job.Kind == SongClipScreenwriter.Kind && job.Phase is BackgroundOperationPhase.Waiting or BackgroundOperationPhase.Paused
        && ApplicationBackgroundOperations.Current?.HasLiveOperation(job.Id) != true;

    internal static void RemoveWaiting(BackgroundOperationState job)
    {
        var controller = ApplicationBackgroundOperations.Current;
        if (controller is null || !CanLeaveJob(job)) throw new InvalidOperationException("SongClip.OtherOperation");
        controller.DiscardPending(job.Id);
        if (controller.FindOperations(job.Kind, job.Project!).Any(state => state.Id == job.Id))
            throw new InvalidOperationException("SongClip.OtherOperation");
    }

    private async Task FinishAsync()
    {
        if (_busy || Operation is not { } job || !CanLeaveJob(job)) return;
        SetBusy(true);
        try
        {
            await ReleaseAsync();
            RemoveWaiting(job);
            if (job.Private != true && _script.State?.Selected is { } version)
                _script.History(version)?.Record(SongClipWriterJournal.Action.Finish, saved: version.Scenes.Count);
            _status.Text = T("StoppedDraft");
            Append(_userLog, _status.Text);
        }
        finally { SetBusy(false); }
    }

    internal async Task<bool> PrepareToLeaveAsync()
    {
        if (_busy && Operation is { Phase: BackgroundOperationPhase.Pausing or BackgroundOperationPhase.Paused or BackgroundOperationPhase.Waiting }
            && _settled is { Task.IsCompleted: false } completion)
        {
            _status.Text = T("Leaving");
            await completion.Task;
        }
        if (_busy || Operation is { } job && !CanLeaveJob(job))
        {
            _status.Text = T("PauseBeforeExit");
            return false;
        }
        if (HasUncommittedInput)
        {
            var answer = System.Windows.MessageBox.Show(Window.GetWindow(this), T("SaveBeforeExit"), T("Title"),
                MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return false;
            if (answer == MessageBoxResult.Yes)
            {
                if (StoryChanged) _script.SaveStory(_storyEditor!.Text, false);
                foreach (var (version, scene) in _drafts.Keys.ToArray())
                    SaveEdit(_script.State!.Versions.Single(v => v.Id == version), scene);
                if (HasUncommittedInput) return false;
            }
        }
        if (Operation is { } waiting && ApplicationBackgroundOperations.Current is { } controller)
            await controller.ParkScreenwriterAsync(_script.Attempt.ProjectId, waiting.Id, ReleaseAsync);
        if (_script.State?.Selected is { } current)
            _script.History(current)?.Record(SongClipWriterJournal.Action.Leave, saved: current.Scenes.Count);
        return true;
    }
}
