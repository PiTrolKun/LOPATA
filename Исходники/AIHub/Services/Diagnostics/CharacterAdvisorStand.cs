using System.Text;
using System.Text.Json;
using AIHub.Services.Character3D;
using AIHub.Services.VisualScenario;

namespace AIHub.Services.Diagnostics;

// Offline replay of two independent readings of the same deep forward bend on 02.01.2027.
// Only numeric/boolean checks enter the exported journal. No user scene or installed models required.
internal static class CharacterAdvisorStand
{
    internal const string Code = "CHAR3D-06@1";
    internal const string FixtureHash = "6A5ACB8C57A730D2B0FB1E402130B7622F8F95DA8374BDF3D0E9767071A72235";
    internal const string Fixture = """{"view":"rear","headBetween":true,"headBehind":true,"headVisible":true,"inverted":true,"torsoHidden":true,"analysis":"(1) The rear of the pelvis and legs faces the camera; the heels and the back of the calves are visible.\n(2) The torso is bent forward and downward toward the ground; the head is positioned between the legs, with hair visible in the gap.\n(3) The lower body is in the foreground; the head and hair are behind the legs.\n(4) The hands are located at the sides, near the hips, oriented with palms facing inward/toward the body.\n\nSHOT: A rear view of a person bending forward deeply so their head hangs between their legs.","contour":"(1) The rear of the pelvis and legs faces the camera; the heels and back of the feet are visible.\n(2) The torso is oriented downwards toward the ground; the head is positioned between the legs, with the face and hair visible in the gap.\n(3) The lower legs and feet are in the foreground; the torso and head are behind the thighs.\n(4) The hands are located at the sides of the hips, oriented upwards and slightly inward.\n\nSHOT: A low-angle rear view of a person leaning forward with their head positioned between their spread legs."}""";

    internal static Task RunAsync(StandRun run, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        run.Begin("prepare");
        run.Hash("advisor", StandRecipe.Hash(Encoding.UTF8.GetBytes(Fixture)));
        if (!StandRecipe.MatchesInputs(Code, run.Hashes)) run.Unavailable("Mismatch");
        run.Pass("prepare");
        run.Begin("advisor");
        var data = JsonSerializer.Deserialize<JsonElement>(Fixture);
        var facts = data.Deserialize<ScenePoseFacts>(SceneArchive.Json)!;
        var model = new OutputModelUse(VisualComponents.Gemma, "Gemma", "recorded", "character_3d/pose");
        var answer = data.GetProperty("analysis").GetString()!;
        var contour = data.GetProperty("contour").GetString()!;
        var advice = ScenePose.Resolve(facts, false, answer, contour, model);
        const string original = "Turn only the sketch in image 2 into one realistic studio photograph of a single adult woman. " +
            "She is standing bent forward at the waist, torso folded down with the head below the hips. " +
            "Match the silhouette, proportions, position and camera from image 2. Keep the empty space empty.";
        const string shot = "A rear view of a person bending forward deeply so their head hangs between their legs.";
        const string face = "Her upside-down face peeks through the gap behind her thighs.";
        var draw = ScenePose.Compose(original, advice);
        var retry = ScenePose.Compose(original + " Soft light.", advice);
        var reversed = ScenePose.Resolve(facts, false, answer.Replace("rear view", "front view"), contour, model);
        run.Pass("advisor");
        token.ThrowIfCancellationRequested();
        run.Begin("validate");
        void Verify(string name, bool pass)
        {
            run.Metric("advisor_" + name, pass ? 1 : 0);
            if (!pass) run.Fail("advisor." + name);
        }
        Verify("view", draw.Contains(shot) && !draw.Contains("at the waist") && advice.Advisor == model);
        Verify("face", draw.Contains(shot + " " + face) && !ScenePose.Resolve(facts with { HeadVisible = false },
            false, answer, contour, model).Hint!.Contains(face));
        Verify("retry", retry == draw + " Soft light." && ScenePose.Compose(retry, advice) == retry);
        Verify("conflict", reversed is { Status: "geometry", Advisor: null, Hint: "Rear view of the figure." });
        run.Pass("validate");
        return Task.CompletedTask;
    }
}
