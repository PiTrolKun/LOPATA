using System.IO;
using System.Text.Json;

namespace AIHub.Services.SongClip;

// Only known field and rule IDs may leave the project. JSON paths, model text,
// exception messages and repair instructions may contain private material.
internal enum SongClipPlannerField
{
    Reply, Model, GlobalStyle, Shots, Index, StartSeconds, DurationSeconds, Prompt,
    LyricAnchors, Transition, PerformerVisible, ReferenceIndices, ShotSize, CameraAngle, VisibilityReview
}

internal enum SongClipPlannerRule
{
    // Keep the ordinal values of earlier journal entries as well as their names.
    None, MissingPerformer, HiddenPerformer, UnlinkedPicture, UnknownPicture, InvalidPortrayal,
    InvalidPlan, UseFreshCut, IncompleteJson, UnresolvedVisibility,
    InvalidJson, Timeout, LostConnection, Schema, MissingField, WrongType,
    WrongCount, WrongOrder, WrongTime, UnsupportedValue, TextLength, InvalidText, English,
    QuoteLoop, PhaseStructure, PhaseCue, VocalConflict, AnchorMismatch, TooManyPictures,
    InvalidSelection, MalformedSubject, NoPerformer, RepeatedAction, ChangedModel, ChangedStyle,
    CastStyle, CastConflict, CastUnclear, VocalUnlinked, VocalNoRoom
}

internal sealed record SongClipPlannerIssue(SongClipPlannerRule Rule, SongClipPlannerField Field,
    int Scene = 0, int? Phase = null)
{
    internal static InvalidDataException Error(SongClipPlannerRule rule, int scene = 0,
        SongClipPlannerField field = SongClipPlannerField.Prompt, Exception? inner = null, int? phase = null)
    {
        var error = new InvalidDataException(SongClipMontageProtocol.InvalidReply, inner);
        error.Data[typeof(SongClipPlannerIssue)] = new SongClipPlannerIssue(rule, field, scene, phase);
        return error;
    }

    internal static SongClipPlannerField KnownField(string? name, SongClipPlannerField fallback) =>
        Enum.TryParse<SongClipPlannerField>(name, true, out var field) && Enum.IsDefined(field)
            && field.ToString().Equals(name, StringComparison.OrdinalIgnoreCase) ? field : fallback;

    internal static SongClipPlannerIssue? From(Exception error)
    {
        if (error.Data[typeof(SongClipPlannerIssue)] is SongClipPlannerIssue typed) return typed;
        if (error.Data[nameof(SongClipReferenceIssue)] is SongClipReferenceIssue reference
            && Enum.TryParse<SongClipPlannerRule>(reference.Key, out var rule) && Enum.IsDefined(rule))
            return new(rule, rule switch
            {
                SongClipPlannerRule.MissingPerformer or SongClipPlannerRule.HiddenPerformer => SongClipPlannerField.PerformerVisible,
                SongClipPlannerRule.UnresolvedVisibility => SongClipPlannerField.VisibilityReview,
                SongClipPlannerRule.UnlinkedPicture or SongClipPlannerRule.CastUnclear or SongClipPlannerRule.VocalUnlinked
                    or SongClipPlannerRule.VocalNoRoom => SongClipPlannerField.ReferenceIndices,
                _ => SongClipPlannerField.Prompt
            }, reference.Scene);
        if (!SongClipPlannerRecovery.IsRecoverableReply(error) && error is not JsonException) return null;
        return new(error.Message switch
        {
            "VideoPrep.AiIncomplete" => SongClipPlannerRule.IncompleteJson,
            "VideoPrep.AiTimeout" => SongClipPlannerRule.Timeout,
            "SongClip.PlannerTransportLost" => SongClipPlannerRule.LostConnection,
            _ when error is JsonException || error.InnerException is JsonException => SongClipPlannerRule.InvalidJson,
            _ => SongClipPlannerRule.InvalidPlan
        }, SongClipPlannerField.Reply);
    }
}
