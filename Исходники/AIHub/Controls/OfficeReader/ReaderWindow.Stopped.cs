using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.OfficeReader;
using Wpf = System.Windows.Controls;

namespace AIHub.Controls.OfficeReader;

public sealed partial class ReaderWindow
{
    // Keep requests in the document session. Never replay a document's saved text in
    // another reader or after temporary fragment storage was closed.
    private readonly Dictionary<string, (ReaderDocument Document, Func<CancellationToken, Task> Work)> _readerRequests = [];

    private bool ShowStoppedReaderWork(ReaderSpeechSession? session, bool speech, Action startNew)
    {
        if (session is null || _closed || _document is null || ApplicationBackgroundOperations.Current is not { } controller) return false;
        var kind = speech ? ReaderSpeechWork.Kind : ReaderTranslationWork.Kind;
        var menu = new Wpf.ContextMenu { PlacementTarget = speech ? _speech : _translate };
        foreach (var state in controller.StoppedFor(kind, session.Id))
        {
            if (!_readerRequests.TryGetValue(state.Id, out var saved) || !ReferenceEquals(saved.Document, _document)) continue;
            var item = new Wpf.MenuItem { Header = $"{_l("EmergencyStop.Resume")} · {state.UpdatedUtc.LocalDateTime:g}",
                ToolTip = _l("EmergencyStop.ReaderResume"), IsEnabled = !controller.BlocksNewWork };
            item.Click += async (_, _) =>
            {
                if (_closed || _speaking || _translating || !ReferenceEquals(saved.Document, _document)
                    || session != (speech ? _speechSession : _translationSession)) return;
                try
                {
                    var task = controller.ResumeReaderAsync(state.Id, session.Id, saved.Work, session.Token);
                    if (speech) _speechTask = task; else _translationTask = task;
                    await task;
                }
                catch (OperationCanceledException) { }
                catch (Exception error) { if (!_closed) _status.Text = _l(error.Message); }
            };
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) return false;
        var fresh = new Wpf.MenuItem { Header = _l("EmergencyStop.StartNew") };
        fresh.Click += (_, _) => startNew();
        menu.Items.Add(fresh);
        menu.IsOpen = true;
        return true;
    }

    private void ForgetReaderWork(ReaderSpeechSession? session, string kind)
    {
        if (session is null || ApplicationBackgroundOperations.Current is not { } controller) return;
        foreach (var saved in controller.StoppedFor(kind, session.Id))
        {
            _readerRequests.Remove(saved.Id);
            controller.DiscardPending(saved.Id);
        }
    }
}
