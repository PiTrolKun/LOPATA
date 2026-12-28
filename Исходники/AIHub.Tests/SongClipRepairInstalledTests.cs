using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services;
using AIHub.Services.VideoPreparation;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

// A private, reconstructed input is required. Never modify the saved script or install a model.
[TestClass, DoNotParallelize]
public sealed class SongClipRepairInstalledTests
{
    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task RejectedSceneWithAnApprovedPrefix()
    {
        if (Environment.GetEnvironmentVariable("LOPATA_WRITER_REPLAY") is not { Length: > 0 } root ||
            Environment.GetEnvironmentVariable("LOPATA_WRITER_MODELS") is not { Length: > 0 } models ||
            Environment.GetEnvironmentVariable("LOPATA_WRITER_OUTPUT") is not { Length: > 0 } output)
        {
            Assert.Inconclusive("Use an isolated copy of the scene 33 archive.");
            return;
        }

        Directory.CreateDirectory(output);
        string Read(string name) => File.ReadAllText(Path.Combine(root, name + ".json"));
        void Save(string name, object value) => File.WriteAllText(Path.Combine(output, name + ".json"), JsonSerializer.Serialize(value));
        void Report(object value) => File.AppendAllText(Path.Combine(output, "observations.jsonl"), JsonSerializer.Serialize(value) + "\n");
        var token = TestContext.CancellationToken;
        using var sandbox = ComponentAudit.UseTestStore(ComponentAudit.StoreDirectory, enabled: false);
        using var audit = ComponentAudit.CaptureOperation();
        using var source = JsonDocument.Parse(Read("project"));
        var project = source.RootElement.GetProperty("Project").Deserialize<SongClipProject>()!;
        var saved = JsonSerializer.Deserialize<SongClipScreenwriterState>(Read("script"))!;
        var script = saved.Selected!;
        var plan = script.BasePlan!;
        var roles = plan.ReferenceRoles!;
        var settings = saved.BindingSettings! with { Seed = 0, Prompt = project.Settings.Prompt, Fps = project.Settings.Fps };
        // The separate export is newer than the approved version. Restore its original
        // fourth photo channel in memory only. Do not assign new identities to the cast.
        var photos = project.References!.ToArray();
        if (photos[3].Kind != roles[3].Kind && roles[3].Kind == "object")
            photos[3] = photos[3] with { Kind = "object", Direction = photos[3].Direction! with
                { Role = "none", CanSing = false } };
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), project.Id, project.Song, photos[0].File, project.Name,
            project.Lyrics, project.Timings, settings, models, 1)
        {
            Model = project.Model, References = photos, PlanningVersion = 1, NewDirection = true
        };
        var direction = saved.Direction!;
        var slot = saved.Analysis.Slots[32];
        var prior = script.CurrentShot(32);
        var writer = SongClipScoreWriter.For(direction.Board, slot, script.RevisedShots());
        var vocals = SongClipVocalDirection.For(SongClipVisualProtocol.Source(attempt), slot);
        var system = SongClipMontageProtocol.DirectionInstructions()
            + "\nKeep original lyrics only in lyricAnchors. Never quote them in prompt. Describe the action in English."
            + "\n" + SongClipVocalDirection.ScoreRules + "\n" + SongClipScoreWriter.Rules;
        var body = writer.Input(SongClipMontageProtocol.Input(attempt, saved.Analysis, [slot], plan.GlobalStyle,
            [script.CurrentShot(31), prior], direction.Context(attempt), roles, direction.Board));
        var schema = writer.Schema(SongClipMontageProtocol.Schema(1, roles.Length));
        var anchor = "\n" + SongClipDirectionProduction.Instructions;
        Save("reconstructed", new { system, body, schema, anchor });
        string Draft(int pass)
        {
            using var file = JsonDocument.Parse(Read($"montage-planner-033-{pass}"));
            return file.RootElement.GetProperty("Text").GetString()!;
        }

        SongClipMontageShot? parsedShot = null;
        (string Result, string? Instruction) Validate(string raw, bool second,
            SongClipDraftRepair? review = null, string? response = null)
        {
            parsedShot = null;
            try
            {
                var ready = writer.Assemble(raw, vocals: vocals);
                var parsed = SongClipMontageProtocol.Parse(ready, attempt, saved.Analysis, [slot], plan.Assistants[0],
                    roles, prior, supplyTimedAnchors: true, repairingReply: second, englishPrompts: true, scoreReview: true);
                var final = SongClipScoreReview.Apply(parsed, writer.Score, attempt, slot);
                if (response is not null) review?.CheckReview(response, final.Shots[0], roles);
                parsedShot = final.Shots[0];
                return ("ok", null);
            }
            catch (InvalidDataException error)
            {
                return ((error.Data[nameof(SongClipReferenceIssue)] as SongClipReferenceIssue)?.Key ?? error.Message,
                    error.Data[SongClipPlannerRecovery.RepairInstruction] as string);
            }
        }

        var common = Draft(1);
        var rejection = Validate(common, false);
        Report(new { rejection.Result, OldSecond = Validate(Draft(2), true).Result, Phases = writer.Score.Phases.Length });
        Assert.AreEqual("UnlinkedPicture", rejection.Result);
        var series = Environment.GetEnvironmentVariable("LOPATA_WRITER_SERIES") ?? "";
        var mode = Environment.GetEnvironmentVariable("LOPATA_WRITER_CASE") ?? "check";
        if (series == "replay")
        {
            var sourceFolder = Path.Combine(root, "saved");
            var binding = SongClipMontageProtocol.Hash(new { saved.SourceBinding, script.Model, saved.Direction });
            using var receipt = JsonDocument.Parse(File.ReadAllText(Path.Combine(sourceFolder, "montage-plan-progress.json")));
            Assert.AreEqual(receipt.RootElement.GetProperty("InputHash").GetString(), binding);
            static string Prefix(SongClipScriptVersion v) => SongClipMontageProtocol.Hash(new
            {
                v.Id, v.Model, v.Reasoning, v.BasePlan!.ReferenceRoles,
                shots = v.BasePlan.Shots.Take(32), revisions = v.Scenes.Take(32)
            });
            var initial = Prefix(script);
            List<string> accepted = [];
            // The project export can be newer than the archived partial plan. Rebuild the
            // checkpoint via the real planner and the original replies if their inputs differ.
            // Never stamp a different input hash on the existing batches.
            var sameInput = plan.InputHash == SongClipMontageProtocol.InputHash(attempt, saved.Analysis);
            Report(new { sameInput });
            string checkpoint = Path.Combine(sourceFolder, "montage-plan-progress.json");
            foreach (var versionName in new[] { "clean", "resume", "restart" })
            {
                var job = Path.Combine(output, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(job);
                File.Copy(Path.Combine(sourceFolder, "visual-references.json"), Path.Combine(job, "visual-references.json"));
                if (versionName != "clean")
                    File.Copy(checkpoint, Path.Combine(job, "montage-plan-progress.json"));
                var version = JsonSerializer.Deserialize<SongClipScreenwriterState>(Read("script"))!.Selected!;
                if (versionName == "clean")
                {
                    version.Scenes.Clear();
                    version.BasePlan = null;
                    version.ScoreChanges.Clear();
                }
                List<int> calls = [];
                int scene = 0;
                string? rejected = null;
                using var stopped = CancellationTokenSource.CreateLinkedTokenSource(token);
                try
                {
                    await SongClipMontagePlanning.EnsureCoreAsync(attempt, job, saved.Analysis, binding,
                        (instructions, request, format, ct) =>
                        {
                            if (scene == 34)
                            {
                                Assert.AreEqual(33, version.Scenes.Count);
                                stopped.Cancel();
                                ct.ThrowIfCancellationRequested();
                            }
                            calls.Add(scene);
                            var nth = calls.Count(n => n == scene);
                            var file = Path.Combine(sourceFolder, $"montage-planner-{scene:D3}-{nth}.json");
                            var answer = JsonSerializer.Deserialize<VideoStructuredAnswer>(File.ReadAllText(file))!;
                            if (scene == 33)
                            {
                                Save(versionName + "-request-" + nth, new { instructions, request });
                                if (nth == 1) rejected = answer.Text;
                                else
                                {
                                    using var actual = JsonDocument.Parse(request);
                                    var repair = actual.RootElement.GetProperty("repair");
                                    Assert.AreEqual(rejected, repair.GetProperty("rejectedAnswer").GetString());
                                    var ids = repair.GetProperty("conflicts").EnumerateArray()
                                        .Select(x => x.GetProperty("picture")).Where(x => x.ValueKind == JsonValueKind.Number)
                                        .Select(x => x.GetInt32()).ToHashSet();
                                    Assert.IsTrue(ids.SetEquals([2, 4]));
                                }
                            }
                            return Task.FromResult(answer);
                        }, (_, _) => { }, stopped.Token, prepareStory: true, growBatches: true,
                        acceptedPrefix: prefix =>
                        {
                            version.AcceptPrefix(prefix);
                            if (!sameInput && versionName == "clean" && prefix.Shots.Length == 32)
                            {
                                checkpoint = Path.Combine(output, Guid.NewGuid().ToString("N") + ".json");
                                File.Copy(Path.Combine(job, "montage-plan-progress.json"), checkpoint);
                            }
                        }, workingRange: (start, _) => scene = start,
                        plannerId: version.Model, englishPrompts: true, direction: direction,
                        latestRevisions: version.RevisedShots,
                        revisionPosition: index => version.Scenes.ElementAtOrDefault(index - 1)?.Position ?? -1);
                }
                catch (OperationCanceledException) when (scene == 34 && !token.IsCancellationRequested) { }
                Report(new { versionName, scene, calls, savedCount = version.Scenes.Count,
                    initial, actual = Prefix(version), model = version.Model, binding });
                Assert.AreEqual(34, scene);
                Assert.AreEqual(2, calls.Count(x => x == 33));
                Assert.AreEqual(initial, Prefix(version));
                if (versionName != "clean") Assert.AreEqual(33, calls[0]);
                accepted.Add(SongClipMontageProtocol.Hash(version.CurrentShot(33)));
            }
            Assert.AreEqual(1, accepted.Distinct().Count());
            return;
        }
        foreach (var choice in SongClipScreenwriterChoice.All)
        {
            var ready = await choice.IsReadyAsync(attempt, token);
            Report(new { choice.Id, ready });
            if (mode == "check" || mode != "all" && mode != choice.Id) continue;
            Assert.IsTrue(ready);
            await using var model = new SongClipScreenwriterModel();
            var timer = Stopwatch.StartNew();
            await model.WarmAsync(attempt, choice.Id, token);
            Report(new { choice.Id, warmSeconds = timer.Elapsed.TotalSeconds });

            async Task<string> Ask(string name, string instructions, string request, bool second, bool control = false)
            {
                timer.Restart();
                instructions += anchor;
                object format = schema;
                var review = new SongClipDraftRepair();
                if (second && !control && series is ("review" or "inputs" or "paired" or "handoff"))
                {
                    using var data = JsonDocument.Parse(request);
                    var rejected = data.RootElement.GetProperty("repair").GetProperty("rejectedAnswer").GetString()!;
                    review.Remember(rejected);
                    (instructions, format) = review.Review(instructions, schema, writer.Score.Phases.Length, roles);
                }
                if (series == "paired" && name == "common-production")
                {
                    var path = Environment.GetEnvironmentVariable("LOPATA_WRITER_REQUEST");
                    if (!string.IsNullOrEmpty(path))
                    {
                        using var recorded = JsonDocument.Parse(File.ReadAllText(path));
                        Assert.AreEqual(recorded.RootElement.GetProperty("instructions").GetString(), instructions);
                        Assert.AreEqual(recorded.RootElement.GetProperty("request").GetString(), request);
                    }
                }
                var answer = await model.GenerateAsync(instructions, request, format,
                    SongClipPlannerRecovery.Reserve(request), token);
                var elapsed = timer.Elapsed.TotalSeconds;
                Save(choice.Id + "-" + name, answer);
                var raw = answer.Text;
                if (second && !control && series is ("review" or "inputs" or "paired" or "handoff") && !answer.IsPartial)
                {
                    var row = JsonNode.Parse(answer.Text)!.AsObject();
                    Report(new { choice.Id, name, review = row["visibilityReview"] });
                    answer = answer with { Text = review.WithoutReview(answer.Text) };
                }
                var issues = SongClipDraftRepair.Conflicts(answer.Text, roles, prior, slot.Index);
                Report(new { choice.Id, name, elapsed, answer.IsPartial, before = Validate(answer.Text, false).Result,
                    after = Validate(answer.Text, second, review, raw).Result, issues = issues.Select(c => new { c.Picture, c.Field, c.Problem }) });
                return answer.Text;
            }

            async Task Pair(string name, string rejected)
            {
                var bad = Validate(rejected, false);
                if (bad.Result == "ok") return;
                var correction = new SongClipDraftRepair();
                correction.Remember(rejected);
                const string general = "\nThe previous answer violated the schema or scene requirements. Check exact indices and times, reference indices and roles, first shot and transitions, and copy the accepted style verbatim.";
                await Ask(name + "-control", system + general + " " + bad.Instruction, body, true);
                await Ask(name + "-repair", system + general + "\n" + SongClipDraftRepair.Rules + " " + bad.Instruction,
                    correction.Input(body, true, roles, prior, 33), true);
            }

            if (series == "handoff")
            {
                const string general = "\nThe previous answer violated the schema or scene requirements. Check exact indices and times, reference indices and roles, first shot and transitions, and copy the accepted style verbatim.";
                async Task<SongClipMontageShot?> WriteNext(int index, string label,
                    SongClipMontageShot? last = null, string? rejected = null, JsonElement? test = null)
                {
                    slot = saved.Analysis.Slots[index - 1];
                    prior = last ?? script.CurrentShot(index - 1);
                    writer = SongClipScoreWriter.For(direction.Board, slot, script.RevisedShots());
                    vocals = SongClipVocalDirection.For(SongClipVisualProtocol.Source(attempt), slot);
                    schema = writer.Schema(SongClipMontageProtocol.Schema(1, roles.Length));
                    string taskText = test?.GetProperty("system").GetString() ?? system;
                    string request = test?.GetProperty("body").GetString() ?? writer.Input(SongClipMontageProtocol.Input(
                        attempt, saved.Analysis, [slot], plan.GlobalStyle, [script.CurrentShot(index - 2), prior],
                        direction.Context(attempt), roles, direction.Board));
                    Save(choice.Id + "-" + label + "-input", new { taskText, request });
                    parsedShot = null;
                    string answer = rejected ?? await Ask(label, taskText, request, false);
                    var fault = Validate(answer, false);
                    if (fault.Result == "ok") return parsedShot;
                    var correction = new SongClipDraftRepair();
                    correction.Remember(answer);
                    string hint = fault.Instruction is string detail ? " " + detail : "";
                    parsedShot = null;
                    await Ask(label + "-retry", taskText + general + "\n" + SongClipDraftRepair.Rules + hint,
                        correction.Input(request, true, roles, prior, index), true);
                    return parsedShot;
                }
                await WriteNext(33, "resume");
                var partial = script.CurrentShot(32) with
                {
                    Prompt = "Soil covers the man's shoulders. The face and a hand of <Subject 2> remain clearly visible above the soil when the shot cuts."
                };
                await WriteNext(33, "visible", partial);
                await WriteNext(19, "previous");
                if (await WriteNext(32, "first") is { } updated)
                    await WriteNext(33, "next", updated);
                var inputs = Environment.GetEnvironmentVariable("LOPATA_WRITER_CASES")!;
                foreach (var key in new[] { "09-lyrics", "12-mixed", "18-mirror", "20-door" })
                {
                    var path = Path.Combine(inputs, choice.Id + "-" + key + ".json");
                    var rejected = JsonSerializer.Deserialize<VideoStructuredAnswer>(File.ReadAllText(path))!.Text;
                    using var item = JsonDocument.Parse(Read("cases/" + key));
                    // Reset the active slot and roles before rechecking a captured visibility conflict.
                    if (SongClipDraftRepair.Conflicts(rejected, roles).Any(c => c.Problem == "HiddenPerformer"))
                        await WriteNext(33, key, rejected: rejected, test: item.RootElement);
                }
                continue;
            }

            if (series == "paired")
            {
                // Use both prompts on the same rejection. Rebuild the product request in the same order as the planner.
                var inputs = Environment.GetEnvironmentVariable("LOPATA_WRITER_CASES")!;
                const string general = "\nThe previous answer violated the schema or scene requirements. Check exact indices and times, reference indices and roles, first shot and transitions, and copy the accepted style verbatim.";
                string FileName(string key) => Path.Combine(output, choice.Id + "-" + key + ".json");
                string Load(string path) => JsonSerializer.Deserialize<VideoStructuredAnswer>(File.ReadAllText(path))!.Text;
                async Task Variants(string label, string rejected, string premise, string request)
                {
                    var bad = Validate(rejected, false);
                    if (bad.Result == "ok") return;
                    string hint = bad.Instruction is string detail ? " " + detail : "";
                    var fix = new SongClipDraftRepair();
                    fix.Remember(rejected);
                    if (!File.Exists(FileName(label + "-old")))
                        await Ask(label + "-old", premise + general + hint, request, true, control: true);
                    if (!File.Exists(FileName(label + "-production")))
                        await Ask(label + "-production", premise + general + "\n" + SongClipDraftRepair.Rules + hint,
                            fix.Input(request, true, roles, prior, 33), true);
                }

                await Variants("common", common, system, body);
                var fresh = File.Exists(FileName("current")) ? Load(FileName("current")) : await Ask("current", system, body, false);
                await Variants("current", fresh, system, body);
                foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "cases"), "*.json").Order())
                {
                    var key = Path.GetFileNameWithoutExtension(path);
                    var answer = Load(Path.Combine(inputs, choice.Id + "-" + key + ".json"));
                    using var item = JsonDocument.Parse(File.ReadAllText(path));
                    var test = item.RootElement;
                    await Variants(key, answer, test.GetProperty("system").GetString()!, test.GetProperty("body").GetString()!);
                }
                continue;
            }

            if (series == "inputs")
            {
                foreach (var path in Directory.EnumerateFiles(Path.Combine(root, "cases"), "*.json").Order())
                {
                    var name = Path.GetFileNameWithoutExtension(path);
                    string AnswerPath(string key) => Path.Combine(output, choice.Id + "-" + key + ".json");
                    using var item = JsonDocument.Parse(File.ReadAllText(path));
                    var test = item.RootElement;
                    var premise = test.GetProperty("system").GetString()!;
                    var request = test.GetProperty("body").GetString()!;
                    var original = File.Exists(AnswerPath(name))
                        ? JsonSerializer.Deserialize<VideoStructuredAnswer>(File.ReadAllText(AnswerPath(name)))!.Text
                        : await Ask(name, premise, request, test.GetProperty("repair").GetBoolean());
                    var failure = Validate(original, false);
                    if (failure.Result == "ok" || File.Exists(AnswerPath(name + "-retry"))) continue;
                    var retry = new SongClipDraftRepair();
                    retry.Remember(original);
                    await Ask(name + "-retry", premise + "\n" + SongClipDraftRepair.Rules + " " + failure.Instruction,
                        retry.Input(request, true, roles, prior, 33), true);
                }
                continue;
            }

            if (series == "plans")
            {
                // Keep the accepted story and timing grid fixed. Return to the original words
                // after the neutral control to detect variation between identical requests.
                foreach (var scenario in new[] { "original", "neutral", "restored", "shift", "final", "fourth", "camera", "keep", "frame" })
                {
                    string name = choice.Id + "-plan-" + scenario;
                    if (File.Exists(Path.Combine(output, name + ".json"))) continue;
                    var trial = scenario == "fourth" ? attempt with { References = project.References!.ToArray() } : attempt;
                    if (scenario is "final" or "camera")
                        trial = attempt with { Settings = settings with { Prompt = Read("plan-" + scenario) } };
                    if (scenario == "frame")
                        trial = attempt with { Settings = settings with
                            { Prompt = settings.Prompt + " Когда ни одного из них уже не видно, описывать только то, что видно в кадре." } };
                    string notes = SongClipDirectionReference.Context(trial);
                    if (scenario == "keep")
                    {
                        // Only remove the instruction on picture 2. Editing the card itself
                        // could also invalidate the observation and change a second variable.
                        var pictures = JsonNode.Parse(notes)!.AsArray();
                        var second = pictures[1]!.AsObject();
                        Assert.AreEqual("ничего не убирать все сохранить", second["keepOrChange"]!.GetValue<string>());
                        second.Remove("keepOrChange");
                        notes = pictures.ToJsonString(new JsonSerializerOptions
                            { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All) });
                    }
                    int pass = 0;
                    try
                    {
                        var edited = await SongClipDirectionBoard.CreateAsync(trial, saved.Analysis,
                            direction.Story.Text, notes,
                            async (instruction, request, format, reserve, ct) =>
                            {
                                var input = JsonNode.Parse(request)!.AsObject();
                                if (scenario == "neutral")
                                {
                                    static void Neutral(JsonNode? item)
                                    {
                                        if (item is JsonArray lines)
                                            for (int i = 0; i < lines.Count; ++i) lines[i] = "Время идёт.";
                                    }
                                    foreach (var key in new[] { "slots", "nextForOrientation" })
                                        foreach (var cell in input[key]!.AsArray()) Neutral(cell!["lyrics"]);
                                    Neutral(input["untimedLyrics"]);
                                    request = input.ToJsonString(new JsonSerializerOptions
                                        { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All) });
                                }
                                string step = name + "-" + (++pass).ToString("D2");
                                Save(step + "-input", new { instruction, request, reserve });
                                timer.Restart();
                                var answer = await model.GenerateAsync(instruction, request, format, reserve, ct);
                                Save(step + "-answer", answer);
                                Report(new { name, pass, elapsed = timer.Elapsed.TotalSeconds, answer.IsPartial,
                                    start = input["firstCell"], end = input["lastCell"], total = input["totalCells"] });
                                return answer;
                            }, token, requireScore: true, pageSize: scenario == "shift" ? 20 : 24);
                        Save(name, edited);
                        Report(new { name, cells = edited.Entries.Length, slots = edited.Analysis.Slots.Length });
                    }
                    catch (Exception ex) when (ex is InvalidDataException or VideoStructuredContextException)
                    {
                        Report(new { name, pass, failure = ex.GetType().Name });
                    }
                }
                continue;
            }

            if (series is "target" or "review")
            {
                async Task Repair(string key, string bad)
                {
                    var trouble = Validate(bad, false);
                    if (trouble.Result == "ok") return;
                    var draft = new SongClipDraftRepair();
                    draft.Remember(bad);
                    await Ask(key + "-target", system + "\n" + SongClipDraftRepair.Rules + " " + trouble.Instruction,
                        draft.Input(body, true, roles, prior, 33), true);
                }
                await Repair("common", common);
                var ownFile = Path.Combine(root, choice.Id + "-original.json");
                if (File.Exists(ownFile))
                    await Repair("own", JsonSerializer.Deserialize<VideoStructuredAnswer>(File.ReadAllText(ownFile))!.Text);
                continue;
            }

            var own = await Ask("original", system, body, false);
            await Pair("common", common);
            await Pair("own", own);
        }
    }

    public required TestContext TestContext { get; set; }
}
