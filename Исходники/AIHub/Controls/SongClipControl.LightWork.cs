using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{

    private CancellationTokenSource? _lightAudioCts;
    private Task? _lightAudio;
    private Task _lightRelease = Task.CompletedTask;
    private void LightStopWork()
    {
        _lightGeneration++;
        _lightWorking = false;
        _lightCts?.Cancel();
        _lightCts = null;
        _lightAudioCts?.Cancel();
        _lightAudioCts = null;
        _lightAudio = null;
        if (_lightStudio is { } studio)
        {
            _lightStudio = null;
            _lightRelease = studio.DisposeAsync().AsTask();
        }
    }

    private SongClipAttempt LightAttempt()
    {
        var refs = SongClipReferences.For(_project).ToArray();
        return SongClipDeno.ForNewAttempt(new(Guid.NewGuid().ToString("N"), _project.Id,
            _project.Song, refs.FirstOrDefault()?.File ?? "", _project.Name, _project.Lyrics, _project.Timings,
            _project.Settings with { Seed = Random.Shared.NextInt64(0, int.MaxValue), Prompt = Light.Intent }, _root, _connections)
        {
            LightPro = true, Model = H3MusicRunner.ModelId, TimingVersion = 1, PlanningVersion = 1,
            NewDirection = true, References = refs, MaintenanceComfy = VideoH3RuntimeCatalog.UsesMaintenanceComfy
        });
    }

    private async Task LightAnalyzeAsync()
    {
        if (_lightAudio != null || _lightHost == null) return;
        var stamp = _lightGeneration;
        try
        {
            if (ApplicationBackgroundOperations.Current is { BlocksNewWork: true }) return;
            var attempt = LightAttempt();
            if (SongClipAutomaticPreparation.NeedsDownload(H3MontageRunner.BindingCards(attempt))) return;
            using var cancel = new CancellationTokenSource();
            _lightAudioCts = cancel;
            LightNotice(_l("LightPro.Audio"));
            _lightAudio = ApplicationBackgroundOperations.RunAsync(LightProDraft.Kind, _l("LightPro.Title"), _project.Id,
                new { job = "audio" }, async ct => { await LightAudioCoreAsync(attempt, ct); return true; }, cancel.Token,
                notifyOnCompletion:false);
            await _lightAudio;
            if (stamp == _lightGeneration && !_lightWorking) LightNotice(_l("LightPro.AudioDone"));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (stamp == _lightGeneration) LightNotice(FormatEngineProgress(ex.Message)); }
        finally { if (stamp == _lightGeneration) { _lightAudio = null; _lightAudioCts = null; } }
    }

    private async Task LightAudioCoreAsync(SongClipAttempt attempt, CancellationToken token)
    {
        var studio = Studio;
        var hash = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(_store.Resolve(attempt.ProjectId,attempt.Song),token);
        token.ThrowIfCancellationRequested();
        if (Light.SongHash.Length != 0 && hash != Light.SongHash)
            throw new InvalidDataException("LightPro.Changed");
        Light.SongHash = hash;
        var folder = _store.Resolve(attempt.ProjectId, "lightpro/audio/" + hash);
        studio.Analysis = await H3MontageRunner.AnalyzeForScreenwriterAsync(attempt, _store, folder, (_, message) =>
        {
            if (message != "SongClip.BeatAnalysisRetrying") return;
            Dispatcher.Invoke(() =>
            {
                if (!token.IsCancellationRequested && ReferenceEquals(studio, _lightStudio)) LightNotice(_l(message));
            });
        }, token);
    }

    private void LightPersist()
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(LightPersist); return; }
        if (_lightHost != null) _store.Save(_project);
    }
    private void LightProgress(double portion, string status)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => LightProgress(portion,status)); return; }
        if (!_lightWorking) return;
        if (_lightProgressBar != null)
        {
            _lightProgressBar.IsIndeterminate = portion <= 0;
            _lightProgressBar.Value = Math.Clamp(portion,0,1);
        }
        LightNotice((portion > 0 ? $"{portion:P0}  ·  " : "") + status);
    }
    internal async Task ResumeLightProAsync(BackgroundOperationState state, CancellationToken token)
    {
        if (state.Project is not { } id || _busy) throw new InvalidOperationException("SongClip.OtherOperation");
        if (_lightHost == null) OpenLightPro();
        if (_lightHost == null) throw new InvalidOperationException("SongClip.OtherOperation");
        if (_project.Id != id) LightOpen(_store.Load(id));
        Light.Revoke();
        await LightRunAsync(state.Input.GetProperty("job").GetString()!, state, token);
    }

    private async Task LightRunAsync(string job, BackgroundOperationState? resume = null, CancellationToken parent = default)
    {
        if (_lightWorking || _lightHost == null || _materialImport) return;
        var draft = Light;
        if (job == "revise" && resume == null)
        {
            var match = draft.Production.Issues.FirstOrDefault(i => !i.Accepted && i.Index == draft.SceneIndex + 1
                && i.Proposal.Trim() == draft.RevisionText.Trim());
            var target = LightRevisionPolicy.Scope(draft.RevisionText, match?.Scope ?? "");
            if (target is "structure" or "requirements")
            {
                LightNotice(_l(target == "structure" ? "LightPro.Director.FixedCuts" : "LightPro.Director.RequirementEdit"));
                return;
            }
        }
        var previousQuestion = draft.Current;
        var previousJob = draft.Pending;
        var stamp = _lightGeneration;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(parent, ApplicationBackgroundOperations.ExitToken);
        _lightCts = cancel;
        _lightWorking = true;
        draft.Pending = job;
        var advance = 0;
        try
        {
            LightNotice(_l("LightPro.Working"));
            LightRefresh();
            LightPersist();
            await _lightRelease;
            if (_lightAudio is { } audio) await audio.WaitAsync(cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            LightSettings();
            // An unchanged review needs file checks, but no model, downloads or new background operation.
            // A paused operation still goes through its controller to complete its own checkpoint.
            if (job == "materials" && resume == null && await LightReuseMaterialsAsync(cancel.Token))
            {
                draft.Pending = previousJob == "materials" ? "" : previousJob;
                draft.Record("materials.reused", draft.MaterialKey);
                LightPersist();
                advance = 5;
                return;
            }
            var attempt = job == "check" ? LightOutput() : Light.InputSnapshot ?? LightAttempt();
            if (job != "audio" && !PrepareClipComponents(attempt))
                throw new InvalidOperationException("SongClip.DownloadRequired");
            var controller = ApplicationBackgroundOperations.Current;
            if (resume == null && controller?.FindOperations(LightProDraft.Kind, _project.Id).FirstOrDefault() is { } prior
                && !controller.HasLiveOperation(prior.Id)) controller.DiscardPending(prior.Id);
            var outcome = await ApplicationBackgroundOperations.RunAsync(LightProDraft.Kind,_l("LightPro.Title"),_project.Id,
                new { job }, async ct => await LightExecuteAsync(job, attempt, ct), cancel.Token, resume,
                releaseModels: async () => { draft.Revoke(); if (_lightStudio is { } active) await active.DisposeAsync(); },
                notifyOnCompletion:false);
            cancel.Token.ThrowIfCancellationRequested();
            draft.Pending = "";
            advance = outcome;
            LightPersist();
        }
        catch (OperationCanceledException) { _lightFailures++; draft.Revoke(); }
        catch (Exception error)
        {
            _lightFailures++;
            draft.Revoke();
            if (stamp != _lightGeneration) return;
            LightNotice(error is VideoStructuredContextException ? _l("LightPro.TooLong")
                : error.Message.StartsWith("LightPro.") ? _l(error.Message) : FormatEngineProgress(error.Message));
            OwnedProcessRegistry.Log("lightpro_step_failed","SongClip",detail: $"{job} {error}");
            if (resume != null) throw;
            advance = 0;
        }
        finally
        {
            if (stamp == _lightGeneration)
            {
                _lightWorking = false;
                _lightCts = null;
                if (advance != 0)
                {
                    if (job == "advice") _lightAdviceOpen = draft.Current;
                    LightGo(advance);
                    if (job == "options" && ReferenceEquals(previousQuestion, draft.Current))
                        LightNotice(_l("LightPro.NoOther"));
                }
                else { LightRefresh(); Checkpoint(); }
            }
        }
        if (stamp != _lightGeneration || advance == 0) return;
        if (advance == 11 && Light.Production.Script == null && !Light.Warnings.Any(x=> !x.Accepted))
            await LightRunAsync("scenes");
        else if (advance == 12 && !_lightChecked) await LightRunAsync("check");
        else if (advance == 12 && _lightChecked && draft.Automatic) await LightLaunchAsync();
    }

    private async Task<int> LightExecuteAsync(string job, SongClipAttempt attempt, CancellationToken token)
    {
        var draft = Light;
        if (job == "check") { await LightCheckAsync(token); return 12; }
        var studio = Studio;
        if (studio.Analysis == null) await LightAudioCoreAsync(attempt, token);
        if (job == "audio") return draft.Step;
        if (job is "materials" or "details")
        {
            await studio.ReadImagesAsync((i,n) => LightNotice(_l("LightPro.Seeing") + $"  {i}/{n}"), LightPersist, token);
        }
        token.ThrowIfCancellationRequested();
        LightNotice(_l("LightPro.Warming"));
        await studio.WarmAsync(attempt, token);
        var room = studio.Room;
        if (job == "materials")
        {
            LightNotice(_l("LightPro.Reading"));
            var key = LightMaterialKey();
            if (key != draft.MaterialKey || string.IsNullOrWhiteSpace(draft.MaterialSummary))
                await room.SummarizeMaterialsAsync(token);
            draft.MaterialKey = key;
            return 5;
        }
        if ((job is "question" or "options" or "advice" or "answer" or "recap" or "story") && draft.Understanding.Length == 0)
        {
            LightNotice(_l("LightPro.Thinking"));
            if (await studio.RemainingAsync(token) < 0)
            {
                if (draft.Idea.Length > 0) draft.Record("idea.original",draft.Idea);
                throw new InvalidDataException("LightPro.TooLong");
            }
            await room.UnderstandAsync(token);
            if (draft.Current is { } pending && !draft.Decisions.Any(d=>d.Topic == pending.Topic))
                draft.Topics = [pending.Topic,..draft.Topics.Where(t=>t!=pending.Topic)];
            LightPersist();
        }
        async Task<bool> NeedDetails(int step)
        {
            LightNotice(_l("LightPro.Detail.Check"));
            var waiting = await room.CheckDetailsAsync(step, token);
            LightPersist();
            return waiting;
        }
        if (job == "delegateDetails")
        {
            if (await NeedDetails(7)) return 7;
            if (draft.Resolutions.Any()) await room.RecapAsync(token);
            return 8;
        }
        if (job == "details")
        {
            if (draft.DetailCheck is { Questions.Length: > 0 } batch) return batch.Step;
            if (draft.Step == 10)
            {
                draft.Intent = LightBriefText();
                _project.Settings.Prompt = draft.Intent;
                await room.StoryAsync("", false, LightPersist, token, alignDetails: true);
                draft.ApprovedVersion = draft.Version;
                room.CompleteDetails(10);
                return 10;
            }
            await room.RecapAsync(token);
            room.CompleteDetails(7);
            return 8;
        }
        if (job == "advice")
        {
            await room.AdviceAsync(token);
            return 7;
        }
        if (job is "answer" or "question" or "options" or "recap")
        {
            if (job == "answer" && draft.Current is { } current)
            {
                var value = draft.Input.Trim();
                if (value.Length == 0) return 7;
                LightChanged();
                if (!await room.ClarifyAsync(value,token)) draft.Decide(value,false);
            }
            if (job != "recap" && draft.NextTopic is { } topic)
            {
                var fallback = LightTopic(topic);
                if (job != "options" && draft.Asked.Count(q => q.Topic == topic) >= 4)
                    draft.Current = new(topic, fallback, [], "");
                else await room.QuestionAsync(fallback, job == "options",token);
                return 7;
            }
            if (await NeedDetails(7)) return 7;
            await room.RecapAsync(token);
            return 8;
        }
        if (job is "story" or "another" or "editStory")
        {
            if (draft.NeedsRecap) await room.RecapAsync(token, keepSuggestion: !draft.Delegated);
            if (draft.Conflict.Length > 0) { draft.Revoke(); return 8; }
            LightNotice(_l("LightPro.ReadingStory"));
            await room.StoryAsync(job == "editStory" ? draft.RevisionText : "", job=="another", LightPersist,token);
            if (await NeedDetails(10)) return 10;
            if (draft.Warnings.Any(x=>!x.Accepted)) draft.Revoke();
            return draft.Automatic ? 11 : 10;
        }
        if (job is not ("scenes" or "revise" or "variant" or "recheck")) throw new InvalidDataException("SongClip.VisualPlanMismatch");
        if (job == "scenes" && draft.Production.Script == null && await NeedDetails(10)) return 10;
        if (draft.InputSnapshot == null)
        {
            var confirmed = await ConfirmStartTimingAsync(LightAttempt(),SongFile,token);
            token.ThrowIfCancellationRequested();
            draft.InputSnapshot = confirmed;
            LightPersist();
        }
        // Older drafts may already have an approved story but no camera rule.
        // Leave an existing score intact, including the author's scene edits.
        if (job == "scenes" && !draft.VocalPolicyChecked && draft.Production.Script == null)
        {
            draft.VocalPolicy = await room.VocalRequestAsync("", token);
            draft.VocalPolicyChecked = true;
            LightPersist();
        }
        var director = new LightDirector(draft.InputSnapshot,_store,studio.Analysis!,draft,studio.GenerateAsync,
            LightPersist,LightProgress,_l);
        if (job == "scenes") await director.PrepareAsync(token);
        else if (job == "recheck")
        {
            await director.RecheckAsync(token);
            if (draft.Production.Issues.FirstOrDefault(i => !i.Accepted) is { } issue)
                draft.SceneIndex = issue.Index - 1;
            draft.RevisionText = "";
        }
        else
        {
            await director.ReviseAsync(draft.SceneIndex + 1, job == "revise" ? draft.RevisionText : "", token);
            draft.RevisionText = "";
        }
        if (draft.Production.Issues.Any(x=> !x.Accepted)) { draft.Revoke(); return 11; }
        return job == "scenes" && (draft.Automatic || !draft.FullReview) ? 12 : 11;
    }

}
