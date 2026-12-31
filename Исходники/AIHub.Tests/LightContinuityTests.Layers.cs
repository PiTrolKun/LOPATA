using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;
using Protocol = AIHub.Services.SongClip.SongClipMontageProtocol;

namespace AIHub.Tests;

public sealed partial class LightContinuityTests
{
    [TestMethod]
    public void FrequencyDoesNotSayHowFarAndABrokenZipAloneDoesNotRevealAnExtraGarment()
    {
        Assert.IsFalse(LightRoom.Extent("иногда пытается соскользнуть"));
        Assert.IsFalse(LightRoom.Extent("the collar regularly slips"));
        Assert.IsFalse(LightRoom.Extent("the collar slips"));
        Assert.IsTrue(LightRoom.SameItem("край зелёного свитера", "зелёный свитер"));
        Assert.IsFalse(LightRoom.SameItem("зелёный шарф", "зелёный свитер"));
        Assert.IsFalse(LightRoom.SameItem("red gloves", "red sweater"));
        Assert.IsTrue(LightRoom.Extent("один раз на ширину пальца"));
        Assert.IsTrue(LightRoom.Extent("once by 1 cm"));
        Assert.IsTrue(LightRoom.DamageOnly("у воротника ломается застёжка", "неизвестная вещь"));
        Assert.IsTrue(LightRoom.DamageOnly("the clasp breaks", "unspecified layer"));
        Assert.IsFalse(LightRoom.DamageOnly("у воротника ломается застёжка, становится виден шарф", "шарф"));
        Assert.IsFalse(LightRoom.DamageOnly("the clasp breaks, she takes off the coat", "unknown"));
    }

    [TestMethod]
    public async Task DecisionsAreDurableForTextPhotoDelegationAndPropsAndRevokeLaunch()
    {
        foreach (var route in new[] { "words", "photo", "delegate", "remaining", "prop" })
        {
            var prop = route == "prop";
            var project = SongClipProject.CreateDraft();
            var d = project.LightPro = new LightProDraft
            {
                Step = 7, Idea = prop ? "She opens a box." : "She takes off the coat at the door.",
                Delegated = route == "remaining"
            };
            var owner = new LightCard { Name = "Alex" };
            d.Materials.Cards.Add(owner);
            d.Trust(true, true);
            int calls = 0;
            var room = new LightRoom(project, Grid(), (_, input, _, _, _, _) =>
            {
                calls++;
                StringAssert.Contains(input, d.Idea);
                if (input.Contains("\"missing\""))
                    return Reply(new { kind = prop ? "prop" : "garment", moment = prop ? "What does she find in the open box?" : "The guest takes off the coat at the door.",
                        advice = prop ? "A brass watch." : "A cotton shirt.", position = "It has a close fit." });
                object[] findings = [new
                {
                    type = prop ? "object" : "reveal", source = 1, card = prop ? 0 : 1, layer = 0,
                    item = prop ? "Box" : "Shirt", evidence = d.Idea, conflict = "", look = "", fit = "", limit = ""
                }];
                return Reply(new { garments = prop ? [] : findings, objects = prop ? findings : [] });
            }, false);
            var prompt = await room.CheckDetailsAsync(7, default);
            Assert.AreEqual(route != "remaining", prompt);
            Assert.IsFalse(d.Automatic);
            if (prompt)
            {
                if (route == "photo") d.Inquiry!.Photo = "sources/garment.png";
                d.ResolveDetail(route == "photo" ? "" : "My own answer.", route == "delegate");
                room.CompleteDetails(7);
            }
            Assert.IsFalse(await room.CheckDetailsAsync(7, default));
            Assert.AreEqual(2, calls);
            d.Story = "The meeting ends.";
            Assert.IsFalse(await room.CheckDetailsAsync(10, default));
            var copy = JsonSerializer.Deserialize<LightProDraft>(JsonSerializer.Serialize(d))!;
            var answer = copy.Resolutions.Single();
            Assert.AreEqual(route is "delegate" or "remaining", answer.Delegated);
            if (route is "words" or "prop") Assert.AreEqual("My own answer.", answer.Answer);
            if (answer.Delegated) Assert.AreEqual("A cotton shirt. It has a close fit.", answer.Answer);
            if (prop) Assert.IsNull(owner.Layers);
            else Assert.AreEqual(route == "photo" ? "sources/garment.png" : "", copy.Materials.Cards.Single().Wardrobe.Single().File);
        }
    }

    [TestMethod]
    public void ClearingTheOnlyPhotoReopensAnUnansweredDetail()
    {
        var draft = new LightProDraft();
        var layer = new LightLayer { Name = "shirt", File = "sources/shirt.jpg" };
        var card = new LightCard { Name = "Alex", Layers = [layer] };
        draft.Materials.Cards.Add(card);
        layer.Resolution = new(layer.Name, "Which shirt?", "", false, "shown", card.Id);
        Assert.IsNotNull(layer.Accepted);
        Assert.HasCount(1, draft.Resolutions.ToArray());
        layer.File = "";
        Assert.IsNull(layer.Accepted);
        Assert.IsEmpty(draft.Resolutions);
        layer.Resolution = layer.Resolution with { Answer = "White cotton" };
        Assert.HasCount(1, draft.Resolutions.ToArray());
        var box = new LightCard { Name = "case", Category = "prop", Files = ["sources/watch.jpg"] };
        draft.Materials.Cards.Add(box);
        draft.PropDetails = [new("watch", "What is inside?", "", false, "opens", box.Id)];
        Assert.HasCount(2, draft.Resolutions.ToArray());
        box.Files = [];
        Assert.HasCount(1, draft.Resolutions.ToArray());
    }

    [TestMethod]
    public void OnlyStaticClausesCanBecomeAnOpeningFact()
    {
        Assert.AreEqual("The buckle is open", LightDirector.SettledFit("The buckle is open and the belt is slipping down."));
        Assert.AreEqual("Left strap 1 cm lower", LightDirector.SettledFit("Left strap 1 cm lower"));
        Assert.AreEqual("A blue coat, loose and long.", LightDirector.SettledFit("A blue coat, loose and long."));
        Assert.AreEqual("", LightDirector.SettledFit("The collar starts to slip off"));
    }

    [TestMethod]
    public void AbsoluteFramesDoNotReplayFitChangesAcrossCutsOrLoseCorrections()
    {
        var garment = new LightWardrobe(1, "coat", "Blue coat with side lacing and a bow", "fastened", true, 0,
            [new(25, "One strap drops a centimeter", "one centimeter lower", true, "", "shift"),
             new(75, "The wearer adjusts the strap", "secure on the shoulder", true, "", "fix"),
             new(180, "A strap breaks", "held by its buckle", true, "Blue coat with one broken strap", "finale")]);
        var atStart = garment.During(0, 25)!;
        Assert.AreEqual("fastened", atStart.Fit);
        Assert.IsEmpty(atStart.Moves);
        Assert.HasCount(1, garment.During(25, 45)!.Moves);
        var held = garment.During(45, 70)!;
        StringAssert.Contains(held.Instruction("Alex", 45), "one centimeter lower");
        Assert.IsFalse(held.Instruction("Alex", 45).Contains("drops"));
        Assert.HasCount(1, garment.During(70, 90)!.Moves);
        Assert.AreEqual("secure on the shoulder", garment.During(90, 180)!.Fit);
        Assert.IsFalse(garment.During(90, 180)!.Instruction("Alex", 90).Contains("broken"));
        Assert.HasCount(1, garment.During(180, 191)!.Moves);
        StringAssert.Contains(garment.During(191, 220)!.Identity, "broken strap");
    }

    [TestMethod]
    public void ALayerPhotoFollowsItsWearerOnlyWhenVisibleAndTheOldMovingPropertyIsGone()
    {
        var portrait = Picture(1);
        var cloth = SongClipDirectionReference.Create("attachments/shirt.png", "Only the blue shirt",
            new() { Category = "appearance", Name = "Shirt" });
        var request = Attempt(portrait, cloth);
        var grid = Grid();
        var draft = new LightProDraft();
        draft.Materials.Cards.Add(new() { Files = [portrait.File], Layers = [new() { Name = "Shirt", File = cloth.File }] });
        var director = new LightDirector(request, null!, grid, draft, (_, _, _, _, _, _) => throw new AssertFailedException(),
            () => { }, (_, _) => { }, x => x);
        var first = new Board.Note("turn", "present", "live", 4, "The woman takes a step.")
        {
            Result = "She stands at the door.",
            Changes = [new("ref1", "coat slips further down", "lower"), new("ref1", "location", "near the stone door")], Then = []
        };
        var next = first with { Changes = [] };
        var state = new LightProduction
        {
            Board = new(grid, new("test", "Gemma", "1", "director"), [new(0,1,first),new(96,2,next),new(192,3,next)]),
            Style = "A live performance at the castle.",
            Roles = [new(1, portrait.Kind, "A single woman in a coat."), new(2, cloth.Kind, "Only the shirt design.")],
            Beats = [new("b001", first, [1,2], "Walk", "Door", []), new("b002", next, [1], "Open", "Inside", []),
                new("b003", next, [1], "Inside", "Door", [])],
            Wardrobe = [new(1,"coat","Blue wool coat with side lacing and a bow","closed",true,0,
                    [new(96,"She opens it once","open at the collar",true,"","open")]),
                new(1,"shirt","Red cotton shirt under the coat","hidden",false,2,
                    [new(96,"Its edge becomes visible","collar in view",true,"","open")])],
            Cameras = grid.Slots.Select(_ => new LightCamera("fresh", "wide", "profile",
                "The camera moves slowly.", "The sharp door fills the frame.", "Look")).ToArray()
        };
        var result = director.Plan(state, SongClipVisualProtocol.Source(request));
        CollectionAssert.AreEqual(new[] { 1 }, result.Shots[0].ReferenceIndices);
        Assert.IsFalse(result.Shots[0].Prompt.Contains("Red cotton shirt"));
        CollectionAssert.AreEqual(new[] { 1, 2 }, result.Shots[1].ReferenceIndices);
        StringAssert.Contains(result.Shots[1].Prompt, "She opens it once");
        StringAssert.Contains(result.Shots[2].Prompt, "Red cotton shirt");
        StringAssert.Contains(result.Shots[2].Prompt, "<Subject 2> for the shirt worn by <Subject 1>");
        Assert.IsFalse(LightWardrobe.Owns(state, draft.Materials, [portrait, cloth], "ref1", "hat color"));
        Assert.IsTrue(LightWardrobe.Owns(state, draft.Materials, [portrait, cloth], "ref1", "wet coat"));
        StringAssert.Contains(result.Shots[2].Prompt, "side lacing and a bow");
        StringAssert.Contains(result.Shots[2].Prompt, "near the stone door");
        Assert.IsFalse(result.Shots[2].Prompt.Contains("slips further"));
        Assert.IsFalse(result.Shots[2].Prompt.Contains("opens it"));
        state.Beats[2] = state.Beats[2] with { Photos = [2] };
        var without = director.Plan(state, SongClipVisualProtocol.Source(request));
        Assert.IsEmpty(without.Shots[2].ReferenceIndices);
        Assert.IsFalse(without.Shots[2].Prompt.Contains("Red cotton shirt"));
    }
}
