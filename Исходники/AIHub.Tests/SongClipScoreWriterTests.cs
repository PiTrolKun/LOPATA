using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipScoreWriterTests
{
    private static readonly OutputModelUse Model = new("writer", "Writer", "1", "storyboard");
    private static readonly SongClipMontageAnalysis Analysis = new()
    {
        AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision, DurationSeconds = 15,
        Slots = [new(1, 0, 5), new(2, 5, 10), new(3, 10, 15)]
    };

    [TestMethod]
    public void PendingPictureMovementDoesNotReplaceTheNextHeldViewOrExposeFutureState()
    {
        Board.Entry[] rows =
        [
            new(0, 0, new Board.Note("carry", "present", "live", 5, "A traveler moves behind a tree.")
                { Result = "A future outcome", Changes = [new("ref2", "visibility", "future state")] }),
            new(180, 1, new Board.Note("carry", "present", "live", 5, "The empty path stays in view.")
                { Result = "Leaves sway", Changes = [new("env", "focus", "tree")] })
        ];
        Board.Prepared board = new(Analysis, Model, rows);
        var before = SongClipScoreMemory.For(board, Analysis.Slots[0]);
        Assert.IsTrue(before.Phases[0].PendingPictureChange);
        Assert.IsEmpty(before.Phases[0].Changes);
        var projected = new SongClipScoreWriter(before).Input("""{"slots":[{"approvedScene":{"action":["crossing"]}}]}""");
        Assert.DoesNotContain("future state", projected);
        Assert.DoesNotContain("A future outcome", projected);
        Assert.DoesNotContain("pendingPictureChange", projected);
        var next = SongClipScoreWriter.For(board, Analysis.Slots[1]);
        Assert.IsFalse(next.Score.Phases[1].PendingPictureChange);
        var body = next.Input("""{"acceptedPreviousShots":[{"prompt":"The traveler is already hidden."}],"slots":[{"approvedScene":{"action":["crossing","The empty path stays in view."]}}]}""");
        var data = JsonNode.Parse(body)!;
        Assert.AreEqual("The empty path stays in view.", data["score"]!["phases"]![1]!["action"]!.GetValue<string>());
        Assert.Contains("The traveler is already hidden.", body);
    }

    [TestMethod]
    public void ReplacementsOfEarlierOutcomesSurviveBeyondThreeEditedScenes()
    {
        var entries = Enumerable.Range(1, 5).Select(i => new Board.Entry(24 * (i - 1), i,
            new Board.Note("carry", "present", "live", 5, "Movement")
            {
                Result = $"Outdated outcome {i}", Changes = [new($"door{i}", "state", "closed")]
            })).ToArray();
        SongClipMontageShot[] edits = Enumerable.Range(1, 5).Select(i =>
            new SongClipMontageShot(i, i - 1, 1, $"Revised view {i}", [], "fresh", false, [], "wide", "eye_level")).ToArray();
        var writer = SongClipScoreWriter.For(new(Analysis, Model, entries), new(5, 4, 5), edits);
        Assert.IsEmpty(writer.Score.State);
        Assert.IsNull(writer.Score.Prior);
        var replacements = JsonNode.Parse(writer.Input("{}"))!["revisedScenes"]!.AsArray();
        CollectionAssert.AreEqual(new[] { 1, 2, 3, 4 }, replacements.Select(s => s!["index"]!.GetValue<int>()).ToArray());
    }

    [TestMethod]
    public async Task RejectedStoryAndTranslationAreReturnedToTheirOwnWriter()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var clip = SongClipRecovery.Open(SongClipScreenwriter.Kind, null)!;
        const string brokenStory = "{\"story\":\"short\"}";
        const string brokenTranslation = "{\"text\":\"Looks around.\"}";
        const string story = "A traveler opens a blue door and waits by it for the rain to stop.";
        int calls = 0;
        var result = await SongClipDirectionStory.EnsureAsync(files.Root, "source", Input(files.Root), Analysis,
            false, false, (_, _) => { }, CancellationToken.None, (_, body, _, _, _) =>
            {
                if (++calls == 1) return Task.FromResult(new VideoStructuredAnswer(brokenStory, SongClipFilmier.Model));
                Assert.AreEqual(brokenStory, JsonNode.Parse(body)!["rejectedAnswer"]!.GetValue<string>());
                return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new { story }), SongClipFilmier.Model));
            });
        Assert.AreEqual(story, result.Text);
        Assert.AreEqual(2, calls);
        calls = 0;
        var revision = await SongClipScreenwriterTranslation.TranslateAsync("<Subject 1> оглядывается.", false,
            (instructions, body, _, _, _) =>
            {
                if (++calls == 1) return Task.FromResult(new VideoStructuredAnswer(brokenTranslation, Model));
                Assert.Contains("reference_markers_changed", instructions);
                Assert.AreEqual(brokenTranslation, JsonNode.Parse(body)!["rejectedAnswer"]!.GetValue<string>());
                return Task.FromResult(new VideoStructuredAnswer("{\"text\":\"<Subject 1> looks around.\"}", Model));
            }, CancellationToken.None, repairDraft: true);
        Assert.AreEqual("<Subject 1> looks around.", revision.Text);
        Assert.AreEqual(2, calls);
    }

    private static readonly Board.Note Exit = new("carry", "present", "live", 5, "A traveler approaches the door.")
    {
        Result = "A hand grips the handle.", Changes = [],
        Then = [new(50, "He locks it.", "The door is closed.", [new("door", "state", "closed")])]
    };
    private static readonly Board.Note Wait = new("carry", "present", "live", 5, "The traveler waits by the closed door.")
        { Result = "He pockets his keys.", Changes = [], Then = [] };
    private static readonly Board.Prepared BoardData = new(Analysis, Model, [new(0, 1, Exit), new(120, 2, Wait), new(240, 3, Wait)]);

    private static SongClipAttempt Input(string root) =>
        new("", "", "song.wav", "", "Keys", "The curtain opens", "", SongClipProject.DefaultDenoSettings(), root, 1)
        {
            Model = H3MusicRunner.ModelId, PlanningVersion = 1, NewDirection = true,
            ConfirmedTiming = [new("The curtain opens", 1, 3, "matched")]
        };

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ResumedScriptKeepsTimedPhasesGroupedChangesAndOriginals(bool manual)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var attempt = Input(files.Root);
        const string story = "A traveler closes a door and waits by it for the rain to stop.";
        var direction = new SongClipDirectionProduction(
            new("source", story, story, SongClipFilmier.Model, true, DateTimeOffset.UtcNow, "test"), BoardData);
        var calls = new List<int>();
        var pause = true;
        var version = new SongClipScriptVersion { Model = "writer" };
        Task<VideoStructuredAnswer> Generate(string system, string body, object format, CancellationToken token)
        {
            var root = JsonNode.Parse(body)!;
            int index = root["slots"]![0]!["index"]!.GetValue<int>();
            if (pause && index == 3) throw new OperationCanceledException();
            calls.Add(index);
            var prompt = JsonSerializer.SerializeToNode(format)!["json_schema"]!["schema"]!["properties"]!["shots"]!["items"]!["properties"]!["prompt"]!;
            Assert.AreEqual(index == 1 ? 2 : 1, prompt["required"]!.AsArray().Count);
            Assert.AreEqual(960, prompt["properties"]!["phase1"]!["maxLength"]!.GetValue<int>());
            Assert.AreEqual(index == 1 ? 0 : 1, root["score"]!["state"]!.AsArray().Count);
            if (index > 1) Assert.AreEqual("closed", root["score"]!["state"]![0]!["value"]!.GetValue<string>());
            Assert.IsTrue(system.Contains(SongClipScoreWriter.Rules));
            var phases = new JsonObject { ["phase1"] = index == 1 ? "A traveler takes hold of the handle."
                : $"The traveler sings the chorus by the open door, holding key number {index}." };
            if (index == 1) phases["phase2"] = "The traveler turns the key and closes the door.";
            var shot = new { index, startSeconds = (index - 1) * 5, durationSeconds = 5, prompt = phases, lyricAnchors = Array.Empty<string>(),
                transition = "fresh", performerVisible = true, referenceIndices = Array.Empty<int>(), shotSize = "wide", cameraAngle = "eye_level" };
            return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new
                { globalStyle = "Golden bokeh in a dark blue courtyard.", shots = new[] { shot } }), Model));
        }
        Task<SongClipMontagePlan> Run() => SongClipMontagePlanning.EnsureCoreAsync(attempt, files.Root, Analysis,
            new string('b', 64), Generate, (_, _) => { }, default, englishPrompts: manual,
            acceptedPrefix: manual ? version.AcceptPrefix : null, direction: direction);
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => Run());
        pause = false;
        var plan = await Run();
        Assert.Contains("At 2.500 seconds", plan.Shots[0].Prompt);
        Assert.Contains("listens quietly", plan.Shots[1].Prompt);
        Assert.Contains("closed door", plan.Shots[2].Prompt);
        Assert.HasCount(4, plan.ScoreChanges!);
        Assert.AreEqual(2, plan.ScoreChanges!.Select(c => c.Group).Distinct().Count());
        var cached = await Run();
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, calls);
        Assert.AreEqual(SongClipMontageProtocol.Hash(plan.ScoreChanges), SongClipMontageProtocol.Hash(cached.ScoreChanges));
        if (manual)
        {
            Assert.HasCount(4, version.ScoreChanges);
            Assert.IsNull(version.BasePlan!.ScoreChanges);
        }
    }

    [TestMethod]
    public void AmbiguityIsReportedAndAnIntentionalChangeIsAllowed()
    {
        var slot = Analysis.Slots[1];
        var context = SongClipScoreMemory.For(BoardData, slot);
        var plan = new SongClipMontagePlan { Shots = [new(2, 5, 5, "The traveler approaches another open door.",
            [], "fresh", true, [], "wide", "eye_level")] };
        var review = SongClipScoreReview.Apply(plan, context, Input(""), slot);
        Assert.AreEqual(plan.Shots[0].Prompt, review.Shots[0].Prompt);
        Assert.IsFalse(review.ScoreChanges!.Single().Corrected());
        var next = context with { Phases = [context.Phases[0] with { Changes = [new("door", "state", "open")] }] };
        Assert.IsNull(SongClipScoreReview.Apply(plan, next, Input(""), slot).ScoreChanges);
    }

    [TestMethod]
    public void RewrittenSceneReplacesOldFactsAndKeepsTheOriginalAlphabet()
    {
        var writer = SongClipScoreWriter.For(BoardData, Analysis.Slots[1],
            [new(1, 0, 5, "Instead of closing the door, the traveler leaves it ajar.", [], "fresh", true, [], "wide", "profile")]);
        var body = writer.Input("{\"songTitle\":\"Песня о ключе\"}");
        Assert.Contains("Песня о ключе", body);
        Assert.Contains("leaves it ajar", body);
        Assert.IsNull(writer.Score.Prior);
        Assert.IsEmpty(writer.Score.State);
    }

    [TestMethod]
    public void DistantPerformerInRetryStartsAFreshShotAfterAnEmptyLandscape()
    {
        var card = new SongClipDirectionCard { EntityId = Guid.NewGuid().ToString("N"), Views = 1, Subjects = 1 };
        var attempt = Input("") with { Reference = "artist.png", References = [new("artist.png", "performer", "A singer wearing a blue jacket.") { Direction = card }] };
        var previous = new SongClipMontageShot(2, 5, 5, "A still lake at dawn.", [], "fresh", false, [], "wide", "eye_level");
        var end = new SongClipMontageShot(3, 10, 5, "Beyond the lake <Subject 1> is barely visible by the cabin.",
            [], "continue", false, [1], "wide", "eye_level");
        var raw = JsonSerializer.Serialize(new { globalStyle = "Golden sunlight through the trees.", shots = new[] { end } });
        SongClipMontagePlan Parse(bool repair, bool scored) =>
            SongClipMontageProtocol.Parse(raw, attempt, Analysis, [Analysis.Slots[2]], Model, [new(1, "performer", "A singer wearing a blue jacket.")],
                previous, supplyTimedAnchors: true, repairingReply: repair, scoreReview: scored);
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(false, true));
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(true, false));
        var accepted = Parse(true, true).Shots.Single();
        Assert.AreEqual("fresh", accepted.Transition);
        Assert.IsTrue(accepted.PerformerVisible);
        CollectionAssert.AreEqual(new[] { 1 }, accepted.ReferenceIndices);
        Assert.AreEqual(end.Prompt, accepted.Prompt);
    }

    [TestMethod]
    public void FullyConcealedSubjectsAreResolvedOnlyInTheRepairedModelDraft()
    {
        var pictures = new[] { "performer", "performer", "performer", "object" }.Select((role, i) =>
            new SongClipReference($"photo{i}.png", role, "A detailed reference for a subject in the film.")
            {
                Direction = new() { Category = role, EntityId = Guid.NewGuid().ToString("N"), Views = 1, Subjects = 1 }
            }).ToArray();
        var attempt = Input("") with { Reference = pictures[0].File, References = pictures };
        var roles = pictures.Select((p, i) => new SongClipReferenceRole(i + 1, p.Kind, p.Description)).ToArray();
        var previous = new SongClipMontageShot(2, 5, 5, "A traveler rests beside a wooden bench.",
            [], "fresh", true, [2, 4], "wide", "eye_level");
        var shot = new SongClipMontageShot(3, 10, 5,
            "The fog thickens, completely obscuring <Subject 2> and <Subject 4> beneath the clouds. Rain falls.",
            [], "continue", false, [], "wide", "eye_level");
        SongClipMontageShot Parse(bool repair, bool scored) => SongClipMontageProtocol.Parse(
            JsonSerializer.Serialize(new { globalStyle = "Golden sunlight through the trees.", shots = new[] { shot } }),
            attempt, Analysis, [Analysis.Slots[2]], Model, roles, previous, supplyTimedAnchors: true,
            repairingReply: repair, scoreReview: scored).Shots.Single();
        var refusal = Assert.ThrowsExactly<InvalidDataException>(() => Parse(false, true));
        var issue = (SongClipReferenceIssue)refusal.Data[nameof(SongClipReferenceIssue)]!;
        CollectionAssert.AreEqual(new[] { 2, 4 }, issue.Mentioned);
        Assert.IsEmpty(issue.Selected);
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(true, false));
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipMontageProtocol.ValidateEditedShot(shot, roles));
        var accepted = Parse(true, true);
        Assert.AreEqual("fresh", accepted.Transition);
        Assert.IsFalse(accepted.PerformerVisible);
        Assert.IsEmpty(accepted.ReferenceIndices);
        Assert.Contains("everything beneath the clouds", accepted.Prompt);
        foreach (var other in new[] { shot with { PerformerVisible = true }, shot with { ReferenceIndices = [2] },
            shot with { Prompt = shot.Prompt + " A hand remains still visible." },
            shot with { Prompt = shot.Prompt + " <Subject 2> walks on." },
            shot with { Prompt = shot.Prompt.Replace("Subject 4", "Subject 5") },
            shot with { Prompt = shot.Prompt.Replace("Subject 2", "Subject 2.1") },
            shot with { Prompt = shot.Prompt.Replace("completely", "not completely") },
            shot with { Prompt = shot.Prompt.Replace("completely", "almost completely") },
            shot with { Prompt = shot.Prompt.Replace("completely", "partially") } })
            Assert.AreSame(other, SongClipGeneratedProse.ResolveConcealed(other, roles));
    }

    [TestMethod]
    public void VisibilityRepairRequiresAnExplicitSightingAndTheMatchingPerformerPhoto()
    {
        var roles = new SongClipReferenceRole[] { new(1, "performer", "A singer."), new(2, "object", "A piano.") };
        var shot = new SongClipMontageShot(3, 10, 5, "Far away, <Subject 1> appears only as a tiny, barely visible figure in a field.",
            [], "continue", false, [1], "wide", "eye_level");
        var resolved = SongClipScoreReview.ResolveVisibility(shot, roles);
        Assert.IsTrue(resolved.PerformerVisible);
        Assert.AreEqual(shot.Prompt, resolved.Prompt);
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipMontageProtocol.ValidateEditedShot(shot, roles));
        SongClipMontageProtocol.ValidateEditedShot(resolved, roles);
        foreach (var other in new[] {
            shot with { ReferenceIndices = [] }, shot with { ReferenceIndices = [2] },
            shot with { Prompt = "The empty shoes of <Subject 1> stand by the road." },
            shot with { Prompt = "<Subject 1> is not visible in this shot." },
            shot with { Prompt = "<Subject 1> is visible only in an old photo." },
            shot with { Prompt = "In the background <Subject 1.1> appears as a distant figure." },
            shot with { Prompt = "A voice-over of <Subject 1> accompanies the sunrise." } })
            Assert.AreSame(other, SongClipScoreReview.ResolveVisibility(other, roles));
    }

    [TestMethod]
    public void LocalVocalCuesMustBeKnownAndOrderedWithinTheirPhase()
    {
        var slot = new SongClipMontageSlot(3, 289 / 24d, 359 / 24d);
        var vocals = SongClipVocalDirection.For(new("", [], [new(12.4, "line") { EndSeconds = 14.68 }], []), slot);
        var writer = SongClipScoreWriter.For(BoardData, slot);
        string Reply(string cue) => JsonSerializer.Serialize(new { shots = new[] { new { index = 3, prompt = new
            { phase1 = $"The traveler looks up. {cue}the camera follows his eyes." } } } });
        const string entry = "At 0.358 seconds into this shot, ";
        const string exit = "At 2.638 seconds into this shot, ";
        Assert.Contains(entry, writer.Assemble(Reply(entry), vocals: vocals));
        Assert.ThrowsExactly<InvalidDataException>(() => writer.Assemble(Reply(entry)));
        foreach (var invalid in new[] { "At 0.359 seconds into this shot, ", exit + entry, entry + entry, entry + "ref1 " })
            Assert.ThrowsExactly<InvalidDataException>(() => writer.Assemble(Reply(invalid), vocals: vocals));
        var split = SongClipScoreWriter.For(BoardData, Analysis.Slots[0]);
        string Edit(string first, string second) => JsonSerializer.Serialize(new { index = 1, prompt = new
            { phase1 = first + "The traveler approaches the door.", phase2 = second + "The traveler turns the key." } });
        Assert.ThrowsExactly<InvalidDataException>(() => split.Assemble(Edit(exit, ""), true, vocals));
        Assert.ThrowsExactly<InvalidDataException>(() => split.Assemble(Edit("", entry), true, vocals));
        const string boundary = "At 2.500 seconds into this shot, ";
        var merged = split.Assemble(Edit(entry, boundary + "He turns. " + exit), true, vocals);
        Assert.AreEqual(2, merged.Split(boundary).Length);
        Assert.Contains(exit, merged);
    }

    [TestMethod]
    public void SinglePhaseKeepsAllActionsWithoutInventingCutsOrLosingCaptions()
    {
        var writer = SongClipScoreWriter.For(BoardData, Analysis.Slots[1]);
        const string first = "The traveler turns the key.";
        const string second = "The door opens onto a yard.";
        const string third = "He lifts the sign reading \"OPEN\"";
        var padded = first + " \n\nphase2: " + second + " \n\nphase3: " + third + string.Concat(Enumerable.Repeat(" \"", 273));
        var raw = JsonSerializer.Serialize(new { shots = new[] { new { index = 2, prompt = new { phase1 = padded } } } });
        var shot = JsonNode.Parse(writer.Assemble(raw))!["shots"]![0]!;
        Assert.AreEqual(first + " \n\n" + second + " \n\n" + third, shot["prompt"]!.GetValue<string>());
        Assert.AreEqual(2, shot["index"]!.GetValue<int>());
        Assert.AreEqual(third, SongClipGeneratedProse.CheckQuotes(third));
        Assert.AreEqual("He lifts the sign reading «OPEN»",
            SongClipGeneratedProse.CheckQuotes("He lifts the sign reading «OPEN»" + new string('"', 20)));
        var split = SongClipScoreWriter.For(BoardData, Analysis.Slots[0]);
        var edit = JsonSerializer.Serialize(new { prompt = new { phase1 = "Phase 1: " + first, phase2 = "phase2: " + second } });
        Assert.AreEqual(first + " At 2.500 seconds into this shot, " + second,
            JsonNode.Parse(split.Assemble(edit, edit: true))!["prompt"]!.GetValue<string>());
    }

    [TestMethod]
    [DataRow("phase2: The traveler takes a step forward.")]
    [DataRow("The traveler turns the key.\nphase3: The door swings open.")]
    [DataRow("The traveler turns the key.\nphase2: He stops.\nphase2: He leaves.")]
    [DataRow("The sign reads phase2: The traveler turns the key.")]
    [DataRow("The traveler turns the key.\nphase2: ref1 opens the door.")]
    [DataRow("The traveler turns the key.\nphase2: At 3 seconds he opens the door.")]
    [DataRow("The traveler turns the key.\nphase2:")]
    public void AmbiguousPhasesAndUntrustedCuesStillRequireANewAnswer(string text)
    {
        var writer = SongClipScoreWriter.For(BoardData, Analysis.Slots[1]);
        var edit = JsonSerializer.Serialize(new { prompt = new { phase1 = text } });
        var error = Assert.ThrowsExactly<InvalidDataException>(() => writer.Assemble(edit, edit: true));
        Assert.Contains("phase labels", (string)error.Data[SongClipPlannerRecovery.RepairInstruction]!);
    }

    [TestMethod]
    public async Task InternalOrEmptyQuoteRunsRetryTheSameSceneWithSpecificGuidance()
    {
        var writer = SongClipScoreWriter.For(BoardData, Analysis.Slots[1]);
        const string valid = "The traveler turns the key.";
        var padding = new string('"', 80);
        foreach (var bad in new[] { padding, "He" + padding, valid + padding + " The door opens." })
        {
            var calls = new List<string?>();
            var result = await SongClipPlannerRecovery.BatchAsync(1, (_, pass, guidance) =>
            {
                calls.Add(guidance);
                var edit = JsonSerializer.Serialize(new { prompt = new { phase1 = pass == 1 ? bad : valid } });
                return Task.FromResult(writer.Assemble(edit, edit: true));
            }, (_, _) => { }, default);
            Assert.HasCount(2, calls);
            Assert.Contains("quotation marks", calls[1]!);
            Assert.AreEqual(valid, JsonNode.Parse(result.Plan)!["prompt"]!.GetValue<string>());
        }
    }

    [TestMethod]
    public void ViewpointOnlyRetryKeepsTheActionWithoutAttachingAnOffscreenPicture()
    {
        var card = new SongClipDirectionCard
        {
            EntityId = Guid.NewGuid().ToString("N"), Category = "lead", Views = 1, Subjects = 1, Role = "none", CanSing = false
        };
        var attempt = Input("") with { Reference = "observer.png", References = [new("observer.png", "object", "A traveler in a blue coat.") { Direction = card }] };
        const string prefix = "The camera, acting as the eyes of <Subject 1>, ";
        const string action = "watches the last candle go out. At 2.500 seconds into this shot, the room turns dark.";
        var shot = new SongClipMontageShot(2, 5, 5, prefix + action, [], "fresh", false, [], "wide", "eye_level");
        SongClipReferenceRole[] roles = [new(1, "object", "A traveler wearing a blue coat.")];
        SongClipMontageShot Read(SongClipMontageShot item, bool retry, bool saved = false)
        {
            var raw = JsonSerializer.Serialize(new { globalStyle = "A quiet scene at twilight.", shots = new[] { item } });
            return SongClipMontageProtocol.Parse(raw, attempt, Analysis, [Analysis.Slots[1]], Model, roles,
                committedStyle: saved, supplyTimedAnchors: true, repairingReply: retry, scoreReview: true).Shots.Single();
        }
        var error = Assert.ThrowsExactly<InvalidDataException>(() => Read(shot, false));
        Assert.Contains("first-person camera", (string)error.Data[SongClipPlannerRecovery.RepairInstruction]!);
        var accepted = Read(shot, true);
        Assert.AreEqual("The first-person camera " + action, accepted.Prompt);
        Assert.IsFalse(accepted.PerformerVisible);
        Assert.IsEmpty(accepted.ReferenceIndices);
        Assert.ThrowsExactly<InvalidDataException>(() => Read(shot, true, saved: true));
        Assert.ThrowsExactly<InvalidDataException>(() => Read(shot with { PerformerVisible = true }, true));
        Assert.ThrowsExactly<InvalidDataException>(() => Read(shot with { Prompt = shot.Prompt.Replace("Subject 1", "Subject 2") }, true));
        Assert.ThrowsExactly<InvalidDataException>(() => Read(shot with { Prompt = prefix + "sees <Subject 1> in a reflection." }, true));
        Assert.ThrowsExactly<InvalidDataException>(() => Read(shot with { Prompt = "The camera shows <Subject 1> by the window." }, true));
        Assert.AreEqual(shot.Prompt, Read(shot with { ReferenceIndices = [1] }, true).Prompt);
    }

    [TestMethod]
    public async Task PlainDescriptionsAndSceneRegenerationFilterOnlyNewModelText()
    {
        var attempt = Input("");
        const string prose = "A traveler looks up at the open window.";
        var padded = prose + new string('"', 20);
        var shot = new SongClipMontageShot(2, 5, 5, padded, [], "fresh", true, [], "wide", "eye_level");
        var raw = JsonSerializer.Serialize(new { globalStyle = "Golden sunlight through the trees.", shots = new[] { shot } });
        string Read(bool saved, bool manual) =>
            SongClipMontageProtocol.Parse(raw, attempt, Analysis, [Analysis.Slots[1]], Model, null,
                committedStyle: saved, allowEditedPrompts: manual).Shots[0].Prompt;
        Assert.AreEqual(prose, Read(false, false));
        Assert.AreEqual(padded, Read(true, false));
        Assert.AreEqual(padded, Read(false, true));

        var edit = new VideoStructuredAnswer(JsonSerializer.Serialize(new { index = 2, prompt = padded }), Model);
        var result = await SongClipScreenwriter.ReadEditAsync(edit, shot, null, SongClipVisualProtocol.Source(attempt),
            (_, _, _, _, _) => throw new InvalidOperationException(), default, scored: true);
        Assert.AreEqual(prose, result.Text);
    }

    [TestMethod]
    public void ResumeRepairsOnlyUntouchedGeneratedTextOnceAndSupportsUndo()
    {
        const string prose = "A traveler looks up at the open window.";
        var padded = prose + string.Concat(Enumerable.Repeat(" \"", 273));
        var saved = new SongClipMontagePlan
        {
            Assistants = [Model],
            Shots = [new(1, 0, 5, padded, [], "fresh", true, [], "wide", "eye_level")]
        };
        SongClipScriptVersion Load()
        {
            var version = new SongClipScriptVersion { Model = "writer" };
            version.AcceptPrefix(saved);
            return version;
        }

        var resumed = Load();
        resumed.AcceptPrefix(saved);
        resumed.AcceptPrefix(saved);
        Assert.AreEqual(padded, resumed.BasePlan!.Shots[0].Prompt);
        Assert.AreEqual(prose, resumed.CurrentPlan().Shots[0].Prompt);
        Assert.IsEmpty(resumed.RevisedShots()!);
        Assert.HasCount(2, resumed.Scenes[0].Revisions);
        resumed.Scenes[0].Position = 0;
        resumed.AcceptPrefix(saved);
        Assert.AreEqual(padded, resumed.Scenes[0].Current.Text);
        Assert.HasCount(2, resumed.Scenes[0].Revisions);
        var ahead = Load();
        ahead.AcceptPrefix(saved with
        {
            Shots = [saved.Shots[0], saved.Shots[0] with { Index = 2, StartSeconds = 5, Prompt = "The traveler waves to a friend." }]
        });
        Assert.AreEqual(prose, ahead.CurrentShot(1).Prompt);
        Assert.AreEqual("The traveler waves to a friend.", ahead.CurrentShot(2).Prompt);
        var edited = Load();
        edited.Scenes[0].Add(new("A handwritten scene.", null));
        edited.AcceptPrefix(saved);
        Assert.AreEqual("A handwritten scene.", edited.Scenes[0].Current.Text);
        Assert.HasCount(1, edited.RevisedShots()!);
        var draft = Load();
        draft.Scenes[0].PendingRussian = "Черновик";
        draft.AcceptPrefix(saved);
        Assert.HasCount(1, draft.Scenes[0].Revisions);
        var complete = Load();
        complete.Complete = true;
        complete.AcceptPrefix(saved);
        Assert.HasCount(1, complete.Scenes[0].Revisions);
    }

    [TestMethod]
    public void ContextDoesNotTeachTheWriterToCopyPhaseOffsets()
    {
        const string prompt = "At 2.500 seconds into this shot, the traveler turns the key.";
        var shot = new { prompt = prompt + new string('"', 30) };
        var body = JsonSerializer.Serialize(new { target = shot, context = new[] { shot },
            acceptedPreviousShots = new[] { shot }, brief = prompt });
        var writer = SongClipScoreWriter.For(BoardData, Analysis.Slots[1],
            [new(1, 0, 5, prompt, [], "fresh", true, [], "wide", "profile")]);
        var sent = JsonNode.Parse(writer.Input(body))!;
        Assert.AreEqual(prompt, sent["brief"]!.GetValue<string>());
        const string sequence = "Then, the traveler turns the key.";
        Assert.AreEqual(sequence, sent["target"]!["prompt"]!.GetValue<string>());
        foreach (var key in new[] { "context", "acceptedPreviousShots", "revisedScenes" })
            Assert.AreEqual(sequence, sent[key]![0]!["prompt"]!.GetValue<string>());
    }

    [TestMethod]
    public void EditedSceneRequiresEveryPhaseAndUsesLocalFrameTime()
    {
        var score = SongClipScoreMemory.For(BoardData, new(1, 0, 5));
        var writer = new SongClipScoreWriter(score);
        var answer = new JsonObject { ["index"] = 1, ["prompt"] = new JsonObject { ["phase1"] = "The hand reaches the lock." } };
        Assert.ThrowsExactly<InvalidDataException>(() => writer.Assemble(answer.ToJsonString(), true));
        answer["prompt"]!["phase2"] = "The key turns at 1.0 seconds.";
        Assert.ThrowsExactly<InvalidDataException>(() => writer.Assemble(answer.ToJsonString(), true));
        answer["prompt"]!["phase2"] = "The hand turns the key.";
        var prompt = JsonNode.Parse(writer.Assemble(answer.ToJsonString(), true))!["prompt"]!.GetValue<string>();
        Assert.AreEqual("The hand reaches the lock. At 2.500 seconds into this shot, The hand turns the key.", prompt);
    }
}
