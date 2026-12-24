using System.Text.Json;
using AIHub.Models;
using AIHub.Services.CharacterCards;

namespace AIHub.Tests;

[TestClass]
public sealed class CharacterCardSequenceTests
{
    private static readonly CardInspection Pass = new(true, "") { Description = "copper curls" };
    private static readonly CardInspection Reject = new(false, "Cards.InspectionPose");

    private static CardWork Create(CardSource? front = null, CardSource? turn = null, CardSource? back = null) =>
        new(CardAction.Create, Path.GetTempPath(), Guid.NewGuid().ToString("N"), "Вера Соколова", 24, true,
            [front, turn, back]);

    private sealed class Probe
    {
        internal readonly List<(int Slot, string Path)> Inspections = [];
        internal readonly List<(int Slot, string Reference, string? Traits)> Draws = [];
        internal readonly List<(int Slot, string Path)> Published = [];
        internal Func<int, string, CardInspection> Result = (_, _) => Pass;
        internal Action<CardCheckpoint>? OnSave;
        internal CardCheckpoint Saved = new();

        internal CardSequence Build(CardWork work, CardCheckpoint? resumed = null) =>
            new(work, work.Project(new CardStore(work.Root)), resumed ?? new(),
                (index, path, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    Inspections.Add((index, path));
                    return Task.FromResult(Result(index, path));
                },
                (index, reference, traits, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    Draws.Add((index, reference, traits));
                    return Task.FromResult($"frame-{index}.png");
                },
                state =>
                {
                    // Simulate persistence rather than retaining a live mutable object.
                    Saved = JsonSerializer.Deserialize<CardCheckpoint>(JsonSerializer.SerializeToUtf8Bytes(state))!;
                    OnSave?.Invoke(Saved);
                },
                (index, path) => Published.Add((index, path)));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public async Task OrdinaryPhotoAlwaysStartsAtFrontAndOnlyTheMostRecentApprovedViewFeedsTheNext(int slot)
    {
        var work = Create();
        work.Sources[slot] = new("scene.png", true);
        var probe = new Probe();
        var result = await probe.Build(work).RunAsync(CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "scene.png", "frame-0.png", "frame-1.png" },
            probe.Draws.Select(d => d.Reference).ToArray());
        CollectionAssert.AreEqual(new[] { 0, 1, 2 }, probe.Draws.Select(d => d.Slot).ToArray());
        Assert.IsTrue(probe.Draws.All(d => d.Traits == Pass.Description));
        CollectionAssert.AreEqual(new[] { "scene.png", "frame-0.png", "frame-1.png", "frame-2.png" },
            probe.Inspections.Select(x => x.Path).ToArray());
        CollectionAssert.AreEqual(new[] { "frame-0.png", "frame-1.png", "frame-2.png" }, result);
        CollectionAssert.AreEqual(result, probe.Published.Select(x => x.Path).ToArray());
        CollectionAssert.AreEqual(result, probe.Saved.Approved);
    }

    [TestMethod]
    public async Task LaterViewsKeepOriginalTraitsEvenWhenTheLastInspectionMissedThem()
    {
        const string traits = "long wavy red hair, pointed ears, slender build";
        var work = Create(new("front.png", false, 24, true, Pass with { Description = traits }));
        var probe = new Probe();
        await probe.Build(work).RunAsync(CancellationToken.None);
        Assert.AreEqual(("front.png", traits), (probe.Draws[0].Reference, probe.Draws[0].Traits));
        Assert.AreEqual(("frame-1.png", traits), (probe.Draws[1].Reference, probe.Draws[1].Traits));
    }

    [TestMethod]
    public async Task CheckedColumnsStayUnchangedOnlyTheMissingViewIsDrawn()
    {
        var work = Create(new("front.png", false), null, new("back.png", false));
        var probe = new Probe();
        var result = await probe.Build(work).RunAsync(CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "front.png", "frame-1.png", "back.png" }, result);
        CollectionAssert.AreEqual(new[] { "front.png", "back.png", "frame-1.png" },
            probe.Inspections.Select(x => x.Path).ToArray());
        Assert.AreEqual("front.png", probe.Draws.Single().Reference);
        Assert.AreEqual(1, probe.Draws.Single().Slot);
        Assert.IsNull(probe.Saved.Rendered[0]);
        Assert.IsNull(probe.Saved.Rendered[2]);
    }

    [TestMethod]
    public async Task ExistingTurnCanSupplyMissingFrontAndGuideTheBackWithoutRegeneratingTheTurn()
    {
        var work = Create(turn: new("turn.png", false));
        var probe = new Probe();
        var result = await probe.Build(work).RunAsync(CancellationToken.None);

        CollectionAssert.AreEqual(new[] { "frame-0.png", "turn.png", "frame-2.png" }, result);
        CollectionAssert.AreEqual(new[] { 0, 2 }, probe.Draws.Select(d => d.Slot).ToArray());
        Assert.IsTrue(probe.Draws.All(d => d.Reference == "turn.png"));
    }

    [TestMethod]
    public async Task IncorrectSuppliedPoseIsCorrectedBeforeItCanGuideTheNextView()
    {
        var work = Create(new("bad.png", false), back: new("back.png", false, 24, true, Pass));
        var probe = new Probe { Result = (_, path) => path == "bad.png" ? Reject : Pass };
        var result = await probe.Build(work).RunAsync(CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "bad.png", "frame-0.png", "frame-1.png" },
            probe.Inspections.Select(x => x.Path).ToArray());
        CollectionAssert.AreEqual(new[] { "bad.png", "frame-0.png" }, probe.Draws.Select(d => d.Reference).ToArray());
        CollectionAssert.AreEqual(new[] { "frame-0.png", "frame-1.png", "back.png" }, result);
    }

    [TestMethod]
    public async Task TurnRetryKeepsApprovedFrontAndResumesWithANewSeedAndSession()
    {
        var work = Create(new("photo.png", true));
        using var cancel = new CancellationTokenSource();
        var first = new Probe
        {
            Result = (index, _) => index == 1 ? new(false, "Cards.InspectionTurn") : Pass,
            OnSave = state => { if (state.RetryCount(1) == 1) cancel.Cancel(); }
        };
        var original = first.Saved.ViewDraw(1, work.Seed);
        await Assert.ThrowsAsync<OperationCanceledException>(() => first.Build(work).RunAsync(cancel.Token));
        Assert.AreEqual("frame-0.png", first.Saved.Approved[0]);
        Assert.IsNull(first.Saved.Rendered[1]);
        var retry = first.Saved.ViewDraw(1, work.Seed);
        Assert.AreNotEqual(original.Step, retry.Step);
        Assert.AreNotEqual(original.Seed, retry.Seed);
        Assert.AreEqual(("view2", work.Seed + 2), first.Saved.ViewDraw(2, work.Seed));
        var resumed = new Probe();
        await resumed.Build(work, first.Saved).RunAsync(CancellationToken.None);
        CollectionAssert.AreEqual(new[] { 1, 2 }, resumed.Draws.Select(d => d.Slot).ToArray());
        Assert.AreEqual(first.Draws[1], resumed.Draws[0]);
        Assert.AreEqual("frame-1.png", resumed.Draws[1].Reference);
    }

    [TestMethod]
    public async Task RepeatedHeadOnlyTurnStopsBeforeRearView()
    {
        var probe = new Probe { Result = (index, _) => index == 1 ? new(false, "Cards.InspectionTurn") : Pass };
        var run = probe.Build(Create(new("front.png", false)));
        var error = await Assert.ThrowsAsync<BackgroundOperationFailedException>(() => run.RunAsync(CancellationToken.None));
        Assert.AreEqual("Cards.InspectionTurn", error.Message);
        CollectionAssert.AreEqual(new[] { 1, 1, 1 }, probe.Draws.Select(d => d.Slot).ToArray());
        Assert.AreEqual(0, probe.Published.Single().Slot);
        Assert.IsNull(probe.Saved.Approved[1]);
        Assert.IsNull(probe.Saved.Rendered[2]);
    }

    [TestMethod]
    public async Task FailedReviewNeverPublishesTheFrameOrStartsTheNextDraw()
    {
        var probe = new Probe { Result = (_, path) => path == "frame-1.png" ? Reject : Pass };
        var run = probe.Build(Create(new("photo.png", true)));
        var error = await Assert.ThrowsAsync<BackgroundOperationFailedException>(() => run.RunAsync(CancellationToken.None));

        Assert.AreEqual(Reject.Reason, error.Message);
        Assert.HasCount(4, probe.Draws);
        Assert.AreEqual(1, error.Data[nameof(CardSequence)]);
        Assert.AreEqual("frame-0.png", probe.Published.Single().Path);
        Assert.AreEqual("frame-1.png", probe.Saved.Rendered[1]);
        Assert.IsNull(probe.Saved.Approved[1]);
        Assert.IsNull(probe.Saved.Rendered[2]);
    }

    [TestMethod]
    public async Task ResumeAfterRenderingReviewsTheDurableFrameBeforeDrawingTheNext()
    {
        var work = Create(new("photo.png", true));
        using var cancel = new CancellationTokenSource();
        var first = new Probe { OnSave = state => { if (state.Rendered[1] is not null) cancel.Cancel(); } };
        await Assert.ThrowsAsync<OperationCanceledException>(() => first.Build(work).RunAsync(cancel.Token));
        Assert.HasCount(2, first.Draws);
        Assert.AreEqual("frame-0.png", first.Saved.Approved[0]);
        Assert.IsNull(first.Saved.Approved[1]);

        var next = new Probe();
        var result = await next.Build(work, first.Saved).RunAsync(CancellationToken.None);
        CollectionAssert.AreEqual(new[] { "frame-1.png", "frame-2.png" }, next.Inspections.Select(x => x.Path).ToArray());
        Assert.AreEqual("frame-1.png", next.Draws.Single().Reference);
        Assert.AreEqual(2, next.Draws.Single().Slot);
        CollectionAssert.AreEqual(new[] { "frame-0.png", "frame-1.png", "frame-2.png" }, result);
    }

    [TestMethod]
    [DataRow(24, true, 0)]
    [DataRow(25, true, 1)]
    [DataRow(24, false, 1)]
    [DataRow(17, false, 1)]
    public async Task CachedInputCheckRequiresBothTheSameAgeAndOutfit(int age, bool beige, int expected)
    {
        var work = Create(new("front.png", false, 24, true, Pass)) with { Age = age, Beige = beige };
        var probe = new Probe();
        var source = await probe.Build(work).CheckInputAsync(0, CancellationToken.None);
        Assert.HasCount(expected, probe.Inspections);
        Assert.AreEqual(age, source.Age);
        Assert.AreEqual(age < 18 || beige, source.Beige);
        Assert.IsTrue(source.Check!.Matches);
    }

    [TestMethod]
    public async Task EachViewCanFailClothingTwiceThenPassUsingOnlyAnApprovedReference()
    {
        var work = Create(new("ordinary.png", true));
        var probe = new Probe();
        var counts = new int[3];
        probe.Result = (index, path) => path == "ordinary.png" || ++counts[index] == 3
            ? Pass : new(false, "Cards.InspectionClothes");
        await probe.Build(work).RunAsync(CancellationToken.None);
        CollectionAssert.AreEqual(new[] { 2, 2, 2 }, probe.Saved.Retries);
        CollectionAssert.AreEqual(new[] { "ordinary.png", "frame-0.png", "frame-1.png" }
            .SelectMany(r => Enumerable.Repeat(r, 3)).ToArray(), probe.Draws.Select(d => d.Reference).ToArray());
        Assert.AreEqual(3, probe.Published.Count);
    }

    [TestMethod]
    public async Task PauseAfterSecondClothingRejectionLeavesOnlyOneRearAttempt()
    {
        var job = Create(new("ordinary.png", true));
        using var cancel = new CancellationTokenSource();
        var failed = new CardInspection(false, "Cards.InspectionClothes");
        var first = new Probe
        {
            Result = (index, _) => index == 2 ? failed : Pass,
            OnSave = cp => { if (cp.RetryCount(2) == 2) cancel.Cancel(); }
        };
        await Assert.ThrowsAsync<OperationCanceledException>(() => first.Build(job).RunAsync(cancel.Token));
        Assert.IsNull(first.Saved.Rendered[2]);
        var last = new Probe { Result = (_, _) => failed };
        var error = await Assert.ThrowsAsync<BackgroundOperationFailedException>(
            () => last.Build(job, first.Saved).RunAsync(CancellationToken.None));
        Assert.AreEqual(2, error.Data[nameof(CardSequence)]);
        Assert.AreEqual("Cards.InspectionClothes", error.Message);
        Assert.AreEqual("frame-1.png", last.Draws.Single().Reference);
        Assert.HasCount(2, last.Published);
    }

    [TestMethod]
    public void RetrySessionsAndSeedsAreUniqueAndOldTurnRecoveryStillWorks()
    {
        var cp = new CardCheckpoint();
        var draws = new List<(string Step, int Seed)>();
        for (var i = 0; i < 3; i++)
            for (var retry = 0; retry < 3; retry++)
            {
                cp.Retries[i] = retry;
                draws.Add(cp.ViewDraw(i, int.MaxValue - 4));
            }
        Assert.HasCount(9, draws.Select(d => d.Step).Distinct().ToList());
        Assert.HasCount(9, draws.Select(d => d.Seed).Distinct().ToList());
        Assert.IsTrue(draws.All(d => d.Seed > 0));
        var old = JsonSerializer.Deserialize<CardCheckpoint>("""{"TurnRetried":true}""")!;
        Assert.AreEqual(("view1retry", 123), old.ViewDraw(1, 120));
        Assert.AreEqual(1, old.RetryCount(1));
    }

    [TestMethod]
    public async Task ChangingGenderRequiresFreshInspectionEvenWithSameAgeAndOutfit()
    {
        var previous = new CardSource("front.png", false, 24, true, Pass) { Gender = CardGender.Female };
        var job = Create(previous) with { Gender = CardGender.Male };
        var restored = JsonSerializer.Deserialize<CardWork>(JsonSerializer.Serialize(job))!;
        var probe = new Probe();
        var source = await probe.Build(restored).CheckInputAsync(0, CancellationToken.None);
        Assert.AreEqual(CardGender.Male, source.Gender);
        Assert.HasCount(1, probe.Inspections);
        await probe.Build(restored, probe.Saved).CheckInputAsync(0, CancellationToken.None);
        Assert.HasCount(1, probe.Inspections);
    }

    [TestMethod]
    public async Task InvalidInputCombinationsCannotStartDrawing()
    {
        var probe = new Probe();
        var none = probe.Build(Create());
        var mixed = probe.Build(Create(new("ordinary.png", true), new("turn.png", false)));
        await Assert.ThrowsAsync<InvalidDataException>(() => none.RunAsync(CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() => mixed.RunAsync(CancellationToken.None));
        Assert.IsEmpty(probe.Inspections);
        Assert.IsEmpty(probe.Draws);
        Assert.IsEmpty(probe.Published);
    }

    [TestMethod]
    public void AgeAndIdentifiersAreValidatedBeforeUsingAProject()
    {
        var work = Create(new("front.png", false));
        var store = new CardStore(work.Root);
        Assert.Throws<InvalidDataException>(() => (work with { Age = 0 }).Project(store));
        Assert.Throws<InvalidDataException>(() => (work with { Gender = (CardGender)17 }).Project(store));
        Assert.Throws<InvalidDataException>(() => (work with { ProjectId = "../other" }).Project(store));
        Assert.Throws<InvalidDataException>(() => (work with { Id = "../other" }).Project(store));
        Assert.Throws<InvalidDataException>(() => (work with { Slot = 3 }).Project(store));
        Assert.Throws<InvalidDataException>(() => (work with { Sources = [] }).Project(store));
        Assert.Throws<InvalidDataException>(() => work.DirectoryFor("../unsafe"));
        Assert.IsTrue((work with { Age = 17, Beige = false }).Project(store).Beige);
        Assert.IsFalse((work with { Age = 18, Beige = false }).Project(store).Beige);
    }
}
