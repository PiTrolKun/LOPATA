using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class LightVocalRunTests
{
    public TestContext TestContext { get; set; } = null!;

    // Fixture: a copy of a completed lightPRO draft with photographed singers and
    // an explicit request to keep them in view during their parts. No rendering.
    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task RehearseVisibleVocalsOnExistingCut()
    {
        if (Environment.GetEnvironmentVariable("AIHUB_LIGHT_VOCAL_PROJECT") is not { Length: > 0 } source ||
            Environment.GetEnvironmentVariable("AIHUB_LIGHT_VOCAL_REPORT") is not { Length: > 0 } report)
        {
            Assert.Inconclusive("Укажите копию проекта и отдельную папку отчёта через AIHUB_LIGHT_VOCAL_PROJECT и AIHUB_LIGHT_VOCAL_REPORT.");
            return;
        }
        Assert.IsTrue(Path.IsPathFullyQualified(source) && Path.IsPathFullyQualified(report));
        var document = new FileInfo(Directory.Exists(source) ? Path.Combine(source, "project.json") : source);
        Assert.AreEqual("project.json", document.Name);
        var folder = document.Directory!;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(report));
        Assert.IsFalse((root + Path.DirectorySeparatorChar).StartsWith(
            folder.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        var token = TestContext.CancellationToken;
        var hash = await H3MontageBinding.HashAsync(document.FullName, token);
        Directory.CreateDirectory(root);
        void Log(string message) => File.AppendAllText(Path.Combine(root, "progress.log"),
            $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        using var audit = ComponentAudit.UseTestStore(ComponentAudit.StoreDirectory, enabled: false);
        using var operation = ComponentAudit.CaptureOperation();
        var previousGate = ComponentLicenseGate.ConfirmAsync;
        var previousEngine = EngineSetSelection.ActiveId;
        ComponentLicenseGate.ConfirmAsync = ExistingConsentOnly;
        try
        {
            var selection = Path.Combine(AppDataPaths.BaseDirectory, "engine-sets.json");
            if (File.Exists(selection))
            {
                var engines = JsonSerializer.Deserialize<EngineSetState>(File.ReadAllText(selection), EngineSetCatalog.JsonOptions)!;
                EngineSetSelection.Publish(engines.ActiveId, EngineSetSelection.RecommendedId);
            }
            var store = new SongClipStore(folder.Parent!.FullName);
            var project = store.Load(folder.Name);
            var draft = project.LightPro!;
            var attempt = draft.InputSnapshot!;
            var state = draft.Production;
            var old = state.Script!;
            await old.ValidateAsync(attempt, store, token);
            Log($"Движки {EngineSetSelection.ActiveId} · исходных сцен {old.Plan.Shots.Length} · SHA-256 {hash}");
            var lang = new LocalizationService();
            lang.Load("ru");
            await using var studio = new LightStudio(project, store, true) { Analysis = old.Analysis };
            await studio.WarmAsync(attempt, token);
            var room = new LightRoom(project, old.Analysis, studio.GenerateAsync, true);
            // Restart the story in memory only. Reuse the saved staging and cut below
            // to isolate the effect of the new vocal rule on the exact same shots.
            draft.Change(9);
            Log("Gemma · разбор замысла и проверка сюжета");
            await room.StoryAsync("", false, () => { }, token);
            SongClipStore.Atomic(Path.Combine(root, "story.json"), new { draft.Story, draft.VocalPolicy, draft.Warnings });
            Assert.IsNotNull(draft.VocalPolicy);
            async Task<VideoStructuredAnswer> Stage(string system, string input, object schema, int limit,
                bool thinking, CancellationToken cancellation)
            {
                var response = await studio.GenerateAsync(system, input, schema, limit, thinking, cancellation);
                File.AppendAllText(Path.Combine(root, "staging.jsonl"), JsonSerializer.Serialize(response.Text) + Environment.NewLine);
                return response;
            }
            var director = new LightDirector(attempt, store, old.Analysis, draft, Stage,
                () => { }, (fraction, message) => Log($"{fraction:P1} {message}"), lang.T);
            var song = SongClipVisualProtocol.Source(attempt);
            if (int.TryParse(Environment.GetEnvironmentVariable("AIHUB_LIGHT_VOCAL_RESTAGE"), out var index))
            {
                Log($"Повторная постановка и камера для сцены {index}");
                (state, _) = await director.RevisedCutAsync(state, index, "", token);
                SongClipStore.Atomic(Path.Combine(root, "camera.json"), state.Cameras[index - 1]);
            }
            var plan = director.Plan(state, song);
            SongClipStore.Atomic(Path.Combine(root, "plan.json"), plan);
            var script = old with { Plan = plan, ScoreBoard = state.Board };
            await script.ValidateAsync(attempt, store, token);
            Log("H3 · составление заданий без запуска видео");
            var commands = await LightDirector.CompileAsync(attempt, store, script, token);
            SongClipStore.Atomic(Path.Combine(root, "commands.json"), commands);
            Assert.HasCount(old.Analysis.Slots.Length, commands);
            var scenes = director.Describe(state, plan, commands);
            SongClipStore.Atomic(Path.Combine(root, "scenes.json"), scenes);
            var pictures = SongClipReferences.For(attempt);
            var checks = old.Analysis.Slots.Select((slot, i) =>
            {
                var shot = plan.Shots[i];
                var command = commands[i];
                var spans = LightDirector.Slice(draft.Materials, slot.StartSeconds, slot.EndSeconds)
                    .Where(v => v.Confirmed && v.Parts.Length > 0).ToArray();
                var parts = spans.SelectMany(v => v.Parts).Distinct().ToArray();
                var missing = parts.Where(part => !shot.ReferenceIndices.Any(n =>
                    pictures[n - 1].Kind == "performer" && draft.Materials.Cards.Any(c =>
                        c.Parts.Contains(part) && c.Files.Contains(pictures[n - 1].File, StringComparer.OrdinalIgnoreCase)))).ToArray();
                var directed = command.Contains("Follow the audible vocal only at ", StringComparison.Ordinal);
                var times = spans.All(v => command.Contains(FormattableString.Invariant(
                    $"{v.Start:0.0000} to {v.End:0.0000} seconds for "), StringComparison.Ordinal));
                var valid = parts.Length == 0 ? !directed : shot.PerformerVisible && missing.Length == 0 && directed && times
                    && !command.Contains("performer-free B-roll", StringComparison.OrdinalIgnoreCase);
                var label = scenes[i].Voices;
                return new { slot.Index, slot.StartSeconds, slot.EndSeconds, spans, missing, label, shot.ReferenceIndices,
                    shot.ShotSize, previous = LightDirector.VoiceMode(old.Plan.Shots[i].Prompt), directed, valid };
            }).ToArray();
            SongClipStore.Atomic(Path.Combine(root, "checks.json"), checks);
            var vocals = checks.Count(c => c.spans.Length > 0);
            var failed = checks.Where(c => !c.valid).Select(c => c.Index).ToArray();
            Log($"Сцен {checks.Length} · с вокалом {vocals} · с указанием петь {checks.Count(c => c.directed)} · ошибок {failed.Length}");
            Assert.IsGreaterThan(0, vocals);
            Assert.IsEmpty(failed, "Проверьте сцены " + string.Join(", ", failed));
        }
        catch (Exception ex) { Log(ex.ToString()); throw; }
        finally
        {
            EngineSetSelection.Publish(previousEngine, EngineSetSelection.RecommendedId);
            ComponentLicenseGate.ConfirmAsync = previousGate;
            Assert.AreEqual(hash, await H3MontageBinding.HashAsync(document.FullName, token));
        }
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
                throw new InvalidOperationException("Для компонента требуется согласие владельца · " + id);
        }
        return Task.CompletedTask;
    }
}
