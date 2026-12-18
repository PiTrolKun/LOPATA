using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

/// <summary>Decide from the scene description, never from lyrics, global style or reference captions.</summary>
internal static class SongClipUltraMotion
{
    internal const string RevisionPin = "lopata-ultra-motion";
    internal const string ActionsPin = "lopata-ultra-actions";
    internal const int Revision = 1;
    internal static int RevisionFor(string? profile) => profile is "SS12" or "RV91C" ? Revision : 0;

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex Quick = new(
        @"\b(?:quick\w*|fast(?:er)?|rapid\w*|swift\w*|frantic\w*|brisk\w*|sudden\w*|energetic\w*|wildly|быстр\w*|резк\w*|стремительн\w*|энергичн\w*|рывком|лихорадочн\w*)\b", Options);
    private static readonly Regex Hand = new(
        @"\b(?:hands?|forearms?|arms?|wrists?|fists?|рук(?:а|и|ами|ам|ах|у|ой)?|кист\w*|предплеч\w*|запяст\w*|кулак\w*)\b", Options);
    private static readonly Regex Movement = new(
        @"\b(?:swing\w*|sweep\w*|swung|swept|wav(?:e\w*|ing)|rais\w*|lift\w*|drop\w*|mov\w*|throw\w*|reach\w*|взмах\w*|машет|маха\w*|подним\w*|подня\w*|опуска\w*|движ\w*|двига\w*|вскид\w*)\b", Options);
    private static readonly Regex Gesture = new(
        @"\b(?:pull\w*|adjust\w*|grabb\w*|grabs?|clap\w*|gestur\w*|punch\w*|жест\w*|хлопа\w*|од[её]рг\w*|подтяг\w*|поправ\w*|хвата\w*)\b", Options);
    private static readonly Regex Camera = new(
        @"\b(?:camera|pan(?:s|ning)?|zoom\w*|dolly|камер\w*|панорам\w*|зум\w*)\b", Options);

    private static bool HasFastGesture(string text)
    {
        foreach (var clause in text.Split(['.', '!', '?', ';', ',', '\n', '—'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!Quick.IsMatch(clause) || Camera.IsMatch(clause)) continue;
            if (Gesture.IsMatch(clause) || Hand.IsMatch(clause) && Movement.IsMatch(clause)) return true;
        }
        return false;
    }

    internal static string Choose(string profile, SongClipMontageShot shot) => profile switch
    {
        "SS12" => shot.PerformerVisible && HasFastGesture(shot.Prompt) ? "hands" : "standard",
        "RV91C" => SongClipSceneTurbo.Choose(shot).Reason,
        _ => throw new InvalidDataException("SongClip.InvalidSettings")
    };

    // The pinned list is part of the existing montage checkpoint identity. Recompute it
    // after any approved vocal direction, before comparing the saved request.
    internal static void Bind(JsonObject request, SongClipMontagePlan plan)
    {
        if (request["pins"] is not JsonObject pins || !pins.ContainsKey(RevisionPin)) return;
        var profile = request["ultraProfile"]!.GetValue<string>();
        pins[ActionsPin] = string.Join(",", plan.Shots.Select(shot => Choose(profile, shot)));
    }

    internal static string[]? ValidateReceipt(JsonElement receipt, SongClipAttempt attempt, SongClipMontagePlan plan)
    {
        var hasRecord = receipt.TryGetProperty("ultraMotion", out var value);
        if (attempt.UltraMotionRevision == 0 && !hasRecord) return null;
        if (attempt.UltraMotionRevision != Revision || !hasRecord || value.ValueKind != JsonValueKind.Array
            || value.GetArrayLength() != plan.Shots.Length || plan.Shots.Length == 0)
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        var actions = plan.Shots.Select(shot => Choose(attempt.Settings.Deno!.UltraProfile!, shot)).ToArray();
        if (!value.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() : null)
                .SequenceEqual(actions))
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        return actions;
    }
}
