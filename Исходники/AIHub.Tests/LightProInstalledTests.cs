using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class LightProInstalledTests
{
    public TestContext TestContext { get; set; } = null!;
    private const string Idea = "У пустого маяка под дождём взрослая женщина в синем пальто кладёт " +
        "единственный латунный ключ в ладонь мужчины в охристом пальто. Он сжимает ключ, она уходит " +
        "с пустыми руками. В финале ключ остаётся у мужчины. Кинематографично, без других людей.";

    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task InstalledGemmaPreparesAndChecksTheKeyHandover()
    {
        if (Environment.GetEnvironmentVariable("AIHUB_LIGHTPRO_SMOKE") is not { Length: > 0 } directory)
        {
            Assert.Inconclusive("Set AIHUB_LIGHTPRO_SMOKE to an isolated local run directory.");
            return;
        }
        Assert.IsTrue(Path.IsPathFullyQualified(directory));
        var root = Path.GetFullPath(directory);
        var original = Path.Combine(AppDataPaths.RuntimeDirectory, "Research", "LightPRO_20261229");
        Assert.IsFalse((Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar)
            .StartsWith(original + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        Directory.CreateDirectory(root);
        var gate = new object();
        void Log(string message)
        {
            lock (gate) File.AppendAllText(Path.Combine(root, "progress.log"),
                $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }

        var token = TestContext.CancellationToken;
        using var audit = ComponentAudit.UseTestStore(ComponentAudit.StoreDirectory, enabled: false);
        using var operation = ComponentAudit.CaptureOperation();
        var previousGate = ComponentLicenseGate.ConfirmAsync;
        var previousEngine = EngineSetSelection.ActiveId;
        ComponentLicenseGate.ConfirmAsync = ExistingConsentOnly;
        try
        {
            // Use the installed selection only inside this test process. Do not initialize, migrate or save settings.
            var selection = Path.Combine(AppDataPaths.BaseDirectory, "engine-sets.json");
            if (File.Exists(selection))
            {
                var engines = JsonSerializer.Deserialize<EngineSetState>(File.ReadAllText(selection), EngineSetCatalog.JsonOptions)!;
                EngineSetSelection.Publish(engines.ActiveId, EngineSetSelection.RecommendedId);
            }
            var models = LetItOutModel.ModelsRoot(new StorageSettingsStore().Read())
                ?? throw new InvalidDataException("No installed models directory.");
            Log($"lightPRO · {EngineSetSelection.ActiveId} · {models}");
            if (Environment.GetEnvironmentVariable("AIHUB_LIGHTPRO_REHEARSE") is { Length: > 0 } document)
            {
                await RehearseAsync(root, document, Log, token);
                return;
            }
            var store = new SongClipStore(Path.Combine(root, "projects"));
            var project = store.List(includeHidden: true).SingleOrDefault();
            if (project is null)
            {
                project = SongClipProject.CreateDraft();
                project.Model = H3MusicRunner.ModelId;
                project.Name = "Ключ у маяка";
                project.Song = await store.ImportAsync(project.Id, Path.Combine(original, "clips", "give01", "song.wav"), token);
                project.References = [];
                project.IntroEnabled = true;
                project.Credits = new(true);
                project.UltraSettings = SongClipUltra.Create("RV91", 3840, 2160, SongClipLipSync.Enhanced);
                project.Settings = project.Settings with { Deno = project.UltraSettings, Fps = 24, Seed = 140 };
                project.LightPro = new() { Step = 5, Idea = Idea, Materials = new() { Instrumental = true, Title = project.Name } };
                if (Environment.GetEnvironmentVariable("AIHUB_LIGHTPRO_PICTURE") is {Length:>0} photo)
                {
                    var image = await store.ImportAsync(project.Id,photo,token);
                    var card = new LightCard { Category = "object", Name = "Латунный ключ",
                        Role = "Единственный ключ в обеих сценах", Files = [image],
                        Keep = "Форма и цвет ключа", Events =
                        [
                            new() { Action = "Женщина передаёт ключ мужчине", Result = "Ключ лежит на ладони мужчины",
                                Order = 1, Start = 0, End = 4 },
                            new() { Action = "Мужчина сжимает ключ в кулаке", Result = "Ключ остаётся у мужчины",
                                Order = 2, Start = 4, End = 7 }
                        ] };
                    project.LightPro.Materials.Cards.Add(card);
                    project.Reference = image;
                    project.References = [SongClipDirectionReference.Create(image,card.Role,
                        new() { Name = card.Name, Category = "object", EntityId = card.Id, Rules = card.Keep })];
                }
                store.Save(project);
            }
            Assert.AreEqual(Idea, project.LightPro?.Idea, "Use a dedicated smoke-test directory.");
            await PrepareAndCheckAsync(root, models, project, store, Log, token);
        }
        catch (Exception ex) { Log(ex.ToString()); throw; }
        finally
        {
            EngineSetSelection.Publish(previousEngine, EngineSetSelection.RecommendedId);
            ComponentLicenseGate.ConfirmAsync = previousGate;
        }
    }

    // Load the author's inputs read-only. Only a separate rehearsal directory receives the new score.
    private static async Task RehearseAsync(string root, string document, Action<string> log, CancellationToken token)
    {
        var source = new FileInfo(document);
        Assert.AreEqual("project.json", source.Name);
        var folder = source.Directory!;
        Assert.IsFalse((root + Path.DirectorySeparatorChar).StartsWith(
            folder.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        var before = await H3MontageBinding.HashAsync(document, token);
        var store = new SongClipStore(folder.Parent!.FullName);
        var project = store.Load(folder.Name);
        var draft = project.LightPro!;
        var attempt = draft.InputSnapshot!;
        var old = draft.Production.Script!;
        await old.ValidateAsync(attempt, store, token);
        draft.Revoke();
        draft.Production = new();
        var lang = new LocalizationService();
        lang.Load("ru");
        void Save() => SongClipStore.Atomic(Path.Combine(root, "rehearsal.json"), draft.Production);
        void Report(double fraction, string message) => log($"{fraction:P1} {message}");
        await using var studio = new LightStudio(project, store, true);
        if (Environment.GetEnvironmentVariable("AIHUB_LIGHTPRO_LANG_CHECK") == "1")
        {
            await studio.WarmAsync(attempt, token);
            foreach (var language in new[] { "ru", "en" })
            {
                lang.Load(language);
                var tester = new LightDirector(attempt, store, old.Analysis, draft, studio.GenerateAsync,
                    () => throw new InvalidOperationException(), Report, lang.T);
                var lines = language == "ru"
                    ? new[] { "The required result in shot 20 conflicts with the approved story. She is making a female figure.",
                        "Correct the required outcome in the card for shot 20." }
                    : new[] { "Результат сцены 20 противоречит сюжету. Героиня создаёт женскую фигурку.",
                        "Уточните обязательный результат в карточке для сцены 20." };
                var result = await tester.ExplainAsync(lines, token);
                Assert.IsTrue(result.All(s => LightRules.AuthorText(s, language == "ru") && s.Contains("20")));
                log(language + " · " + string.Join(" / ", result));
            }
            Assert.AreEqual(before, await H3MontageBinding.HashAsync(document, token));
            return;
        }
        studio.Analysis = await H3MontageRunner.AnalyzeForScreenwriterAsync(attempt, store,
            Path.Combine(root, "music"), Report, token);
        await studio.WarmAsync(attempt, token);
        var director = new LightDirector(attempt, store, studio.Analysis, draft, studio.GenerateAsync, Save, Report, lang.T);
        await director.PrepareAsync(token);
        var state = draft.Production;
        Assert.IsNotNull(state.Script);
        Assert.IsNotEmpty(state.Scenes);
        Assert.AreEqual(old.Analysis.DurationSeconds, state.Script.Analysis.DurationSeconds, .001);
        Assert.AreEqual(state.Script.Plan.Shots.Length, state.Scenes.Length);
        Assert.AreEqual(before, await H3MontageBinding.HashAsync(document, token));
        log($"Rehearsed {state.Scenes.Length} shots, {state.Issues.Length} issues. Source unchanged.");
    }

    private static async Task PrepareAndCheckAsync(string root, string models, SongClipProject project, SongClipStore store,
        Action<string> log, CancellationToken token)
    {
        var draft = project.LightPro!;
        var locale = new LocalizationService();
        locale.Load("ru");
        void Report(double fraction, string message) => log($"{fraction:P1} {message}");
        void Save() => store.Save(project);
        void Step(int step, string text) { draft.Step = step; Save(); log($"{step}/12 · {text}"); }
        var song = store.Resolve(project.Id, project.Song);
        var hash = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(song, token);
        if (draft.SongHash.Length != 0) Assert.AreEqual(draft.SongHash, hash);
        draft.SongHash = hash;
        var attempt = draft.InputSnapshot ?? SongClipDeno.ForNewAttempt(new(Guid.NewGuid().ToString("N"),
            project.Id, project.Song, project.Reference, project.Name, project.Lyrics, project.Timings, project.Settings,
            models, new ModelDownloadSettings().MaximumParallelConnections)
        {
            LightPro = true, Model = project.Model, TimingVersion = 1, PlanningVersion = 1, NewDirection = true,
            References = project.References, MaintenanceComfy = VideoH3RuntimeCatalog.UsesMaintenanceComfy
        });
        Assert.AreEqual(models, attempt.ModelsRoot);
        log($"Проект {project.Id} · шаг {draft.Step} · {song}");
        await using (var studio = new LightStudio(project, store, true))
        {
            if (Environment.GetEnvironmentVariable("AIHUB_LIGHTPRO_REVISE") == "1")
            {
                var existing = draft.Production;
                Assert.IsNotNull(existing.Script);
                Assert.AreEqual(2, existing.Scenes.Length);
                Assert.IsNotNull(draft.InputSnapshot);
                studio.Analysis = await H3MontageRunner.AnalyzeForScreenwriterAsync(attempt, store,
                    store.Resolve(project.Id, "lightpro/audio/" + hash), Report, token);
                await studio.WarmAsync(attempt, token);
                var edit = new LightDirector(draft.InputSnapshot, store, studio.Analysis, draft,
                    studio.GenerateAsync, Save, Report, locale.T);
                await edit.ReviseAsync(2, "Камера неподвижна. Весь план крупно показана ладонь мужчины, " +
                    "которая сжимает латунный ключ в кулаке. Женщина в синем уходит вдали в расфокусе.", token);
                var edited = draft.Production;
                Assert.AreEqual(2, edited.Scenes.Length);
                Assert.AreEqual(existing.Scenes[0].Prompt, edited.Scenes[0].Prompt);
                Assert.AreNotEqual(existing.Scenes[1].Prompt, edited.Scenes[1].Prompt);
                CollectionAssert.Contains(edited.UserEdits, 2);
                log($"Первая сцена сохранена. Камера второй сцены · {edited.Scenes[1].Camera}");
            }
            else if (draft.Production.Script is null)
            {
                log("Анализ звука");
                studio.Analysis = await H3MontageRunner.AnalyzeForScreenwriterAsync(attempt, store,
                    store.Resolve(project.Id, "lightpro/audio/" + hash), Report, token);
                draft.Materials.Duration = studio.Analysis.DurationSeconds;
                if (attempt.References is {Length:>0})
                {
                    int count = 0;
                    await studio.ReadImagesAsync((i,n) => { count++; log($"Изображение {i}/{n}"); },Save,token);
                    await studio.ReadImagesAsync((i,n) => count++,Save,token);
                    Assert.IsTrue(count <= attempt.References.Length);
                    Assert.IsTrue(project.LightPro!.Materials.Cards.All(c=>c.Description.Length>0));
                    log($"Анализ завершён · прочитано заново {count}");
                }
                log($"Gemma · {draft.Materials.Duration:0.##} с");
                await studio.WarmAsync(attempt, token);
                var room = studio.Room;
                if (draft.MaterialSummary.Length == 0)
                {
                    Step(5, "Материалы");
                    await room.SummarizeMaterialsAsync(token);
                    draft.MaterialKey = SongClipMontageProtocol.Hash(new { draft.SongHash, project.Lyrics, project.Timings, draft.Materials });
                    Save();
                }
                if (draft.Understanding.Length == 0)
                {
                    Step(6, "Осмысление");
                    var remaining = await studio.RemainingAsync(token);
                    log($"Контекст {studio.Capacity} · запас {remaining}");
                    Assert.IsTrue(remaining >= 0);
                    await room.UnderstandAsync(token);
                    Save();
                }
                if (draft.ApprovedVersion == 0)
                {
                    Step(7, "Обсуждение");
                    if (draft.Decisions.Count == 0 && draft.NextTopic is { } topic)
                    {
                        var fallback = locale.T("LightPro.Topics").Split('·')[Array.IndexOf(LightRoom.Topics, topic)];
                        await room.QuestionAsync(fallback, false, token);
                        log(draft.Current!.Question);
                        draft.Decide("", true);
                        Save();
                    }
                    Step(8, "Замысел");
                    draft.Delegated = true;
                    await room.RecapAsync(token);
                    Save();
                    Assert.AreEqual("", draft.Conflict, draft.Conflict);
                    draft.Intent = string.Join("\n", draft.Idea, locale.T("LightPro.Proposal"), draft.Suggestion, locale.T("LightPro.Delegate"));
                    draft.ApprovedVersion = draft.Version;
                    draft.Record("approved", draft.Intent);
                    project.Settings.Prompt = draft.Intent;
                    Step(9, "16:9 · Детали+ · 4K");
                }
                if (!draft.StoryChecked)
                {
                    Step(10, "Сюжет и проверка логики");
                    await room.StoryAsync("", false, Save, token);
                    Assert.IsFalse(string.IsNullOrWhiteSpace(draft.Story));
                }
                // This synthetic author keeps the original story and scenes, with any warnings visible in the log.
                foreach (var warning in draft.Warnings.Where(x => !x.Accepted)) log($"Замечание к сюжету · {warning}");
                draft.Warnings = draft.Warnings.Select(x => x with { Accepted = true }).ToArray();
                if (draft.InputSnapshot == null)
                {
                    var timing = await SongClipSourceMetadata.TryReadVerifiedAsync(song, token);
                    draft.InputSnapshot = timing == null ? attempt : attempt.WithVerifiedTiming(timing);
                }
                Step(11, "Режиссура и камера");
                var director = new LightDirector(draft.InputSnapshot, store, studio.Analysis, draft, studio.GenerateAsync, Save, Report, locale.T);
                await director.PrepareAsync(token);
            }
            var review = new LightDirector(draft.InputSnapshot!, store, draft.Production.Script!.Analysis, draft,
                studio.GenerateAsync, Save, Report, locale.T);
            foreach (var issue in draft.Production.Issues.Where(x => !x.Accepted))
            {
                log($"Замечание к сцене · {issue}");
                review.AcceptIssue(issue.Index);
            }
        }
        Step(12, "Проверка");
        var state = draft.Production;
        Assert.IsTrue(state.Scenes.Length > 0);
        var notes = state.Scenes.ToDictionary(s => s.Index, s => string.Join("\n", s.Voices, s.Cast, s.Action, s.Result, s.Camera));
        var ready = draft.InputSnapshot! with { ApprovedScript = state.Script, InspectionNotes = new(draft.Story, notes) };
        Assert.AreEqual(draft.Intent, ready.Settings.Prompt);
        await SongClipResources.CheckH3AudioAsync(song, token);
        await LightDirector.VerifyAsync(ready, store, state, token);
        var document = new SongClipInspectionDocument(ready, SongClipInspection.Initial(ready), locale.T);
        await File.WriteAllTextAsync(Path.Combine(root, "inspection.md"), document.Markdown(SongClipInspectionDocument.Part.Both), token);
        store.EnsureAttemptSnapshot(ready);
        log($"Проверено · {ready.Id} · сцен {state.Scenes.Length}");
        if (Environment.GetEnvironmentVariable("AIHUB_LIGHTPRO_RENDER") != "1") return;
        var result = project.Results.SingleOrDefault();
        if (result == null)
        {
            project.PendingAttemptId = ready.Id;
            Save();
            log("H3 · старт");
            result = await H3MusicRunner.RunAsync(ready, store, Report, token);
            project.Results.Add(result);
            project.PendingAttemptId = "";
            Save();
        }
        Assert.AreEqual(SongClipRunMode.LightPro, result.RunMode);
        Assert.IsTrue(result.LightPro);
        var output = store.Resolve(project.Id, result.File);
        using var probe = await VideoRuntime.ProbeAsync(output, token);
        var tracks = probe.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var video = tracks.Single(stream => stream.GetProperty("codec_type").GetString() == "video");
        Assert.AreEqual(3840, video.GetProperty("width").GetInt32());
        Assert.AreEqual(2160, video.GetProperty("height").GetInt32());
        Assert.IsTrue(tracks.Any(stream => stream.GetProperty("codec_type").GetString() == "audio"));
        Assert.AreEqual(result.RunMode, H3MusicResultValidation.Provenance(probe.RootElement)?.SongClipMode);
        log($"Проверено · {output}");
    }

    private static Task ExistingConsentOnly(IReadOnlyList<string> ids, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var service = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"),
            Path.Combine(AppDataPaths.BaseDirectory, "Licenses", "receipts.json"));
        var receipts = service.ReadReceipts();
        var entries = service.Entries;
        foreach (var id in ComponentLicenseService.ExpandSelection(ids, entries))
        {
            var entry = entries.Single(item => item.Id == id);
            if (!receipts.Any(receipt => receipt.Id == entry.Id && receipt.Terms == entry.Terms))
                throw new InvalidOperationException("Existing consent required for: " + id);
        }
        return Task.CompletedTask;
    }
}
