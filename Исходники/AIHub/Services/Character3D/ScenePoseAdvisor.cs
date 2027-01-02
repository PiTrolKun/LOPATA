using System.IO;
using AIHub.Models;
using AIHub.Services.Character3D;
using AIHub.Services.VisualScenario;

namespace AIHub.Services.CharacterCards;

internal sealed partial class CardEngine
{
    internal const string PoseQuestion =
        "Study the pose in image 1 for a 3D artist. Use the other views, if any, only to interpret image 1. In English, briefly specify: (1) which side of the pelvis and legs actually faces the camera in image 1 (front, rear, side or uncertain), and visible clues in feet or knees; (2) torso direction relative to pelvis, head position and whether face or hair appears in the gap between the legs; (3) what is in the foreground and what is behind; (4) location and orientation of the hands. Say uncertain when occluded. Finish with one short, unambiguous English instruction to recreate the view of image 1 in a single frame, beginning with SHOT:. No commentary on drawing style or identity.";

    internal static string[] PoseGuides(string folder) =>
        File.Exists(Path.Combine(folder, "angles.png")) ? ["contour.png", "angles.png"] : ["contour.png"];

    internal async Task<ScenePoseDraw?> PreparePoseAsync(string folder, string original, Action<string>? stage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // Pre-upgrade checkpoints never had a plan. Rebuilding their prompt would invalidate SameDraw.
        var plan = ScenePoseJob.Load<ScenePoseJob>(folder, "pose-plan.json");
        if (plan == null) return null;
        if (ScenePoseJob.Completed(folder) is { } ready) return ready;

        using var audit = ComponentAudit.CaptureOperation();
        if (!components.AdvisorPresent(VisualComponents.Gemma))
            return plan.Finish(folder, ScenePose.Fallback(plan.Facts, unavailable: true), original);
        var model = AdvisorUse with { Role = "character_3d/pose" };
        if (plan.Reuse is { Valid: true, Status: "gemma" } cached && cached.Advisor == model)
            return plan.Finish(folder, cached, original);

        stage?.Invoke("analyze");
        ScenePoseAdvice advice;
        try
        {
            var prepared = await PrepareAdvisorAsync(true, token);
            var guides = PoseGuides(folder);
            var contour = await VisualAdvisor.ImageUrlAsync(Path.Combine(folder, guides[0]), token);
            Task<string> ReadAsync(string[] urls) => _advisor.CompleteAsync(prepared,
                [VisualAdvisor.ImageMessage(PoseQuestion, urls)], token, maximumReplyTokens: 510, temperature: .05);

            // Additional views sometimes hide the face in the verbal description. Inspect the target
            // separately only when the projected pose permits this ambiguity. Never send the outfit here.
            var detail = "";
            if (plan.Facts.CheckFace && guides.Length == 2)
            {
                detail = ScenePoseJob.Load<string>(folder, "pose-detail.json") ?? "";
                if (detail.Length == 0)
                {
                    detail = await ReadAsync([contour]);
                    ScenePoseJob.Save(folder, "pose-detail.json", detail);
                }
                stage?.Invoke("views");
            }
            var analysis = guides.Length == 1 ? await ReadAsync([contour]) :
                await ReadAsync([contour, await VisualAdvisor.ImageUrlAsync(Path.Combine(folder, guides[1]), token)]);
            advice = ScenePose.Resolve(plan.Facts, plan.Male, analysis, guides.Length == 1 ? analysis : detail, model);
        }
        catch (Exception ex) when (ex is LetItOutChatIncompleteException or TimeoutException
            or InvalidOperationException { Message: "Visual.ContextFull" }
            or BackgroundOperationFailedException { Message: "Generation.DownloadRequired" })
        {
            // A missing/incomplete description need not prevent drawing. Waiting for memory, cancellation,
            // audit/licensing failures and unsuccessful retirement must keep their normal semantics.
            token.ThrowIfCancellationRequested();
            advice = ScenePose.Fallback(plan.Facts, unavailable: ex is BackgroundOperationFailedException);
        }
        finally
        {
            await _advisor.RetireAsync();
        }
        // A pause during retirement must not lose a completed analysis.
        var saved = plan.Finish(folder, advice, original);
        token.ThrowIfCancellationRequested();
        return saved;
    }
}
