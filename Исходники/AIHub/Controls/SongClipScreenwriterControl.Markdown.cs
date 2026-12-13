using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;

namespace AIHub.Controls;

internal sealed partial class SongClipScreenwriterControl
{
    private sealed record MarkdownImportCheckpoint(string Binding, Dictionary<int, SongClipSceneRevision> Translated);
    private Button _exportScript = null!, _importEdits = null!;
    private TaskCompletionSource? _viewTranslation;
    private bool _exportingMarkdown;

    private void AddMarkdownCommands(WrapPanel commands)
    {
        _exportScript = ButtonFor("MarkdownExport", ExportMarkdownAsync, "↑");
        _importEdits = ButtonFor("MarkdownImport", ImportMarkdownAsync, "↓");
        foreach (var button in new[] { _exportScript, _importEdits })
        {
            button.MinWidth = 45;
            commands.Children.Add(button);
        }
    }

    private void RefreshMarkdownControls(SongClipScriptVersion? version, bool idle)
    {
        var savedVersion = !HasUnsaved && SongClipScreenwriterMarkdown.IsComplete(_script.State, version);
        SetMarkdownButton(_exportScript, "MarkdownExport", !_exportingMarkdown && savedVersion && CanReadScript(version, idle));
        SetMarkdownButton(_importEdits, "MarkdownImport", savedVersion && idle);
    }

    private bool CanReadScript(SongClipScriptVersion? version, bool idle) =>
        idle || _viewTranslation is not null && version?.Id == _buildingVersion;

    private void SetMarkdownButton(Button button, string key, bool available)
    {
        button.IsEnabled = available;
        button.ToolTip = T(key);
        AutomationProperties.SetName(button, T(key));
    }

    private async Task ExportMarkdownAsync()
    {
        if (_exportingMarkdown || HasUnsaved || _script.State is not { Selected: { } version } state
            || !SongClipScreenwriterMarkdown.IsComplete(state, version) || !CanReadScript(version, !_busy && Operation is null)) return;
        var token = ApplicationBackgroundOperations.ExitToken;
        _exportingMarkdown = true;
        Refresh();
        try
        {
            var choice = PickMarkdownOption(T("MarkdownExport"), T("MarkdownLanguage"), T("MarkdownRussian"), T("MarkdownEnglish"));
            if (choice < 0 || !IsLoaded || state.Selected != version || HasUnsaved
                || !CanReadScript(version, !_busy && Operation is null)) return;
            var language = choice == 0 ? SongClipScriptLanguage.Russian : SongClipScriptLanguage.English;
            var translated = SongClipScreenwriterMarkdown.Available(version, language);
            if (language == SongClipScriptLanguage.Russian && translated < version.Scenes.Count)
            {
                var action = PickMarkdownOption(T("MarkdownExport"),
                    string.Format(T("MarkdownTranslationMissing"), translated, version.Scenes.Count),
                    T(_viewTranslation is null ? "MarkdownPrepareTranslation" : "MarkdownWaitForTranslation"), T("MarkdownEnglish"));
                if (action < 0) return;
                if (action == 1) language = SongClipScriptLanguage.English;
                else if (_viewTranslation is { } pending) await pending.Task.WaitAsync(token);
                else if (state.Selected == version && !HasUnsaved
                    && SongClipScreenwriterMarkdown.Available(version, language) < version.Scenes.Count)
                    await ExecuteAsync(new(_script.Attempt, version.Id, _selectedModel, Purpose: SongClipScriptPurpose.TranslateView), token: token);
            }
            if (!IsLoaded || state.Selected != version || HasUnsaved || token.IsCancellationRequested
                || !CanReadScript(version, !_busy && Operation is null))
                return;
            if (SongClipScreenwriterMarkdown.Available(version, language) < version.Scenes.Count)
            {
                if (language == SongClipScriptLanguage.English) throw new SongClipMarkdownException("MarkdownLanguageUnavailable");
                return;
            }
            var document = SongClipScreenwriterMarkdown.Export(_script.Attempt, state, version, language);
            var name = string.Join("_", _script.Attempt.Name.Split(Path.GetInvalidFileNameChars())).Trim();
            var dialog = new SaveFileDialog { Title = T("MarkdownExport"), Filter = T("MarkdownFilter"),
                DefaultExt = ".md", AddExtension = true,
                FileName = $"{name} - {T("MarkdownFileName")} ({(language == SongClipScriptLanguage.Russian ? "RU" : "EN")}).md" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            await SaveMarkdownAsync(dialog.FileName, document, token);
            var saved = T("MarkdownExported");
            Append(_userLog, saved);
            if (!_busy) _status.Text = saved;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { ShowError(error); }
        finally { _exportingMarkdown = false; Refresh(); }
    }

    private async Task ImportMarkdownAsync()
    {
        if (_busy || HasUnsaved || Operation is not null || _script.State is not { Selected: { } version } state
            || !SongClipScreenwriterMarkdown.IsComplete(state, version)) return;
        var dialog = new OpenFileDialog { Title = T("MarkdownImport"), Filter = T("MarkdownFilter"), CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        SongClipMarkdownImport? background = null;
        var token = ApplicationBackgroundOperations.ExitToken;
        SetBusy(true);
        try
        {
            if (new FileInfo(dialog.FileName).Length > version.Scenes.Count * 28_000L + 64_000)
                throw new SongClipMarkdownException("MarkdownFileInvalid");
            var document = await File.ReadAllTextAsync(dialog.FileName, new UTF8Encoding(false, true), token);
            var import = SongClipScreenwriterMarkdown.Read(document, _script.Attempt, state, version);
            var edits = SongClipScreenwriterMarkdown.EditsToApply(import, _script.Attempt, state, version);
            if (edits.Length == 0) ReportMarkdownImport(edits);
            else if (import.Language == SongClipScriptLanguage.English &&
                !edits.Any(edit => SongClipScreenwriterTranslation.HasHan(edit.Text)))
                CommitMarkdownImport(state, version, import, new(), token);
            else background = import with { Edits = edits };
        }
        catch (OperationCanceledException) { }
        catch (DecoderFallbackException error) { ShowError(new SongClipMarkdownException("MarkdownFileInvalid", inner: error)); }
        catch (Exception error) { ShowError(error); }
        finally { SetBusy(false); }

        if (background is not null && IsLoaded && state.Selected == version && !token.IsCancellationRequested)
            await ExecuteAsync(new(_script.Attempt, version.Id, _selectedModel,
                Purpose: SongClipScriptPurpose.ImportMarkdown, Import: background));
    }

    private async Task RunMarkdownImportAsync(SongClipScreenwriterState state, SongClipScriptVersion version, SongClipScriptJob job,
        CancellationToken token)
    {
        if (state.Selected != version || job.Import is not { } import)
            throw new SongClipMarkdownException("MarkdownFileMismatch");
        var edits = SongClipScreenwriterMarkdown.EditsToApply(import, _script.Attempt, state, version);
        var controller = ApplicationBackgroundOperations.Current;
        var binding = SongClipMontageProtocol.Hash(import);
        var saved = controller?.State?.Checkpoint?.Deserialize<MarkdownImportCheckpoint>();
        var translated = saved?.Binding == binding ? saved.Translated : new Dictionary<int, SongClipSceneRevision>();
        foreach (var edit in edits)
        {
            if (translated.ContainsKey(edit.Scene) || (import.Language == SongClipScriptLanguage.English &&
                !SongClipScreenwriterTranslation.HasHan(edit.Text))) continue;
            Range(edit.Scene, 1);
            Append(_modelLog, $"{T("Translating")} {T("ToEnglish")} · {T("Scene")} {edit.Scene}");
            var revision = await TranslateDescriptionAsync(edit.Text, toRussian: false, edit.Scene, token);
            try { SongClipScreenwriterMarkdown.ValidateEdit(version, edit.Scene, revision.Text, SongClipScriptLanguage.English); }
            catch (SongClipMarkdownException error) { throw TranslationFailure(edit.Scene, "scene_validation_failed", error); }
            token.ThrowIfCancellationRequested();
            translated.Add(edit.Scene, revision);
            controller?.SaveCheckpoint(new MarkdownImportCheckpoint(binding, translated));
        }
        CommitMarkdownImport(state, version, import, translated, token);
    }

    private void CommitMarkdownImport(SongClipScreenwriterState state, SongClipScriptVersion version, SongClipMarkdownImport import,
        Dictionary<int, SongClipSceneRevision> translated, CancellationToken token)
    {
        if (state.Selected != version) throw new SongClipMarkdownException("MarkdownFileMismatch");
        var edits = SongClipScreenwriterMarkdown.EditsToApply(import, _script.Attempt, state, version);
        var revisions = new List<(int Scene, SongClipSceneRevision Revision)>(edits.Length);
        foreach (var edit in edits)
        {
            SongClipSceneRevision revision;
            if (import.Language == SongClipScriptLanguage.English && !SongClipScreenwriterTranslation.HasHan(edit.Text))
                revision = new(edit.Text, null);
            else if (!translated.TryGetValue(edit.Scene, out revision!) || (revision.ChineseText ?? revision.RussianText) != edit.Text)
                throw new SongClipMarkdownException("MarkdownSceneInvalid", edit.Scene);
            SongClipScreenwriterMarkdown.ValidateEdit(version, edit.Scene, revision.Text, SongClipScriptLanguage.English);
            revisions.Add((edit.Scene, revision));
        }
        token.ThrowIfCancellationRequested();
        _script.SaveRevisions(version, revisions);
        ReportMarkdownImport(edits);
    }

    private void ReportMarkdownImport(SongClipMarkdownEdit[] edits)
    {
        _status.Text = edits.Length == 0 ? T("MarkdownNoEdits")
            : string.Format(T("MarkdownImported"), edits.Length, string.Join(", ", edits.Select(edit => edit.Scene)));
        Append(_userLog, _status.Text);
    }

    private int PickMarkdownOption(string title, string message, params string[] labels)
    {
        var owner = Window.GetWindow(this);
        if (owner is null) return -1;
        var dialog = SongClipScreenwriterUi.Dialog(owner, title, 480);
        var panel = new StackPanel { Margin = new(20) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 12) });
        var buttons = new WrapPanel();
        var selected = -1;
        for (var index = 0; index < labels.Length; index++)
        {
            var option = index;
            var button = PromptDialogUi.Button(labels[index], () => { selected = option; dialog.DialogResult = true; }, primary: index == 0);
            button.Margin = new(0, 0, 6, 4);
            buttons.Children.Add(button);
        }
        var dismiss = PromptDialogUi.Button(T("Cancel"), () => dialog.DialogResult = false);
        dismiss.IsCancel = true;
        buttons.Children.Add(dismiss);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        return dialog.ShowDialog() == true ? selected : -1;
    }

    private static async Task SaveMarkdownAsync(string path, string document, CancellationToken token)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var temporary = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".md.tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, document, new UTF8Encoding(false, true), token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
