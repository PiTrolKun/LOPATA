using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;

namespace AIHub.Controls;

internal sealed partial class SongClipScreenwriterControl
{
    private sealed class SceneTranslationFailure(int scene, string? operationId, Exception cause) : Exception(cause.Message, cause)
    {
        internal int Scene { get; } = scene;
        internal string? OperationId { get; } = operationId;
    }

    private readonly Func<bool> _useRussianInterface;
    private bool RussianInterface => _useRussianInterface();
    private readonly HashSet<(string Version, int Scene)> _russianEditors = [];
    private readonly List<SongClipScriptJob> _translationQueue = [];
    private readonly Dictionary<string, string> _chineseToRussian = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _chineseToEnglish = new(StringComparer.Ordinal);
    private bool _showEnglishTranslation;
    private bool _think, _showRussian, _translationScheduled;
    private int _translationOffers;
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
        AddMarkdownCommands(commands);
        return commands;
    }

    private void RefreshLanguageControls(SongClipScriptVersion? version, bool idle)
    {
        var chinese = version is not null && HasChineseContent(version);
        _languageButton.Visibility = RussianInterface || chinese ? Visibility.Visible : Visibility.Collapsed;
        _languageButton.IsEnabled = idle && !HasUnsaved && version?.Scenes.Count > 0;
        _languageButton.Content = chinese ? (RussianInterface ? "中文/RU" : "中文/EN") : "EN/RU";
        _languageButton.ToolTip = chinese
            ? T(TranslatedView ? "ShowOriginal" : "ShowTranslation")
            : T(_showRussian ? "ShowEnglish" : "ShowRussian");
        AutomationProperties.SetName(_languageButton, (string)_languageButton.ToolTip);
        _thinkButton.IsEnabled = idle;
        _thinkButton.SetResourceReference(StyleProperty, _think ? "PrimaryButtonStyle" : "SecondaryButtonStyle");
        _thinkButton.ToolTip = T(_think ? "ThinkingOn" : "ThinkingOff");
        AutomationProperties.SetName(_thinkButton, (string)_thinkButton.ToolTip);
    }

    private bool TranslatedView => RussianInterface ? _showRussian : _showEnglishTranslation;
    private static bool ChineseDraft(SongClipSceneHistory scene) =>
        SongClipScreenwriterTranslation.HasHan(scene.PendingRussian);

    private static string? ChineseOriginal(SongClipSceneRevision revision) =>
        revision.ChineseText ?? (SongClipScreenwriterTranslation.HasHan(revision.Text) ? revision.Text : null);

    private string OriginalOrEnglish(SongClipSceneRevision revision) =>
        TranslatedView ? revision.Text : ChineseOriginal(revision) ?? revision.Text;

    private bool HasChineseContent(SongClipScriptVersion version) =>
        version.Scenes.Any(scene => ChineseOriginal(scene.Current) is not null || ChineseDraft(scene)) ||
        _script.Lyrics.Timings.Any(cue => !cue.IsVocalEvent && SongClipScreenwriterTranslation.HasHan(cue.Text)) ||
        version.BasePlan?.Shots.Any(shot => shot.LyricAnchors.Any(SongClipScreenwriterTranslation.HasHan)) == true;

    private string[] CaptionLines(SongClipScriptVersion version, SongClipMontageSlot slot)
    {
        var lines = SongClipSceneTiming.Lines(_script.Lyrics, slot);
        if (lines.Length > 0 || _script.Lyrics.Timings.Length != 0 || version.BasePlan is not { } plan) return lines;
        return plan.Shots[slot.Index - 1].LyricAnchors.Where(SongClipScreenwriterTranslation.HasHan).ToArray();
    }

    private string CaptionText(SongClipScriptVersion version, SongClipMontageSlot slot)
    {
        var cache = RussianInterface ? _chineseToRussian : _chineseToEnglish;
        return string.Join('\n', CaptionLines(version, slot).Select(line =>
            TranslatedView && cache.TryGetValue(line, out var translated) ? translated : line));
    }

    private string[] ChineseCaptions(SongClipScriptVersion version) => version.Slots(_script.State!.Analysis)
        .Take(version.Scenes.Count).SelectMany(slot => CaptionLines(version, slot))
        .Where(SongClipScreenwriterTranslation.HasHan).Distinct(StringComparer.Ordinal).ToArray();

    private async Task SwitchLanguageAsync()
    {
        if (_busy || HasUnsaved || _script.State?.Selected is not { } version) return;
        if (!RussianInterface && !HasChineseContent(version)) return;
        if (TranslatedView)
        {
            if (RussianInterface) _showRussian = false;
            else _showEnglishTranslation = false;
            _russianEditors.Clear();
            Refresh();
            return;
        }
        var cache = RussianInterface ? _chineseToRussian : _chineseToEnglish;
        if (version.Scenes.All(scene => !SongClipScreenwriterTranslation.HasHan(scene.Current.Text)
            && (!RussianInterface || scene.Current.RussianText is not null)) && ChineseCaptions(version).All(cache.ContainsKey))
        {
            if (RussianInterface) _showRussian = true;
            else _showEnglishTranslation = true;
            Refresh();
            return;
        }
        await ExecuteAsync(new(_script.Attempt, version.Id, _selectedModel, Purpose: RussianInterface
            ? SongClipScriptPurpose.TranslateView : SongClipScriptPurpose.TranslateChineseView));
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
        if (_busy || Operation is not null || _translationScheduled
            || _translationOffers > 0 || _translationQueue.Count == 0) return;
        _translationScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
        {
            _translationScheduled = false;
            if (!IsLoaded || _busy || Operation is not null || _translationOffers > 0 || _translationQueue.Count == 0) return;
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
        if (job.Purpose is SongClipScriptPurpose.TranslateView or SongClipScriptPurpose.TranslateChineseView)
        {
            var russian = job.Purpose == SongClipScriptPurpose.TranslateView;
            if (russian) await TranslateVersionAsync(version, token);
            else
                for (var index = 1; index <= version.Scenes.Count; ++index)
                    await EnsureEnglishSceneAsync(version, index, token);
            if (russian == RussianInterface)
            {
                if (russian) _showRussian = true;
                else _showEnglishTranslation = true;
                var lines = ChineseCaptions(version);
                if (lines.Length > 0)
                {
                    Append(_modelLog, T("TranslatingLyrics"));
                    await SongClipChineseLyricsView.TranslateAsync(lines, russian, russian ? _chineseToRussian : _chineseToEnglish,
                        (system, body, schema, reserve, ct) => _model.GenerateAsync(system, body, schema, reserve, ct), token);
                }
            }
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
        var revision = await TranslateDescriptionAsync(draft, toRussian: false, job.Scene, token);
        token.ThrowIfCancellationRequested();
        var plan = version.BasePlan!;
        SongClipMontageProtocol.ValidateEditedShot(version.CurrentShot(job.Scene) with { Prompt = revision.Text }, plan.ReferenceRoles);
        if (revision.ChineseText is not null && RussianInterface)
        {
            // Commit both translations together. Failed Russian translation must keep the original draft retryable.
            Append(_modelLog, $"{T("Translating")} {T("ToRussian")} · {T("Scene")} {job.Scene}");
            var display = await TranslateDescriptionAsync(draft, toRussian: true, job.Scene, token);
            token.ThrowIfCancellationRequested();
            revision = revision with { RussianText = display.RussianText, RussianModel = display.RussianModel };
        }
        AddRevision(version, job.Scene, revision);
        if (revision.ChineseText is not null && !RussianInterface) _showEnglishTranslation = true;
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
        await EnsureEnglishSceneAsync(version, index, token);
        var scene = version.Scenes[index - 1];
        var position = scene.Position;
        var revision = scene.Current;
        if (!string.IsNullOrWhiteSpace(revision.RussianText)) return;
        SongClipSceneRevision translated;
        if (!SongClipScreenwriterTranslation.IsEnglish(revision.Text)
            && revision.Text.Any(c => c is >= '\u0400' and <= '\u052F'))
            translated = revision with { RussianText = revision.Text }; // Older projects could store the Russian edit as the prompt.
        else
        {
            Append(_modelLog, $"{T("Translating")} {T("ToRussian")} · {T("Scene")} {index}");
            var answer = await TranslateDescriptionAsync(revision.ChineseText ?? revision.Text, toRussian: true, index, token);
            translated = revision with { RussianText = answer.RussianText, RussianModel = answer.RussianModel };
        }
        token.ThrowIfCancellationRequested();
        scene.Revisions[position] = translated;
        try { _script.Save(); }
        catch { scene.Revisions[position] = revision; throw; }
        Refresh();
    }

    private async Task EnsureEnglishSceneAsync(SongClipScriptVersion version, int index, CancellationToken token)
    {
        var history = version.Scenes[index - 1];
        var revision = history.Current;
        if (!SongClipScreenwriterTranslation.HasHan(revision.Text)) return;
        Range(index, 1);
        Append(_modelLog, $"{T("Translating")} {T("ToEnglish")} · {T("Scene")} {index}");
        var english = await TranslateDescriptionAsync(revision.Text, false, index, token);
        token.ThrowIfCancellationRequested();
        var plan = version.BasePlan!;
        SongClipMontageProtocol.ValidateEditedShot(version.CurrentShot(index) with { Prompt = english.Text }, plan.ReferenceRoles);
        history.Revisions[history.Position] = revision with { Text = english.Text, ChineseText = revision.Text,
            Model = english.Model, RelatedModels = revision.EnglishModels.ToArray() };
        try { _script.Save(); }
        catch { history.Revisions[history.Position] = revision; throw; }
    }

    private async Task<SongClipSceneRevision> TranslateDescriptionAsync(string source, bool toRussian, int scene,
        CancellationToken token)
    {
        SongClipRecovery.Current?.Work(toRussian ? "translationRu" : "translationEn", scene);
        try { return await _model.TranslateAsync(source, toRussian, token); }
        catch (Exception error) when (!token.IsCancellationRequested && SongClipScreenwriterTranslation.ErrorCode(error) is { } reason)
        { throw TranslationFailure(scene, reason, error); }
    }

    private BackgroundOperationFailedException TranslationFailure(int scene, string reason, Exception error)
    {
        OwnedProcessRegistry.Log("scene_translation_failed", SongClipScreenwriter.Kind,
            detail: $"scene={scene};model={_model.Id};reason={reason}");
        var failure = new SceneTranslationFailure(scene, ApplicationBackgroundOperations.Current?.State?.Id, error);
        return new BackgroundOperationFailedException(error.Message, failure);
    }

    private async Task OfferTranslationModelAsync(SongClipScriptJob job, SceneTranslationFailure failure)
    {
        if (_busy || !IsVisible || Window.GetWindow(this) is not { IsVisible: true } owner
            || ApplicationBackgroundOperations.ExitToken.IsCancellationRequested
            || _script.State?.Selected?.Id != job.Version || Operation is not null) return;
        try
        {
            var name = SongClipScreenwriterChoice.For(job.Model).Name;
            var message = string.Format(T("TranslationRetryMessage"), failure.Scene, name);
            var choice = SongClipScreenwriterUi.PickModel(owner, T, RussianInterface, message,
                T("TranslationChooseModel"), T("TranslationDismiss"), exclude: job.Model);
            if (choice is null || !IsLoaded || _script.State?.Selected?.Id != job.Version) return;
            await ChangeModelAsync(choice);
            if (_selectedModel != choice.Id || !IsLoaded || _script.State?.Selected?.Id != job.Version) return;

            var retry = job with { Model = choice.Id };
            if (job.Purpose == SongClipScriptPurpose.Generate)
                retry = retry with { Scene = job.Scene == 0 ? 0 : failure.Scene,
                    Purpose = job.Scene == 0 ? SongClipScriptPurpose.TranslateView : SongClipScriptPurpose.TranslateEditor };
            // The result archive only contains completed jobs. Keep the failed job's translation checkpoint.
            var previous = failure.OperationId is { } id ? ApplicationBackgroundOperations.Current?.FindIslandOperation(id) : null;
            if (previous is { Phase: BackgroundOperationPhase.Failed, Kind: SongClipScreenwriter.Kind }
                && previous.Project == job.Attempt.ProjectId)
                previous = previous with { Input = JsonSerializer.SerializeToElement(retry) };
            else previous = null;
            await ExecuteAsync(retry, previous);
        }
        catch (Exception error) when (error is not OperationCanceledException) { ShowError(error); }
    }
}
