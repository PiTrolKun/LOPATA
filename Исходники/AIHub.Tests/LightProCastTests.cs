using System.IO;
using AIHub.Services.SongClip;
using static AIHub.Services.SongClip.LightDirector;

namespace AIHub.Tests;

[TestClass]
public sealed class LightProCastTests
{
    private static CastMember[] Cast => [new(1, [4, 5], "Майя", "Maya"), new(3, [1], "Птица", "Robin")];
    private static LightBeat Moment(string action, params int[] pictures) =>
        new("b001", new("turn", "present", "film", 4, action) { Result = "A bell rings." }, pictures, "", "", []);

    [TestMethod]
    public void NamesBindSourcePicturesAndKeepSelectedAlternates()
    {
        var cue = Moment("Maya holds Robin.", 5);
        CollectionAssert.AreEqual(new[] { 1, 5 }, ResolvePictures(Cast, cue, [], [], null));
        CollectionAssert.AreEqual(new[] { 4 }, ResolvePictures(Cast, Moment("Maya looks up."), [], [], null));
        CollectionAssert.AreEqual(new[] { 1 }, ResolvePictures(Cast, Moment("A bird hops.") with
            { Action = "Птица прыгает." }, [], [], null));
        Assert.AreEqual("ref1", StateKey("card3", Cast));
        Assert.AreEqual("ref4", StateKey("REF 5", Cast));
        Assert.AreEqual("ref4", StateKey("Maya", Cast));
        Assert.ThrowsExactly<InvalidDataException>(() => StateKey("card4", Cast));
    }

    [TestMethod]
    public void IgnoreUnrelatedPhotosWhileKeepingVisiblePartsAndStyle()
    {
        var hands = Moment("The gloved hand turns the key.", 1, 4, 7);
        CollectionAssert.AreEqual(new[] { 4, 7 }, ResolvePictures(Cast, hands,
            [new(1, "gloved hand"), new(3, "missing bird")], [], null));
        Assert.IsEmpty(ResolvePictures(Cast, Moment("A room without Maya.", 4), [], [], null));
        Assert.IsEmpty(ResolvePictures(Cast, Moment("Robin is off screen."), [], [], null));
        Assert.IsEmpty(ResolvePictures(Cast, Moment("A memory of Robin."), [], [3], null));
        Assert.IsEmpty(ResolvePictures(Cast, Moment("Mayakovsky writes."), [], [], null));
        Assert.IsEmpty(ResolvePictures(Cast, Moment("Fireworks fill the sky.", 4),
            [new(1, "Fireworks")], [], null));
        CollectionAssert.AreEqual(new[] { 4 }, ResolvePictures(Cast, Moment("Maya picks up a piece of fruit.", 1, 4),
            [new(3, "a piece of fruit")], [], null));
    }

    [TestMethod]
    public void RawMaterialDoesNotMoveTheResultingCharactersBackToTheWorktable()
    {
        var context = new SongClipScoreContext([new("orange", "position", "on a twig", 1, 4)],
            [new(0, "Two orange creatures embrace.", "The couple sits on a windowsill.", 2, false, true)]);
        Assert.IsEmpty(Carry(context, [], []).ToArray());
        Assert.IsFalse(MentionsEntity("A keyboard lights up.", "key"));
        Assert.IsTrue(MentionsEntity("She holds the brass key in her palm.", "brass key"));
        Assert.IsTrue(MentionsEntity("Two orange creatures examine an orange.", "orange"));
        Assert.IsTrue(MentionsEntity("The orange rolls across the table.", "orange"));
    }

    [TestMethod]
    public void CameraNeedsVisualEvidenceOfFaceToDirectSinging()
    {
        var cut = new LightCamera("fresh", "close_up", "eye_level", "The camera moves slowly down.",
            "The singer's fingers on the table.", "Пальцы в кадре.");
        Assert.IsFalse(FramesFace(cut));
        Assert.IsFalse(FramesFace(cut with { Focus = "The face is hidden behind a scarf." }));
        Assert.IsTrue(FramesFace(cut with { Focus = "The camera holds on the singer's lips." }));
    }

    [TestMethod]
    public void PairOnNextShotRetainsItsTwoPicturesUnlessOutOfSight()
    {
        var both = Moment("Maya stands with Robin.", 1, 5);
        var pair = Moment("The camera pulls back from the pair.");
        CollectionAssert.AreEqual(new[] { 1, 5 }, ResolvePictures(Cast, pair, [], [], both));
        Assert.IsEmpty(ResolvePictures(Cast, Moment("The sun sets."), [], [], both));
        Assert.IsEmpty(ResolvePictures(Cast, pair, [], [], null));
        var pullBack = Moment("The camera moves back from the embracing wooden creatures.");
        pullBack = pullBack with { Photos = ResolvePictures(Cast, pullBack, [], [], both) };
        CollectionAssert.AreEqual(new[] { 1, 5 }, pullBack.Photos);
        CollectionAssert.AreEqual(pullBack.Photos, ResolvePictures(Cast,
            Moment("The two wooden creatures stand by the window."), [], [], pullBack));
        Assert.IsEmpty(ResolvePictures(Cast, Moment("The two windows light up."), [], [], pullBack));
    }

    [TestMethod]
    public void OnlyOnePersonOnAnApprovedThreeViewSheetOptsIn()
    {
        var picture = SongClipDirectionReference.Create("p.png", "A singer", new() { Layout = "views", Views = 3 });
        Assert.IsTrue(SingleView(picture, SheetCue));
        Assert.IsFalse(SingleView(picture, "An approved earlier command."));
        Assert.IsFalse(SingleView(picture with { Direction = picture.Direction! with { CanDuplicate = true } }, SheetCue));
        Assert.IsFalse(SingleView(picture with { Direction = picture.Direction! with { Layout = "group" } }, SheetCue));
        Assert.IsTrue(MultipleViews("Три вида одного и того же существа."));
        Assert.IsTrue(MultipleViews("Одна женщина в трех ракурсах."));
        Assert.IsFalse(MultipleViews("Три разных человека на одном фото."));
        Assert.IsTrue(ThreeViewsOfOneSubject("Три вида одного и того же существа."));
        Assert.IsTrue(ThreeViewsOfOneSubject("Одна женщина в трех ракурсах."));
        Assert.IsTrue(ThreeViewsOfOneSubject("Three views of the same character."));
        Assert.IsFalse(ThreeViewsOfOneSubject("Три вида разных персонажей."));
        Assert.IsFalse(ThreeViewsOfOneSubject("Three angles of a group including one woman."));
        Assert.IsFalse(ThreeViewsOfOneSubject("Три вида на поляну."));
    }

    [TestMethod]
    public void RejectTruncatedDirectionAndKeepNaturalPunctuation()
    {
        Assert.IsFalse(EnglishText("The room is bathed in the color of-."));
        Assert.IsFalse(EnglishText("The light filters through the"));
        Assert.IsTrue(EnglishText("The hand-painted sign swings gently."));
    }
}
