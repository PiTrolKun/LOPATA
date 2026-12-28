using System.IO;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services.SongClip;

internal sealed partial class SongClipProjectArchive
{
    // A positive list keeps local preferences, completed videos, jobs, export paths, machine
    // names and future machine-specific additions to SongClipProject outside the ZIP.
    private sealed record Draft(string Id, string Name, bool? NewDirection, bool DirectionLocked,
        string? ScreenwriterModel, bool ExternalAgentProject, string Song, string? SongFileName,
        string? ImportedSongSha256, bool IntroEnabled, SongClipReference[] References, string Lyrics,
        string Timings, string Model, SongClipSettings Settings, string? LegacyModel,
        SongClipSettings? LegacySettings, SongClipDenoSettings? UltraSettings)
    {
        public bool IntroAge18 { get; init; }
        public SongClipCredits? Credits { get; init; }

        internal static Draft From(SongClipProject project) => new(project.Id, project.Name, project.NewDirection,
            project.DirectionLocked, project.ScreenwriterModel, project.ExternalAgentProject, project.Song,
            Path.GetFileName(project.SongFileName), project.ImportedSongSha256, project.IntroEnabled,
            SongClipReferences.For(project), project.Lyrics, project.Timings, project.Model,
            project.Settings, project.LegacyModel, project.LegacySettings, project.UltraSettings)
            { IntroAge18 = project.IntroAge18, Credits = project.Credits?.Portable() };

        internal SongClipProject Restore(string id) => new()
        {
            LibraryVersion = Version,
            Id = id,
            Name = Name,
            NewDirection = NewDirection,
            DirectionLocked = DirectionLocked,
            ScreenwriterModel = ScreenwriterModel,
            ExternalAgentProject = ExternalAgentProject,
            Song = Song,
            SongFileName = SongFileName,
            ImportedSongSha256 = ImportedSongSha256,
            IntroEnabled = IntroEnabled,
            IntroAge18 = IntroAge18,
            Credits = Credits,
            Reference = References.FirstOrDefault()?.File ?? "",
            References = References,
            Lyrics = Lyrics,
            Timings = Timings,
            Model = Model,
            Settings = Settings,
            LegacyModel = LegacyModel,
            LegacySettings = LegacySettings,
            UltraSettings = UltraSettings
        };

        internal IEnumerable<Input> Inputs()
        {
            if (Song.Length != 0) yield return new Input("audio", Song, ImportedSongSha256);
            for (int i = 0; i < References.Length; i++)
                yield return new Input($"images/{i + 1:D4}", References[i].File,
                    References[i].Direction?.Reading?.SourceHash);
        }

        internal void Check()
        {
            Credits?.Validate();
            if (Credits?.Results != null) throw new InvalidDataException(Error);
            if (!Guid.TryParseExact(Id, "N", out _) || Name is null || Lyrics is null || Timings is null ||
                Song is null || References is null or { Length: > MaxReferences } ||
                SongFileName is not null && SongFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Settings?.Motion is null || Settings.Prompt is null || Settings.Fps is < 1 or > 240 ||
                !SongClipVariantCatalog.CanGenerateModel(Model, Settings.Motion.Mode) ||
                LegacySettings is not null && (LegacySettings.Motion is null ||
                    !SongClipVariantCatalog.CanGenerateModel(LegacyModel ?? Model, LegacySettings.Motion.Mode)) ||
                ScreenwriterModel is not null && SongClipScreenwriterChoice.All.All(item => item.Id != ScreenwriterModel))
                throw new InvalidDataException(Error);
            SongClipReferences.ValidateDraft(References.FirstOrDefault()?.File ?? "", References);
            foreach (var reference in References)
            {
                if (reference.Direction is null) continue;
                SongClipDirectionReference.Validate(reference);
                if (reference.Direction.Reading is not null && SongClipDirectionReference.Active(reference) is null)
                    throw new InvalidDataException(Error);
            }
            if (References.Any(item => string.Equals(item.File, Song, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException(Error);
            foreach (var input in Inputs()) input.Check();
        }
    }

    private sealed record Input(string Stem, string LogicalName, string? SourceHash)
    {
        internal bool Linked => LogicalName.StartsWith("sources/", StringComparison.Ordinal);
        internal string? ExpectedHash => Linked ? SourceHash : Path.GetFileNameWithoutExtension(LogicalName);

        internal void Check()
        {
            var name = Path.GetFileNameWithoutExtension(LogicalName);
            var extension = Path.GetExtension(LogicalName);
            if (!IsHash(name) || SourceHash is not null && !IsHash(SourceHash) ||
                LogicalName != (Linked ? $"sources/{name}.json" : $"attachments/{name}{extension}") ||
                !Linked && SourceHash is not null && name != SourceHash)
                throw new InvalidDataException(Error);
            if (!Linked) CheckExtension(extension);
        }

        internal void CheckExtension(string extension)
        {
            if (Stem == "audio" ? extension is not (".wav" or ".mp3" or ".flac" or ".m4a" or ".ogg" or ".opus" or ".aac")
                : extension is not (".png" or ".jpg" or ".jpeg" or ".webp"))
                throw new InvalidDataException(Error);
            if (!Linked && Path.GetExtension(LogicalName) != extension) throw new InvalidDataException(Error);
        }
    }

    private sealed record Document(Draft Project, SongClipScreenwriterState? Editor,
        SongClipDirectionStory? Review, SongClipDirectionProduction? Automatic = null);

    private async Task<Document> ReadEditorAsync(SongClipProject project, Draft draft, CancellationToken token)
    {
        var scriptPath = store.Resolve(project.Id, "screenwriter/script.json");
        var reviewRoot = store.Resolve(project.Id, "direction/review");
        var prior = project.LastRun?.Id ?? project.Results.MaxBy(result => result.CreatedUtc)?.Id;
        var productionPath = Guid.TryParseExact(prior, "N", out _)
            ? store.Resolve(project.Id, $"direction/{prior}/render.json") : null;
        if (draft.Song.Length == 0 || draft.NewDirection != true ||
            !File.Exists(scriptPath) && !Directory.Exists(reviewRoot) && !File.Exists(productionPath) &&
            !Directory.Exists(store.Resolve(project.Id, "direction/shared"))) return new(draft, null, null);
        var key = await StoryKeyAsync(store, draft, draft.Id, token);
        var path = store.Resolve(project.Id, $"direction/review/{key}/story.json");
        SongClipDirectionStory? review = null;
        if (File.Exists(path))
        {
            CheckSize(path);
            review = await SongClipDirectionFiles.ReadAsync<SongClipDirectionStory>(path, key, token);
            review.Validate(key, false);
        }
        SongClipScreenwriterState? editor = null;
        if (File.Exists(scriptPath))
        {
            CheckSize(scriptPath);
            var saved = JsonSerializer.Deserialize<SongClipScreenwriterState>(await File.ReadAllBytesAsync(scriptPath, token))
                ?? throw new InvalidDataException(Error);
            // A stale script can belong to a different song, set of pictures or prompt.
            if (saved.Direction?.Story.Source == key) editor = saved;
        }
        // Automatic mode has no editable script file. Preserve its last story and
        // storyboard as project data, never as an instruction to start a render.
        SongClipDirectionProduction? automatic = null;
        var shared = store.Resolve(project.Id, $"direction/shared/{key}.json");
        if (File.Exists(productionPath))
        {
            CheckSize(productionPath);
            var snapshot = store.Resolve(project.Id, $"attempts/{prior}/snapshot.json");
            if (File.Exists(snapshot))
            {
                CheckSize(snapshot);
                var previous = JsonSerializer.Deserialize<SongClipAttempt>(await File.ReadAllBytesAsync(snapshot, token));
                if (previous is { NewDirection: true, ApprovedScript: null } && previous.Id == prior &&
                    previous.ProjectId == project.Id && previous.Song == draft.Song &&
                    SongClipReferences.Same(previous.References, draft.References) &&
                    await SongClipDirectionStory.InputKeyAsync(previous, store, token) == key)
                {
                    using var saved = JsonDocument.Parse(await File.ReadAllBytesAsync(productionPath, token));
                    var binding = saved.RootElement.GetProperty("Source").GetString() ?? throw new InvalidDataException(Error);
                    automatic = await SongClipDirectionFiles.ReadAsync<SongClipDirectionProduction>(productionPath, binding, token);
                    if (SongClipMontageProtocol.InputHash(previous, automatic.Board.Analysis) != binding)
                        throw new InvalidDataException(Error);
                    automatic = automatic with { Story = automatic.Story with { Source = key } };
                }
            }
        }
        else if (File.Exists(shared))
        {
            CheckSize(shared);
            automatic = await SongClipDirectionFiles.ReadAsync<SongClipDirectionProduction>(shared, key, token);
        }
        return new(draft, editor, review, automatic);

        static void CheckSize(string path)
        {
            SafeUpdatePath.RejectLinks(path);
            if (new FileInfo(path).Length > MaxDocument) throw new InvalidDataException(Error);
        }
    }

    private static async Task<string> StoryKeyAsync(SongClipStore storage, Draft draft, string id, CancellationToken token)
    {
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), id, draft.Song,
            draft.References.FirstOrDefault()?.File ?? "", draft.Name, draft.Lyrics, draft.Timings,
            draft.Settings, "", 1)
        {
            NewDirection = true,
            References = draft.References,
            Model = draft.Model,
            PlanningVersion = SongClipVisualProtocol.Version,
            TimingVersion = 1
        };
        var timing = await SongClipSourceMetadata.TryReadVerifiedAsync(storage.Resolve(id, draft.Song), token);
        if (timing is not null) attempt = attempt.WithVerifiedTiming(timing);
        return await SongClipDirectionStory.InputKeyAsync(attempt, storage, token);
    }

    private static async Task RestoreEditorAsync(SongClipStore storage, Document document, string newId,
        IReadOnlyDictionary<string, string> links, CancellationToken token)
    {
        var draft = document.Project;
        // The text review key includes ProjectId. Verify the original first, before rebinding
        // just that key. The screenwriter's immutable content and slot bindings remain intact.
        var hasEditor = document.Editor is not null || document.Review is not null || document.Automatic is not null;
        var original = hasEditor ? await StoryKeyAsync(storage, draft, draft.Id, token) : "";
        Directory.Move(storage.Folder(draft.Id), storage.Folder(newId));
        Relink(storage.Folder(newId), storage.Folder(newId), links);
        if (!hasEditor) return;
        var current = await StoryKeyAsync(storage, draft, newId, token);
        if (document.Automatic is { } automatic)
        {
            automatic.Story.Validate(original, true);
            automatic.Board.Validate(automatic.Board.Analysis);
            SongClipDirectionFiles.Write(storage.Resolve(newId, $"direction/shared/{current}.json"), current,
                automatic with { Story = automatic.Story with { Source = current } });
        }
        if (document.Review is { } review)
        {
            review.Validate(original, false);
            SongClipDirectionFiles.Write(storage.Resolve(newId, $"direction/review/{current}/story.json"),
                current, review with { Source = current });
        }
        if (document.Editor is not { } state) return;
        if (state.Direction is not { } film || !IsHash(state.SourceBinding) ||
            state.Selection < 0 || state.Selection >= Math.Max(1, state.Versions.Count) ||
            state.Versions.Any(version => !Guid.TryParseExact(version.Id, "N", out _) ||
                version.Scenes.Any(scene => scene.Position < 0 || scene.Position >= scene.Revisions.Count)))
            throw new InvalidDataException(Error);
        film.Story.Validate(original, true);
        film.Board.Validate(state.Analysis);
        var changed = new SongClipScreenwriterState
        {
            SourceBinding = state.SourceBinding,
            Analysis = state.Analysis,
            BindingSettings = state.BindingSettings,
            Versions = state.Versions,
            Selection = state.Selection,
            Direction = film with { Story = film.Story with { Source = current } }
        };
        SongClipStore.Atomic(storage.Resolve(newId, "screenwriter/script.json"), changed);
    }
}
