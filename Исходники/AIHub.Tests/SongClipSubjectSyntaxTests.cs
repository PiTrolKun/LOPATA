using System.IO;
using System.Text.Json;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipSubjectSyntaxTests
{
    [TestMethod]
    [DataRow("<<Subject 1>")]
    [DataRow("<Subject 1>>")]
    [DataRow("Subject 1>")]
    [DataRow("<Subject 1's hand")]
    [DataRow("<picture 3>")]
    [DataRow("<Subject X>")]
    public void RejectsBrokenLabelsEvenNextToValidOnes(string bad)
    {
        var error = Assert.ThrowsExactly<InvalidDataException>(() =>
            SongClipSubjectSyntax.Check($"<Subject 1> greets <Subject 2> then sees {bad}.", 25));
        Assert.AreEqual(new SongClipReferenceIssue("MalformedSubject", 25),
            error.Data[nameof(SongClipReferenceIssue)]);
    }

    [TestMethod]
    public void RepairIsAnUndoableSuggestionForKnownPicturesOnly()
    {
        const string text = "The camera follows <Subject 1's hands and <Subject 1’s face in the evening light.";
        const string fixedText = "The camera follows <Subject 1>'s hands and <Subject 1>’s face in the evening light.";
        var original = new SongClipSceneRevision(text, null)
            { Bindings = new([1], true), RussianText = "Авторский перевод", ChineseText = "手", RequestId = "id" };
        var history = new SongClipSceneHistory { Revisions = [original] };
        var version = new SongClipScriptVersion
        {
            Model = "model", Scenes = [history],
            BasePlan = new()
            {
                ReferenceRoles = [new(1, "performer", "A singer")],
                Shots = [new(1, 0, 5, text, [], "fresh", true, [1], "medium", "eye_level")]
            }
        };
        var proposed = SongClipSubjectSyntax.Suggest(version, 1);
        Assert.AreEqual(original with { Text = fixedText }, proposed);
        Assert.AreSame(original, history.Current);
        Assert.AreEqual(fixedText, SongClipSubjectSyntax.Draft(text, [1], 1));
        history.Add(proposed!);
        var restored = JsonSerializer.Deserialize<SongClipScriptVersion>(JsonSerializer.Serialize(version))!;
        Assert.AreEqual(fixedText, restored.CurrentShot(1).Prompt);
        restored.Scenes[0].Position--;
        Assert.AreEqual(text, restored.CurrentShot(1).Prompt);
        Assert.AreEqual(original.RussianText, restored.Scenes[0].Current.RussianText);
        Assert.IsNull(SongClipSubjectSyntax.Suggest(version, 1));
        history.Add(original with { Text = "A close-up of <Subject 4's face." });
        Assert.IsNull(SongClipSubjectSyntax.Suggest(version, 1));
        SongClipSubjectSyntax.Check("It's <Subject 1.1>'s hat.", 1);
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipSubjectSyntax.Draft("<Subject 4's face", [1], 1));
    }
}
