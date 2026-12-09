using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class LiteraryResidentNativeTests
{
    [TestMethod, TestCategory("Native")]
    public async Task SavedProjectsReuseEncoderAndTextModelWithoutSharingSources()
    {
        var root = Environment.GetEnvironmentVariable("LOPATA_LITERARY_WARM_STAND");
        var source = Environment.GetEnvironmentVariable("LOPATA_LITERARY_WARM_PROJECT");
        var other = Environment.GetEnvironmentVariable("LOPATA_LITERARY_WARM_OTHER");
        if (root is null || source is null || other is null) { Assert.Inconclusive("Requires two saved test projects and a new stand directory."); return; }
        Assert.IsFalse(Directory.Exists(root), "Use a fresh stand directory.");
        Directory.CreateDirectory(root);
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(25));
        var token = limit.Token;
        var previousGate = ComponentLicenseGate.ConfirmAsync;
        var licenses = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"),
            Path.Combine(AppDataPaths.BaseDirectory, "Licenses", "receipts.json"));
        ComponentLicenseGate.ConfirmAsync = (ids, ct) => licenses.EnsureAsync(
            ComponentLicenseService.ExpandSelection(ids, licenses.Entries), _ => Task.FromResult(false), ct);
        var first = CopyProject(source, "first");
        var second = CopyProject(other, "second");
        Assert.AreNotEqual(first.ProjectId, second.ProjectId);
        var referenceOne = Path.Combine(root, "Ладога.txt");
        var referenceTwo = Path.Combine(root, "Маяк.txt");
        var otherReference = Path.Combine(root, "Библиотека.txt");
        File.WriteAllText(referenceOne, "В описи Ладожской пристани сказано: запасной ключ от северного склада хранится в синем ящике под лестницей. Пароль для передачи ключа — василёк.");
        File.WriteAllText(referenceTwo, "Смотритель маяка зажигает фонарь в половине десятого. Для сигнала используется зелёное стекло.");
        File.WriteAllText(otherReference, "В тестовом фонде библиотеки ключ от читального зала хранится в красной шкатулке у окна.");
        var activeEngine = EngineSetSelection.ActiveId;
        var recommendedEngine = EngineSetSelection.RecommendedId;
        try
        {
            // The test can use an already installed backend set without changing the app's selection.
            var engine = Environment.GetEnvironmentVariable("LOPATA_LITERARY_WARM_ENGINE_SET");
            if (engine is null) await EngineSetService.Shared.InitializeAsync(token);
            else EngineSetSelection.Publish(engine, recommendedEngine);
            await Save("backend", new { engineSet = EngineSetSelection.ActiveId, qdrant = new QdrantOptions().Executable });
            await Index(first, [referenceOne, referenceTwo]);
            var search = new LiteraryRagReader(first);
            var key = await Timed("first-search", () => search.SearchScopedAsync("ключ от северного склада Ладога", true, "", false, token));
            var signal = await Timed("second-search", () => search.SearchScopedAsync("когда зажигают фонарь маяка и какой цвет сигнала", true, "", false, token));
            StringAssert.Contains(key, "василёк");
            StringAssert.Contains(signal, "зелёное");
            var embedPid = EncoderPid(first.Directory);
            await using (var retirement = new TextSession(first.Directory))
            {
                var runtime = retirement.Runtime;
                var writerTarget = "Под лестницей она заметила синий ящик.";
                Dictionary<string, ParagraphSelection> references = new() { ["rag/reference"] = new() { Selected = true } };
                var question = "Где хранится запасной ключ от северного склада Ладожской пристани? Ответь по найденной справке, укажи её название.";
                await Ask("first-advisor", LiteraryChatProfile.Advisor, "Find", question, "", references);
                var pid = runtime.Endpoint;
                await Ask("writer", LiteraryChatProfile.Writer, "Rewrite", "Перефразируй это предложение. Сохрани синий ящик и лестницу.", writerTarget, []);
                Assert.AreEqual(pid, runtime.Endpoint, "Writer restarted the text model.");
                await Ask("repeat-advisor", LiteraryChatProfile.Advisor, "Find", "Что в справке сказано о сигнале маяка?", "", references);
                Assert.AreEqual(pid, runtime.Endpoint, "Advisor restarted the text model.");
                Assert.AreEqual(embedPid, EncoderPid(first.Directory), "Starting the text model retired the project encoder.");
                var history = new[] { new StudioContextItem("approved", "User", "Окончательное решение автора: ящик синий, находится под лестницей. Старую задумку о зелёном ящике отменяем."),
                    new StudioContextItem("options", "Advisor", string.Concat(Enumerable.Repeat("Отклонённый вариант: зелёный ящик на чердаке. ", 45))) };
                var summary = await runtime.CompactStudioContextAsync(new("stand", "test", LiteraryChatProfile.Advisor, history),
                    StudioContextMethod.Retelling, .35, new Inline<StudioCompactionProgress>(_ => { }), token);
                await Save("compaction", summary);
                Assert.IsTrue(summary.AfterTokens < summary.BeforeTokens);
                Assert.AreEqual(pid, runtime.Endpoint);

                if (Environment.GetEnvironmentVariable("LOPATA_LITERARY_WARM_AUTO_CHECK") == "1")
                {
                    // Bound the fit planner in this test process while keeping the real model and tokenizer.
                    var capacity = typeof(LiteraryChatRuntime).GetField("_contextCapacity", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    var realCapacity = runtime.ContextCapacity;
                    capacity.SetValue(runtime, Math.Min(realCapacity, 6144));
                    try
                    {
                        var conversation = new StudioMessage[]
                        {
                            new() { Role = "Advisor", Text = string.Concat(Enumerable.Repeat("Отклонённый вариант Советника: хранить зелёный ящик на чердаке. ", 475)) },
                            new() { Role = "User", Text = history[0].Text },
                            new() { Role = "User", Text = "Цвет и место утверждены окончательно." },
                            new() { Role = "Advisor", Text = "Принято, новых событий не добавляю." }
                        };
                        await Ask("automatic-compaction-advisor", LiteraryChatProfile.Advisor, "Discuss",
                            "Напомни только утверждённые цвет и место ящика.", "", [], conversation);
                        var diagnostics = Path.Combine(first.Directory, "Diagnostics", "LiteraryDetailed");
                        Assert.IsTrue(Directory.EnumerateFiles(diagnostics, "*.jsonl", SearchOption.AllDirectories)
                            .Any(path => File.ReadLines(path).Any(line => line.Contains("automatic_context_compaction\"", StringComparison.Ordinal))));
                        Assert.AreEqual(pid, runtime.Endpoint);
                    }
                    finally { capacity.SetValue(runtime, realCapacity); }
                }

                async Task Ask(string name, LiteraryChatProfile role, string action, string task, string target,
                    Dictionary<string, ParagraphSelection> selection, IReadOnlyList<StudioMessage>? history = null)
                {
                    var receipts = new List<ParagraphReceipt>();
                    var request = new StudioRequest(new(role, task, first, [], selection, "", "stand"), action, history ?? [], [], "", target, [], false);
                    var watch = Stopwatch.StartNew();
                    var reply = await runtime.StudioAsync(request, key => key, receipts.Add, _ => { },
                        new Inline<ModelStreamChunk>(_ => { }), token);
                    await Save(name, new { seconds = watch.Elapsed.TotalSeconds, endpoint = runtime.Endpoint, reply, receipts });
                    Assert.IsFalse(string.IsNullOrWhiteSpace(reply.Text));
                    Assert.IsTrue(reply.Evidence.Complete, JsonSerializer.Serialize(receipts));
                    if (selection.Count > 0) Assert.IsTrue(reply.Evidence.Materials.Count > 0);
                }
            }
            await Index(second, [otherReference]);
            Assert.AreNotEqual(embedPid, EncoderPid(second.Directory));
            var isolated = await Timed("second-project-search", () => new LiteraryRagReader(second).SearchScopedAsync("где хранится ключ", true, "", false, token));
            StringAssert.Contains(isolated, "красной");
            Assert.IsFalse(isolated.Contains("василёк", StringComparison.OrdinalIgnoreCase));
            var reopened = await Timed("reopened-first-search", () => search.SearchScopedAsync("опись ключа и пароль для выдачи", true, "", false, token));
            StringAssert.Contains(reopened, "василёк");
            Assert.IsTrue(File.Exists(Path.Combine(first.Directory, "Rag", "Source", "manifest.json")));
        }
        finally
        {
            await LiteraryEmbeddingWorker.Shared.RetireAsync();
            EngineSetSelection.Publish(activeEngine, recommendedEngine);
            ComponentLicenseGate.ConfirmAsync = previousGate;
        }

        LiteraryEditorSnapshot CopyProject(string input, string name)
        {
            var copy = Path.Combine(root, name);
            Directory.CreateDirectory(Path.Combine(copy, "chapters"));
            File.Copy(Path.Combine(input, "project.json"), Path.Combine(copy, "project.json"));
            foreach (var file in Directory.EnumerateFiles(Path.Combine(input, "chapters")))
                if (Path.GetFileName(file) != ".lock") File.Copy(file, Path.Combine(copy, "chapters", Path.GetFileName(file)));
            var layout = new LiteraryProjectLayout(copy);
            layout.Initialize(); layout.CommitLayout();
            var chapters = new LiteraryChapterStore(copy);
            chapters.Open();
            return LiteraryEditorSnapshot.Capture(layout.ProjectId, copy, chapters.Index, File.ReadAllText(chapters.FilePath), false);
        }

        async Task Index(LiteraryEditorSnapshot project, string[] paths)
        {
            var watch = Stopwatch.StartNew();
            await using var index = new LiterarySourceIndex(embedding: new GigaSourceEmbedding("cpu", projectRoot: project.Directory), projectRoot: project.Directory);
            await index.PrepareAsync(paths, new Inline<LiteraryPreparationProgress>(_ => { }), token);
            index.CopyInto(project.Directory);
            for (var i = 0; i < index.Sources.Count; i++)
                File.Copy(index.Sources[i], Path.Combine(project.Directory, "Materials", $"{i + 1:D4}_" + Path.GetFileName(index.Sources[i])));
            index.Commit();
            var logs = Path.Combine(index.DirectoryPath, "Logs");
            var outputLogs = Path.Combine(project.Directory, "Diagnostics", "Index");
            Directory.CreateDirectory(outputLogs);
            foreach (var log in Directory.EnumerateFiles(logs, "*.log")) File.Copy(log, Path.Combine(outputLogs, Path.GetFileName(log)));
            await Save(Path.GetFileName(project.Directory) + "-index", new { files = paths.Length, index.PointCount, seconds = watch.Elapsed.TotalSeconds });
        }

        int EncoderPid(string directory)
        {
            var files = Directory.EnumerateFiles(directory, "resident-*.log", SearchOption.AllDirectories).ToArray();
            Assert.IsTrue(files.Length > 0, "No resident embedding request completed.");
            var pids = files.Select(path => int.Parse(Path.GetFileName(path).Split('-')[1])).Distinct().ToArray();
            Assert.HasCount(1, pids, "The project reloaded the embedding model.");
            return pids[0];
        }
        Task Save<T>(string name, T data) => File.WriteAllTextAsync(Path.Combine(root, name + ".json"),
            JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }), token);
        async Task<string> Timed(string name, Func<Task<string>> run)
        {
            var time = Stopwatch.StartNew();
            var result = await run();
            await Save(name, new { seconds = time.Elapsed.TotalSeconds, result = JsonDocument.Parse(result).RootElement });
            return result;
        }
    }

    private sealed class Inline<T>(Action<T> report) : IProgress<T> { public void Report(T data) => report(data); }

    private sealed class TextSession(string directory) : IAsyncDisposable
    {
        internal LiteraryChatRuntime Runtime { get; } = new(directory);
        public async ValueTask DisposeAsync()
        {
            Runtime.Dispose();
            await Runtime.AwaitProcessRetirementAsync(CancellationToken.None);
            await LiteraryEmbeddingWorker.Shared.RetireAsync(directory);
        }
    }
}
