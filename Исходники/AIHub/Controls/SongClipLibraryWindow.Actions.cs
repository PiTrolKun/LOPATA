using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace AIHub.Controls;

internal sealed partial class SongClipLibraryWindow
{
    private int Choose(string title, string message, params string[] choices)
    {
        var dialog = new Window { ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.Height };
        PromptDialogUi.Configure(dialog, this, title);
        ThemeTitle(dialog);
        dialog.MinWidth = 380; dialog.Width = 515; dialog.MinHeight = 0;
        var panel = new StackPanel { Margin = new(18) };
        dialog.Content = panel;
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new(4, 0, 4, 14) });
        int answer = -1;
        foreach (var key in choices)
        {
            var index = panel.Children.Count - 1;
            var button = new Button { Content = L(key), Margin = new(0, 3, 0, 3) };
            AutomationProperties.SetAutomationId(button, "SongClip.Library." + key);
            button.Click += (_, _) => { answer = index; dialog.Close(); };
            panel.Children.Add(button);
        }
        var cancel = new Button { Content = _localize("Common.Cancel"), IsCancel = true, IsDefault = true, Margin = new(0, 8, 0, 0) };
        panel.Children.Add(cancel);
        dialog.Loaded += (_, _) => cancel.Focus();
        dialog.ShowDialog();
        return answer;
    }

    private async void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (_browseOnly || sender is not Button { DataContext: SongClipLibraryCard card } || _transfer != null) return;
        if (card.Project.Hidden) { UpdateFlags(card, hidden: false); return; }
        SongClipStore.Footprint? footprint = null;
        var locked = card.Entry.Protected || SongClipLibraryEntry.Operation(card.Project.Id) != null;
        if (!locked)
        {
            try
            {
                await WithProgress("Checking", async token =>
                {
                    // Pinning, restoring or an autosave may have changed the document
                    // since the initial size scan. Confirm exactly this fresh file set.
                    var snapshot = await Task.Run(() =>
                    {
                        var project = _store.Load(card.Project.Id);
                        return _store.Measure(project, _store.IndexLibrary(token), token);
                    }, token);
                    token.ThrowIfCancellationRequested();
                    footprint = snapshot;
                });
                if (footprint == null || !IsVisible) return;
                locked = SongClipLibraryEntry.Operation(card.Project.Id) != null;
            }
            catch (Exception ex) when (SongClipStore.LibraryReadError(ex)) { footprint = null; }
            catch (Exception ex) { Failure(ex); return; }
        }
        var canRemove = !locked && footprint?.CanRemove == true;
        var reason = locked ? L("Protected") : !canRemove ? L("MeasureFirst") :
            string.Format(L("DeleteHint"), Size(footprint!.Bytes));
        var answer = Choose(L("Remove"), card.Name + "\n\n" + L("HideHint") + "\n\n" + reason,
            canRemove ? ["Hide", "Delete"] : ["Hide"]);
        if (answer == 0) { UpdateFlags(card, hidden: true); return; }
        if (answer != 1 || footprint == null || !canRemove || !_beforeDelete(card.Project.Id)) return;
        try
        {
            await WithProgress("Deleting", async _ =>
            {
                await Task.Run(() => _store.DeleteOwned(footprint));
                _sync(card.Project, true);
                _items.Remove(card);
                Filter();
                Notice.Text = L("Deleted");
            }, false);
        }
        catch (Exception ex) { Failure(ex, "DeleteFailed"); await Reload(); }
    }

    private async void ShareClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SongClipLibraryCard card } || !card.CanShare || _transfer != null) return;
        try
        {
            await WithProgress("Checking", async token =>
            {
                if (SongClipLibraryEntry.Writing(card.Project.Id)) { Notice.Text = L("RunningShare"); return; }
                var project = _store.Load(card.Project.Id);
                var estimate = await _archive.EstimateAsync(project, token);
                token.ThrowIfCancellationRequested();
                var message = project.Name + "\n\n" + string.Format(L("ShareHint"), Size(estimate.ProjectBytes));
                message += "\n" + L(estimate.HasScenes ? "IncludesScript" : "NoScript");
                if (estimate.CanResume) message += "\n\n" + string.Format(L("ProgressHint"), estimate.CompletedScenes,
                    Size(estimate.ProjectBytes + estimate.ProgressBytes));
                var choice = Choose(L("Share"), message, estimate.CanResume ? ["Plain", "WithProgress"] : ["Plain"]);
                if (choice < 0) return;
                var clean = new string(card.Name.Take(92).Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
                var save = new SaveFileDialog
                {
                    Filter = "ZIP|*.zip",
                    FileName = clean + ".zip",
                    DefaultExt = ".zip",
                    AddExtension = true,
                    OverwritePrompt = false,
                    Title = L("Share")
                };
                if (save.ShowDialog(this) != true) return;
                if (File.Exists(save.FileName)) { Notice.Text = L("NewFile"); return; }
                if (!_store.CanExportTo(project.Id, save.FileName)) { Notice.Text = L("ExportOutside"); return; }
                if (SongClipLibraryEntry.Writing(project.Id)) { Notice.Text = L("RunningShare"); return; }
                Notice.Text = L("Packing");
                await _archive.ExportAsync(project, save.FileName, choice == 1, token);
                Notice.Text = string.Format(L("Shared"), Path.GetFileName(save.FileName));
            });
        }
        catch (Exception ex) { Failure(ex, "ShareFailed"); }
    }

    private async void HistoryClick(object sender, RoutedEventArgs e)
    {
        if (_transfer != null || sender is not Button { DataContext: SongClipLibraryCard { CanExportHistory: true } card }) return;
        var save = new SaveFileDialog { Filter = "TXT|*.txt", FileName = $"LOPATA-screenwriter-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
            Title = L("History"), AddExtension = true, OverwritePrompt = false };
        if (save.ShowDialog(this) != true) return;
        if (File.Exists(save.FileName)) { Notice.Text = L("HistoryExists"); return; }
        try
        {
            var id = card.Project.Id;
            if (SongClipLibraryEntry.Writing(id)) { Notice.Text = L("RunningShare"); return; }
            if (!_store.CanExportTo(id, save.FileName)) { Notice.Text = L("ExportOutside"); return; }
            await WithProgress("Checking", token => SongClipWriterJournal.ExportAsync(_store, id, save.FileName, token));
            if (File.Exists(save.FileName)) Notice.Text = string.Format(L("HistorySaved"), save.FileName);
        }
        catch (Exception ex) { Failure(ex, "HistoryFailed"); }
    }

    private async void ImportClick(object sender, RoutedEventArgs e)
    {
        if (_browseOnly || _transfer != null) return;
        var open = new OpenFileDialog { Filter = "ZIP|*.zip", CheckFileExists = true, Title = L("Import") };
        if (open.ShowDialog(this) != true) return;
        SongClipProject? imported = null;
        try
        {
            await WithProgress("Importing", async token =>
            {
                var resume = false;
                if (await SongClipProjectArchive.HasProgressAsync(open.FileName, token))
                {
                    token.ThrowIfCancellationRequested();
                    var choice = Choose(L("Import"), L("ImportChoice"), "WithProgress", "ImportPlain");
                    if (choice < 0) return;
                    resume = choice == 0;
                }
                try { imported = await _archive.ImportAsync(open.FileName, resume, token); }
                catch (SongClipProgressUnavailableException)
                {
                    if (Choose(L("Import"), L("Incompatible"), "ImportPlain") != 0) return;
                    imported = await _archive.ImportAsync(open.FileName, false, token);
                }
            });
            if (imported == null) return;
            _changing = true;
            Scope.SelectedIndex = StateFilter.SelectedIndex = Sort.SelectedIndex = 0;
            Query.Clear();
            _changing = false;
            Notice.Text = L(imported.PendingAttemptId.Length > 0 ? "ImportedPaused" : "Imported");
            await Reload(imported.Id);
        }
        catch (Exception ex) { Failure(ex, "ImportFailed"); }
    }

    private async Task WithProgress(string status, Func<CancellationToken, Task> action, bool cancellable = true)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _transfer = cts;
        Loading.Visibility = Visibility.Visible;
        Cards.IsEnabled = ImportButton.IsEnabled = OpenButton.IsEnabled = false;
        CancelButton.IsEnabled = cancellable;
        Notice.Text = L(status);
        try { await action(cts.Token); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { Notice.Text = L("Canceled"); }
        finally
        {
            _transfer = null;
            Cards.IsEnabled = CancelButton.IsEnabled = true;
            ImportButton.IsEnabled = !_browseOnly;
            OpenButton.IsEnabled = !_browseOnly && Cards.SelectedItem != null;
            OperationsChanged();
            if (_refresh == null) Loading.Visibility = Visibility.Collapsed;
            if (Notice.Text == L(status)) Notice.Text = "";
        }
    }

    private void Failure(Exception ex, string key = "ReadFailed")
    {
        Notice.Text = WorkspaceCapacityException.Find(ex)?.Localize(_localize) ?? L(key);
        OwnedProcessRegistry.Log("song_clip_library", "SongClip", detail: ex.GetType().Name);
    }
}
