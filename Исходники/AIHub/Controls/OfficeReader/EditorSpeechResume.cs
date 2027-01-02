using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.OfficeReader;
using Wpf = System.Windows.Controls;

namespace AIHub.Controls.OfficeReader;

internal static class EditorSpeechResume
{
    internal static bool Offer(ReaderSpeechSession session, Wpf.Button button, Func<string, string> localize,
        Func<ReaderSpeechRequest?, CancellationToken, Task> speak, Action<Task> track, Action<Exception> fail)
    {
        if (ApplicationBackgroundOperations.Current is not { } controller) return false;
        var saved = controller.StoppedFor(ReaderSpeechWork.Kind, session.Id);
        if (saved.Count == 0) return false;
        var menu = new Wpf.ContextMenu { PlacementTarget = button };
        var lifetime = session.Token;
        foreach (var state in saved)
        {
            var item = new Wpf.MenuItem { Header = $"{localize("EmergencyStop.Resume")} · {state.UpdatedUtc.LocalDateTime:g}",
                ToolTip = localize("EmergencyStop.ReaderResume"), IsEnabled = !controller.BlocksNewWork };
            item.Click += async (_, _) =>
            {
                if (lifetime.IsCancellationRequested) return;
                try
                {
                    if (state.Input.GetProperty("Session").GetString() != session.Id ||
                        state.Input.GetProperty("Request").Deserialize<ReaderSpeechRequest>() is not { } request ||
                        request.Id != state.Id) throw new InvalidDataException("Reader.Speech.Expired");
                    var work = controller.ResumeReaderAsync(state.Id, session.Id, ct => speak(request, ct), lifetime);
                    track(work);
                    await work;
                }
                catch (OperationCanceledException) { }
                catch (Exception error) { fail(error); }
            };
            menu.Items.Add(item);
        }
        var fresh = new Wpf.MenuItem { Header = localize("EmergencyStop.StartNew") };
        fresh.Click += (_, _) => { if (!lifetime.IsCancellationRequested) track(speak(null, default)); };
        menu.Items.Add(fresh);
        menu.IsOpen = true;
        return true;
    }

    internal static void Forget(ReaderSpeechSession? session)
    {
        if (session is null || ApplicationBackgroundOperations.Current is not { } controller) return;
        foreach (var job in controller.StoppedFor(ReaderSpeechWork.Kind, session.Id)) controller.DiscardPending(job.Id);
    }
}
