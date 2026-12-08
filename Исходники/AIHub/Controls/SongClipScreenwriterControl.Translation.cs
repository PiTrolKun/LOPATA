using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;

namespace AIHub.Controls;

internal sealed partial class SongClipScreenwriterControl
{
    private readonly Func<bool> _useRussianInterface;
    private bool RussianInterface => _useRussianInterface();
    private readonly HashSet<(string Version, int Scene)> _russianEditors = [];
    private readonly List<SongClipScriptJob> _translationQueue = [];
    private bool _think, _showRussian, _translationScheduled;
    private Button _languageButton = null!, _thinkButton = null!;

    private WrapPanel BuildEditorCommands()
    {
        var commands = new WrapPanel();
        commands.Children.Add(_back);
        commands.Children.Add(_forward);
        _languageButton = ButtonFor("Language", SwitchLanguageAsync, "EN/RU");
        commands.Children.Add(_languageButton);
        _thinkButton = ButtonFor("Thinking", () => { _think = !_think; Refresh(); }, "🧠");
        commands.Children.Add(_thinkButton);
        return commands;
    }

    private void RefreshLanguageControls(SongClipScriptVersion? version, bool idle)
    {
        _languageButton.Visibility = RussianInterface ? Visibility.Visible : Visibility.Collapsed;
        _languageButton.IsEnabled = idle && !HasUnsaved && version?.Scenes.Count > 0;
        _languageButton.ToolTip = T(_showRussian ? "ShowEnglish" : "ShowRussian");
        AutomationProperties.SetName(_languageButton, (string)_languageButton.ToolTip);
        _thinkButton.IsEnabled = idle;
        _thinkButton.SetResourceReference(StyleProperty, _think ? "PrimaryButtonStyle" : "SecondaryButtonStyle");
        _thinkButton.ToolTip = T(_think ? "ThinkingOn" : "ThinkingOff");
        AutomationProperties.SetName(_thinkButton, (string)_thinkButton.ToolTip);
    }

    private async Task SwitchLanguageAsync()
    {
        if (!RussianInterface || _busy || HasUnsaved || _script.State?.Selected is not { } version) return;
        if (_showRussian)
        {
            _showRussian = false;
            _russianEditors.Clear();
            Refresh();
            return;
        }
        if (version.Scenes.All(scene => scene.Current.RussianText is not null))
        {
            _showRussian = true;
            Refresh();
            return;
        }
        await ExecuteAsync(new(_script.Attempt, version.Id, _selectedModel, Purpose: SongClipScriptPurpose.TranslateView));
    }

    private bool ShowsRussian(SongClipScriptVersion version, int scene) => RussianInterface
        && (_showRussian || _russianEditors.Contains((version.Id, scene)) || version.Scenes[scene - 1].PendingRussian is not null);

    private void BeginSceneEdit(SongClipScriptVersion version, int scene)
    {
        if (!RussianInterface || Locked(version, scene)) return;
        var history = version.Scenes[scene - 1];
        if (history.Current.RussianText is not null || history.PendingRussian is not null)
        {
            if (!ShowsRussian(version, scene))
            {
                _russianEditors.Add((version.Id, scene));
                Refresh();
            }
            return;
        }
        QueueTranslation(new(_script.Attempt, version.Id, _selectedModel, scene, Purpose: SongClipScriptPurpose.TranslateEditor));
    }

    private void QueueManualTranslation(SongClipScriptVersion version, int scene, string draft)
    {
        var history = version.Scenes[scene - 1];
        var before = history.PendingRussian;
        history.PendingRussian = draft;
        try { _script.Save(); }
        catch { history.PendingRussian = before; throw; }
        _drafts.Remove((version.Id, scene));
        QueueTranslation(new(_script.Attempt, version.Id, _selectedModel, scene, Purpose: SongClipScriptPurpose.TranslateManualEdit));
    }

    private void QueueTranslation(SongClipScriptJob job)
    {
        if (!_translationQueue.Any(item => item.Version == job.Version && item.Scene == job.Scene && item.Purpose == job.Purpose))
            _translationQueue.Add(job);
        ScheduleTranslation();
    }

    private void ScheduleTranslation()
    {
        if (!RussianInterface || _busy || Operation is not null || _translationScheduled || _translationQueue.Count == 0) return;
        _translationScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
        {
            _translationScheduled = false;
            if (!IsLoaded || !RussianInterface || _busy || Operation is not null || _translationQueue.Count == 0) return;
            var job = _translationQueue[0];
            _translationQueue.RemoveAt(0);
            await ExecuteAsync(job);
            ScheduleTranslation();
        }));
    }

    private void DiscardEdit(SongClipScriptVersion version, int scene)
    {
        if (Locked(version, scene)) return;
        var history = version.Scenes[scene - 1];
        var pending = history.PendingRussian;
        history.PendingRussian = null;
        try { _script.Save(); }
        catch { history.PendingRussian = pending; throw; }
        _drafts.Remove((version.Id, scene));
        _translationQueue.RemoveAll(job => job.Version == version.Id && job.Scene == scene);
        Refresh();
    }

    private async Task RunTranslationAsync(SongClipScriptVersion version, SongClipScriptJob job, CancellationToken token)
    {
        if (!RussianInterface) return;
        if (job.Purpose == SongClipScriptPurpose.TranslateView)
        {
            await TranslateVersionAsync(version, token);
            _showRussian = true;
            return;
        }
        Range(job.Scene, 1);
        if (job.Purpose == SongClipScriptPurpose.TranslateEditor)
        {
            await TranslateSceneAsync(version, job.Scene, token);
            _russianEditors.Add((version.Id, job.Scene));
            return;
        }
        if (version.Scenes[job.Scene - 1].PendingRussian is not { } draft) return;
        Append(_modelLog, $"{T("Translating")} {T("ToEnglish")} · {T("Scene")} {job.Scene}");
        var revision = await _model.TranslateAsync(draft, toRussian: false, token);
        token.ThrowIfCancellationRequested();
        var plan = version.BasePlan!;
        SongClipMontageProtocol.ValidateEditedShot(plan.Shots[job.Scene - 1] with { Prompt = revision.Text }, plan.ReferenceRoles);
        AddRevision(version, job.Scene, revision);
        Append(_userLog, $"{T("SaveScene")} {job.Scene}");
    }

    private async Task TranslateVersionAsync(SongClipScriptVersion version, CancellationToken token)
    {
        for (var index = 1; index <= version.Scenes.Count; index++)
        {
            Range(index, 1);
            await TranslateSceneAsync(version, index, token);
        }
        Range(0, 0);
    }

    private async Task TranslateSceneAsync(SongClipScriptVersion version, int index, CancellationToken token)
    {
        var scene = version.Scenes[index - 1];
        var position = scene.Position;
        var revision = scene.Current;
        if (!RussianInterface || revision.RussianText is not null) return;
        string? text;
        if (!SongClipScreenwriterTranslation.IsEnglish(revision.Text)
            && revision.Text.Any(c => c is >= '\u0400' and <= '\u052F'))
            text = revision.Text; // Older projects could store the original Russian edit as the prompt.
        else
        {
            Append(_modelLog, $"{T("Translating")} {T("ToRussian")} · {T("Scene")} {index}");
            text = (await _model.TranslateAsync(revision.Text, toRussian: true, token)).RussianText;
        }
        token.ThrowIfCancellationRequested();
        scene.Revisions[position] = revision with { RussianText = text };
        try { _script.Save(); }
        catch { scene.Revisions[position] = revision; throw; }
        Refresh();
    }
}
