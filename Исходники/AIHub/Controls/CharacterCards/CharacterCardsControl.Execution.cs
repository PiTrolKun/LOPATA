using System.IO;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.CharacterCards;

namespace AIHub.Controls.CharacterCards;

internal sealed partial class CharacterCardsControl
{
    private static void SaveProgress(CardCheckpoint state) =>
        ApplicationBackgroundOperations.Current?.SaveCheckpoint(state);

    private IProgress<int> ProgressFor(string label)
    {
        _status.Text = label;
        _progress.Value = 0;
        _progress.IsIndeterminate = false;
        var current = _attempt;
        return new Progress<int>(value =>
        {
            if (_attempt == current && _status.Text == label)
            {
                _progress.Value = Math.Clamp(value, 0, 100);
                _progress.IsIndeterminate = false;
            }
        });
    }

    private async Task<CardProject> ExecuteAsync(CardEngine engine, CardWork job,
        CardCheckpoint state, string? author, CancellationToken token)
    {
        var store = new CardStore(job.Root);
        var project = job.Project(store);
        if (job.Wardrobe)
        {
            if (project.HasLook(job.Id) || project.Messages.Any(m => m.Id == job.Id)) return project;
            if (project.SelectedId != job.LookId) throw new BackgroundOperationFailedException("Cards.ArchiveChanged");
            project.Draft = "";
            if (job.Action == CardAction.Discuss)
            {
                var basis = await Task.Run(() => job.Reference(store), token);
                Status("Thinking");
                if (state.Reply is null)
                {
                    state.Reply = await engine.DiscussAsync(project, basis, job.Sample, job.Text, token);
                    state.Meter = project.AdvisorMeter;
                    SaveProgress(state);
                }
                project.AdvisorMeter = state.Meter;
                project.Messages.Add(new(Guid.NewGuid().ToString("N"), "user", job.Text));
                project.Messages.Add(new(job.Id, "advisor", state.Reply));
                token.ThrowIfCancellationRequested();
                await Task.Run(() => store.Save(project), token);
                return project;
            }

            var references = await Task.Run(() => job.DressReferences(store, project), token);
            var prompt = state.DressPrompt ??= CardPrompts.Dress(project, job.Text, references.Source);
            if (state.Rendered[0] is null)
            {
                SaveProgress(state);
                state.Rendered[0] = await engine.DressAsync(references, prompt, job.DirectoryFor("look"),
                    job.Seed, ProgressFor(T("Dressing")), token);
                SaveProgress(state);
            }
            var image = state.Rendered[0]!;
            if (await Task.Run(() => references.IsDuplicate(image, token), token))
                throw new BackgroundOperationFailedException("Cards.LookUnchanged");

            var title = string.Join(' ', job.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (title.Length == 0) title = T("FromSample");
            if (title.Length > 42) title = title[..(char.IsHighSurrogate(title[41]) ? 41 : 42)].TrimEnd() + "…";
            project.Messages.Add(new(job.Id, "sent", job.Text.Length == 0 ? T("FromSample") : job.Text, job.Id, prompt));
            project.Messages.Add(new(Guid.NewGuid().ToString("N"), "selected", title, job.Id));
            Status("Saving");
            var png = await Task.Run(() => CardImages.Wardrobe(image, author), token);
            token.ThrowIfCancellationRequested();
            await Task.Run(() => store.Add(project, new(job.Id, title, DateTimeOffset.Now), png), token);
            return project;
        }

        async Task<CardInspection> Inspect(int index, string path, CancellationToken ct)
        {
            _progress.IsIndeterminate = true;
            Status("Inspecting", index + 1);
            return await engine.InspectAsync(project, index, path, ct);
        }

        Task<string> Draw(int index, string path, string? traits, CancellationToken ct)
        {
            var (step, seed) = state.ViewDraw(index, job.Seed);
            var retry = state.RetryCount(index);
            var label = retry == 0 ? string.Format(T("Drawing"), index + 1)
                : string.Format(T("RetryView"), ViewTitle(index), retry + 1, CardCheckpoint.MaxAttempts);
            return engine.DrawViewAsync(project, index, path, job.DirectoryFor(step), seed, ProgressFor(label), ct, traits,
                fromApprovedFront: index == 1 && path == state.Approved[0]);
        }

        var sequence = new CardSequence(job, project, state, Inspect, Draw, SaveProgress,
            (index, path) => ShowView(index, CardImages.Preview(path, 760)));
        if (job.Action == CardAction.Import)
        {
            await sequence.CheckInputAsync(job.Slot, token);
            return project;
        }

        var inputs = await sequence.RunAsync(token);
        Status("Saving");
        var generated = state.Rendered.Any(path => path is not null);
        var bytes = await Task.Run(() => CardImages.Assemble(inputs, author, generated, engine.AdvisorUse), token);
        var baseline = new CardLook(job.Id, T("Base"), DateTimeOffset.Now);
        token.ThrowIfCancellationRequested();
        CardLocations.Remember(store.Root, project.Id);
        await Task.Run(() => store.Add(project, baseline, bytes), token);
        return project;
    }
}
