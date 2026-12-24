using System.IO;
using System.Text.Json;
using AIHub.Controls.VideoEditor;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.CharacterCards;
using AIHub.Services.VisualScenario;

namespace AIHub.Controls.CharacterCards;

internal sealed partial class CharacterCardsControl
{
    private bool Prepare(CardAction action)
    {
        var components = _components();
        var exit = ApplicationBackgroundOperations.ExitToken;
        if (CardWork.NeedsAdvisor(action) && !components.AdvisorPresent(VisualComponents.Gemma))
        {
            var window = new VideoPreparationWindow(OwnerWindow, _localize, components.AdvisorName(VisualComponents.Gemma),
                async (download, progress, token) =>
                    await components.PrepareAdvisorAsync(VisualComponents.Gemma, download, progress, token) is not null, exit);
            if (BackgroundUserDecision.ShowDialog(window, OwnerWindow, exit) != true) return false;
        }
        if (action is CardAction.Dress or CardAction.Create && !components.ArtistPresent(VisualComponents.Realism))
        {
            var window = new VideoPreparationWindow(OwnerWindow, _localize, ImageGenerationCatalog.Get(VisualComponents.Realism).Name,
                async (download, progress, token) =>
                    await components.PrepareArtistAsync(VisualComponents.Realism, true, download, progress, token) is not null, exit);
            if (BackgroundUserDecision.ShowDialog(window, OwnerWindow, exit) != true) return false;
        }
        return true;
    }

    private async Task ImportAsync(int slot, bool photo)
    {
        if (!CanEdit || PickImage(photo ? T("Photo") : T("Angle")) is not { } path) return;
        if (_project is not null)
        {
            SaveDraft();
            _project = null;
            ResetWardrobe();
            _engine?.ResetContext();
        }
        if (photo || _sources.Any(s => s?.Photo == true)) _sources = new CardSource?[3];
        _sources[slot] = new(path, photo);
        _hasFailed = false;
        ShowSources();
        UpdateCommands();
        if (Age == 0) { Status("AgeRequired"); return; }
        if (Prepare(CardAction.Import)) await StartAsync(BaseRequest(CardAction.Import, slot));
    }

    private CardWork BaseRequest(CardAction action, int slot = 0) => new(action, _store.Root,
        Guid.NewGuid().ToString("N"), _name.Text.Trim(), Age, IsJunior || _beige.IsChecked == true,
        [.. _sources], Slot: slot) { Gender = Gender };

    private async Task CreateAsync(bool regenerate)
    {
        if (!CanEdit || Age == 0 || string.IsNullOrWhiteSpace(_name.Text)) return;
        if (!Prepare(CardAction.Create)) return;
        var job = BaseRequest(CardAction.Create);
        if (regenerate && _project is not null && _sources.All(s => s is null))
        {
            var sheet = _store.Read(_project.Id, _project.Looks[0].Id);
            var path = Path.Combine(job.DirectoryFor("original"), "front.png");
            var view = CardEngine.SplitViews(WriteReference(job, sheet), ApplicationBackgroundOperations.ExitToken)[0];
            File.WriteAllBytes(path, Convert.FromBase64String(view[(view.IndexOf(',') + 1)..]));
            job.Sources[0] = new(path, true);
        }
        if (regenerate && job.Sources.Any(s => s is not null))
        {
            // A full retry starts from one identity, never from a previous generated side or back.
            var source = job.Sources.First(s => s is not null)!;
            job = job with { Sources = [source with { Photo = true }, null, null] };
        }
        await StartAsync(job);
    }

    private static string WriteReference(CardWork job, byte[] png)
    {
        var path = Path.Combine(job.DirectoryFor("original"), "base.png");
        File.WriteAllBytes(path, png);
        return path;
    }

    private CardWork WardrobeRequest(CardAction action) => new(action, _store.Root, _project!.Id, _project.Name,
        _project.Age, _project.Beige, new CardSource?[3], LookId: _project.SelectedId, Sample: _sample, Text: _input.Text.Trim())
        { Gender = _project.Gender };

    private async Task SendAsync()
    {
        if (!CanEdit || _project is null || !_send.IsEnabled) return;
        var action = _draw.IsChecked == true ? CardAction.Dress : CardAction.Discuss;
        if (!Prepare(action)) return;
        SaveDraft();
        await StartAsync(WardrobeRequest(action));
    }

    internal async Task ManageContextAsync()
    {
        if (!CanManageContext || _project is null) return;
        try
        {
            if (!Prepare(CardAction.Discuss)) return;
            SaveDraft();
            _busy = true;
            UpdateCommands();
            var job = WardrobeRequest(CardAction.Discuss);
            var reference = await Task.Run(() => job.Reference(_store));
            var engine = await GetEngineAsync();
            _warmMode = false;
            await engine.ManageContextAsync(OwnerWindow, _localize, _project, reference, _sample, _store.Save,
                ApplicationBackgroundOperations.ExitToken);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Report(ex); }
        finally { _busy = false; UpdateCommands(); }
    }

    internal async Task RestoreAsync(BackgroundOperationState state, CancellationToken token)
    {
        var job = state.Input.Deserialize<CardWork>() ?? throw new InvalidDataException("Cards.ArchiveInvalid");
        if (state.Project != job.ProjectId || state.Kind != Kind || _busy) throw new InvalidOperationException("Cards.CannotOpen");
        SaveDraft();
        _store = new(job.Root);
        _folder.Text = job.Root;
        var project = job.Project(_store);
        if (job.Wardrobe)
        {
            OpenProject(project, true);
            _draw.IsChecked = job.Action == CardAction.Dress;
            _discuss.IsChecked = job.Action == CardAction.Discuss;
            SetSample(job.Sample);
        }
        else
        {
            NewProject();
            _sources = [.. job.Sources];
            _refreshing = true;
            try
            {
                SetGender(job.Gender);
                _adultChoice = job.Age >= 18 && job.Beige;
                _age.Text = job.Age.ToString();
                _name.Text = job.Name;
                ShowSources();
            }
            finally { _refreshing = false; }
        }
        await StartAsync(job, state, token);
    }

    private async Task StartAsync(CardWork job, BackgroundOperationState? restored = null, CancellationToken token = default)
    {
        if (_busy) return;
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token, ApplicationBackgroundOperations.ExitToken);
        var checkpoint = restored?.Checkpoint?.Deserialize<CardCheckpoint>() ?? new() { WorkId = job.Id };
        if (checkpoint.WorkId != job.Id || checkpoint.Rendered is not { Length: 3 } || checkpoint.Approved is not { Length: 3 } ||
            checkpoint.Inspected is not { Length: 3 } || checkpoint.Retries is not { Length: 3 } ||
            checkpoint.Retries.Any(value => value is < 0 or >= CardCheckpoint.MaxAttempts))
            throw new InvalidDataException("Cards.ArchiveInvalid");
        _attempt = attempt;
        _busy = true;
        _progress.IsIndeterminate = true;
        Status("Preparing");
        UpdateCommands();
        try
        {
            await _retiring;
            var engine = await GetEngineAsync();
            engine.ForceCpu = VisualAdvisor.RequiresCpuRecovery(restored?.Detail);
            engine.Standalone = ImageGenerationResident.RequiresStandalone(restored?.Detail);
            var author = _author();
            var project = await ApplicationBackgroundOperations.RunAsync(Kind, T("Title"), job.ProjectId, job,
                ct => ExecuteAsync(engine, job, checkpoint, author, ct), attempt.Token, restored,
                releaseModels: engine.RetireAsync, notifyOnCompletion: job.Action == CardAction.Import ? false : null);
            if (job.Wardrobe)
            {
                _warmMode = job.Action == CardAction.Dress;
                _warmReady = !engine.Standalone;
            }
            if (job.Action == CardAction.Import)
            {
                var source = checkpoint.Inspected[job.Slot]!;
                _sources[job.Slot] = source;
                if (source.Photo) Status("PhotoReady");
                else if (source.Check?.Matches == true) Status("Valid");
                else Status("Correction", _localize(source.Check!.Reason));
            }
            else
            {
                if (job.Action == CardAction.Dress) SetSample(null);
                OpenProject(project, job.Wardrobe, retainInputs: true);
                if (job.Action == CardAction.Dress) _looksScroll.ScrollToRightEnd();
                if (job.Action == CardAction.Discuss) Status("Replied");
            }
        }
        catch
        {
            if (job.Action == CardAction.Create) _hasFailed = true;
            if (job.Wardrobe && !attempt.IsCancellationRequested)
            {
                _warmMode = null;
                _warmReady = false;
            }
            throw;
        }
        finally
        {
            _attempt = null;
            _busy = false;
            UpdateCommands();
            if (!IsVisible && !ApplicationBackgroundOperations.PreserveHiddenWork) await ReleaseAsync();
        }
    }
}
