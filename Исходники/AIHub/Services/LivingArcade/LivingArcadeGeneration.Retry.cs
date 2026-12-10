using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.LivingArcade;

public sealed partial class LivingArcadeGeneration
{
    private const int AttemptsPerDesign = 3;
    private const int RejectedDesignMemory = 8;
    private const string RepeatedDesignMarker = "LivingArcade.RepeatedDesign";
    private sealed record RejectedLevelDesign(LivingArcadeDraft Design, string Reason);

    private async Task<LivingArcadeLevel> PrepareValidatedLevelAsync(LivingArcadeRunStore store, LivingArcadeRun run,
        LivingArcadeGenerationRequest request, int target, GenerationCheckpoint checkpoint,
        Action save, CancellationToken token)
    {
        if (checkpoint.Level is { } confirmed) return confirmed;
        var context = checkpoint.InputContext ?? throw new InvalidDataException("Arcade.Ai.InvalidCheckpoint");
        while (true)
        {
            if (checkpoint.ProgramAttempt >= AttemptsPerDesign - 1)
                store.RecordPreparationRecovery(request.RunId, target);
            token.ThrowIfCancellationRequested();
            if (RestartExhaustedDesign(checkpoint)) save();
            var design = checkpoint.Design;
            var plan = design is null ? null : ReadTypedPlan(design);
            if (design is null || plan is null)
            {
                var restarting = checkpoint.RejectedDesigns.Count > 0;
                Status(restarting ? "RestartingDesign" : "Designing");
                design = await RequestReplacementOrInitialDesignAsync(request, run.Seed, target, context,
                    checkpoint.RejectedDesigns, token);
                checkpoint.Design = design;
                ResetCandidateWork(checkpoint);
                save();
                plan = ReadTypedPlan(design) ?? throw new InvalidDataException("Arcade.Ai.InvalidCheckpoint");
            }
            if (plan.RareLarge && !AllowsLargeEncounter(run.Seed, target))
                throw new InvalidDataException("Arcade.Ai.InvalidCheckpoint");

            var limitedDamage = checkpoint.ProgramAttempt == AttemptsPerDesign - 1;
            var restoreHealth = limitedDamage || checkpoint.RejectedDesigns.Count > 0 || run.PendingPreparationRecoveryLevel == target;
            LivingArcadeLevel level;
            if (checkpoint.Candidate is { } candidate)
            {
                ValidatePlanImplementation(candidate, plan);
                level = SetRecoveryRules(candidate, limitedDamage, restoreHealth);
                if (!ReferenceEquals(level, candidate))
                {
                    checkpoint.Candidate = level;
                    checkpoint.Probe = null;
                    save();
                }
            }
            else
            {
                try
                {
                    Status(limitedDamage ? "RecoveryProgramming" : "Programming");
                    var instruction = context + "\nConcept for flavor only: " + design.Concept
                        + "\nAUTHORITATIVE EXECUTABLE PLAN: " + JsonSerializer.Serialize(plan, CompactPlanOptions);
                    if (checkpoint.Rejection is { } rejection) instruction += "\nCorrect the previous candidate: " + rejection;
                    if (limitedDamage)
                        instruction += "\nRecovery attempt: the host applies damage to the hero only on every 100th enemy hit across the whole level. "
                            + "You may retain a hard-to-hit approach, but all structural constraints still apply. "
                            + "Do not encode the host's damage or healing rules in your response.";
                    level = await AskAsync(request.Paths, false, ProgrammerPrompt, instruction,
                        6500, json =>
                        {
                            var generated = ParseProgrammedLevel(json, target, run.Seed, run.EntryState, limitedDamage);
                            ValidatePlanImplementation(generated, plan);
                            return SetRecoveryRules(generated, limitedDamage, restoreHealth);
                        }, token, repairs: 0, responseFormat: LevelResponseFormat(target, plan));
                    checkpoint.Candidate = level;
                    save();
                }
                catch (Exception error) when (IsRejectedCandidateOutput(error))
                {
                    RejectCandidate(checkpoint, "Level validation rejected the candidate: " + ValidationDetail(error));
                    save();
                    continue;
                }
            }

            Status("Testing");
            LivingArcadeProbeResult probe;
            try
            {
                probe = checkpoint.Probe ??= await Task.Run(() => ProbeBaselineCandidate(level,
                    run.EntryState, token), token);
            }
            catch (InvalidDataException error) when (error.Message == "LivingArcade.InvalidLevel")
            {
                RejectCandidate(checkpoint, "The playable simulation could not construct a valid level from this candidate.");
                save();
                continue;
            }
            save();
            if (!probe.Accepted)
            {
                checkpoint.Attempts.Add(new(level, probe, false, probe.RejectionKey ?? "cost"));
                RejectCandidate(checkpoint, "Bounded simulation/cost probe rejected the level: " + probe.RejectionKey
                    + ". Limit expanded spawns1200, simultaneous enemies80, conservative 12-second hostile shot envelope480. "
                    + $"Your peak enemy/shot estimates: {probe.PeakScheduledEnemies}/{probe.EstimatedPeakHostileShots:0}. "
                    + "Reduce simultaneous shooters, volley size, shot frequency or split cascades.");
                save();
                continue;
            }

            Status("Reviewing");
            Verdict verdict;
            try
            {
                verdict = await AskAsync(request.Paths, false, CriticPrompt,
                    ReviewInput(run, design, level, probe, PlayableCandidate(level)),
                    850, json => ParseVerdict(json, level, exactPlanVerified: true), token, responseFormat: CriticResponseFormat(level));
            }
            catch (Exception error) when (IsRejectedCandidateOutput(error))
            {
                var reason = "The review could not validate the candidate: " + ValidationDetail(error);
                checkpoint.Attempts.Add(new(level, probe, false, reason));
                RejectCandidate(checkpoint, reason);
                save();
                continue;
            }
            checkpoint.ReviewReason = verdict.Reason;
            checkpoint.Attempts.Add(new(level, probe, verdict.Approved, verdict.Reason));
            if (verdict.Approved)
            {
                checkpoint.Level = level;
                save();
                return level;
            }
            RejectCandidate(checkpoint, verdict.Reason);
            save();
        }
    }

    private async Task<LivingArcadeDraft> RequestReplacementOrInitialDesignAsync(LivingArcadeGenerationRequest request,
        int seed, int target, string context, IReadOnlyList<RejectedLevelDesign> rejectedDesigns, CancellationToken token)
    {
        var input = context;
        if (rejectedDesigns.Count > 0)
            input += "\nThe previous plans exhausted their three candidates. Ignore any existing draft for this same level. "
                + "Start a new executable plan from scratch, with a different mechanic; do not repair an exhausted plan."
                + "\nRejected plans and last reasons: " + JsonSerializer.Serialize(rejectedDesigns, CompactPlanOptions);
        try
        {
            return await AskAsync(request.Paths, false, DesignerPrompt, input, 1000,
                json => ParseDistinctDesign(json, target, rejectedDesigns), token,
                responseFormat: DesignerResponseFormat(target, AllowsLargeEncounter(seed, target)));
        }
        catch (InvalidDataException error) when (error.Data[RepeatedDesignMarker] is true)
        {
            throw new BackgroundOperationFailedException("Arcade.Ai.RepeatedPlan", error);
        }
    }

    private static LivingArcadeDraft ParseDistinctDesign(string json, int target,
        IReadOnlyList<RejectedLevelDesign> rejectedDesigns)
    {
        var draft = ParseTypedDraft(json, target);
        if (rejectedDesigns.Any(rejected => rejected.Design.NewMechanic == draft.NewMechanic))
        {
            var error = InvalidContent("The executable plan repeats a rejected mechanic. Changing only its title or concept does not make a new plan.");
            error.Data[RepeatedDesignMarker] = true;
            throw error;
        }
        return draft;
    }

    private static bool RestartExhaustedDesign(GenerationCheckpoint checkpoint)
    {
        if (checkpoint.ProgramAttempt < AttemptsPerDesign) return false;
        if (checkpoint.Design is { } design && ReadTypedPlan(design) is { } plan)
        {
            var originalPlan = JsonSerializer.Serialize(plan, CompactPlanOptions);
            if (checkpoint.RejectedDesigns.Count == RejectedDesignMemory) checkpoint.RejectedDesigns.RemoveAt(0);
            checkpoint.RejectedDesigns.Add(new(design with { NewMechanic = originalPlan },
                checkpoint.Rejection ?? "The plan exhausted its candidates."));
        }
        checkpoint.Design = null;
        ResetCandidateWork(checkpoint);
        return true;
    }

    private static void ResetCandidateWork(GenerationCheckpoint checkpoint)
    {
        checkpoint.Candidate = null;
        checkpoint.Probe = null;
        checkpoint.Art = null;
        checkpoint.ProgramAttempt = 0;
        checkpoint.Rejection = null;
        checkpoint.ReviewReason = null;
        checkpoint.Attempts.Clear();
    }

    private static void RejectCandidate(GenerationCheckpoint checkpoint, string reason)
    {
        checkpoint.Rejection = reason;
        checkpoint.Candidate = null;
        checkpoint.Probe = null;
        checkpoint.ProgramAttempt++;
    }

    private static bool IsRejectedCandidateOutput(Exception error) =>
        error is JsonException or InvalidDataException && error.Message != "Arcade.Ai.ContextTooSmall";

    private static string ValidationDetail(Exception error)
    {
        var detail = error.Data["ValidationDetail"] as string ?? error.Message;
        return detail[..Math.Min(detail.Length, 900)];
    }

    private static LivingArcadeLevel SetRecoveryRules(LivingArcadeLevel level, bool limitedDamage, bool restoreHealth)
    {
        var interval = limitedDamage ? LivingArcadeLevel.LimitedEnemyDamageHitInterval : LivingArcadeLevel.OrdinaryEnemyDamageHitInterval;
        return level.EnemyDamageHitInterval == interval && level.RestoreHeroHealthOnEntry == restoreHealth
            ? level : level with { EnemyDamageHitInterval = interval, RestoreHeroHealthOnEntry = restoreHealth };
    }
}
