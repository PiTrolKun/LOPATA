using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

// Value semantics are required for equality of restored attempts. Only a user's explicit
// decision can connect a person within a group to an individual reference.
internal sealed record SongClipCastReview(string Key, string? PortraitEntity = null, string? PortraitPart = null);

internal static class SongClipCast
{
    internal sealed record Question(int Index, string Reason, int[] Portraits);

    private static bool Actor(SongClipDirectionCard? c) =>
        c?.Category is "performer" or "lead" or "support" or "creature";

    private static bool Portrait(SongClipDirectionCard? c) =>
        Actor(c) && SongClipDirectionReference.One(c!.Layout) && !c.CanDuplicate &&
        (!int.TryParse(c.CountInFrame, out var n) || n == 1);

    private static bool Position(string? part) => part is not null and not "all" &&
        SongClipDirectionTraits.GroupParts.Contains(part);

    internal static bool Valid(SongClipCastReview review) =>
        review.Key is { Length: 64 } && review.Key.All(char.IsAsciiHexDigit) &&
        (review.PortraitEntity is null ? review.PortraitPart is null :
            Guid.TryParseExact(review.PortraitEntity, "N", out _) && Position(review.PortraitPart));

    private static readonly Regex Pair = new(
        @"\b(?:(?:мужчина|женщина|парень|девушка|исполнитель(?:ница)?|пев(?:ец|ица)|геро(?:й|иня))\s+и\s+(?:мужчина|женщина|парень|девушка|исполнитель(?:ница)?|пев(?:ец|ица)|геро(?:й|иня))|двое людей|два человека|две девушки|двое мужчин|две женщины|two (?:people|women|men)|(?:man|woman|singer) and (?:a |the )?(?:woman|man|singer))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static bool HasPair(SongClipReference item) => item.Direction!.Layout == "single" &&
        (Pair.IsMatch(item.Description) || SongClipDirectionReference.Active(item) is { } reading && Pair.IsMatch(reading.Visible));

    // Keep decisions independent of paths and photo order. Changing an unrelated picture
    // or an operator instruction must not reset the answers for every pair.
    private static string Key(SongClipReference item, string hash, string? peer, string? peerHash, string? part)
    {
        var c = item.Direction!;
        return Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            hash, c.EntityId, c.Name, c.Category, c.Layout, c.GroupPart, c.Subjects, c.CountInFrame,
            c.CanDuplicate, item.Description, peer, peerHash, part
        })));
    }

    internal static bool CanReview(SongClipReference[] pictures, int index) =>
        pictures.ElementAtOrDefault(index)?.Direction is { CanDuplicate: false } c && Actor(c)
        && (c.CastReview is not null || pictures.Where((_, i) => i != index).Any(p => Portrait(p.Direction)));

    internal static Question? Inspect(SongClipReference[] pictures, int index, Func<int, string> hash, bool manual = false)
    {
        var current = pictures[index];
        var c = current.Direction;
        if (c is null || !Actor(c)) return null;
        var one = SongClipDirectionReference.One(c.Layout) || c.GroupPart is not null;
        var known = int.TryParse(c.CountInFrame, out var n);
        var conflict = known && (n <= 0 || !c.CanDuplicate && n > (one ? 1 : c.Subjects));
        if (c.CanDuplicate && !conflict) return null;
        var group = c.Layout == "group" && c.GroupPart is null;
        var candidates = Enumerable.Range(0, pictures.Length).Where(i => i != index &&
            Portrait(pictures[i].Direction)).OrderByDescending(i =>
            {
                var name = pictures[i].Direction!.Name.Trim();
                return name.Length >= 2 && (current.Description.Contains(name, StringComparison.OrdinalIgnoreCase)
                    || c.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
            }).ToArray();
        if (!conflict && c.CastReview is { } review)
        {
            var peer = review.PortraitEntity;
            var hashes = peer is null ? new string?[] { null } : candidates.Where(i => pictures[i].Direction!.EntityId == peer)
                .Select(i => (string?)hash(i)).ToArray();
            if (hashes.Any(h => review.Key == Key(current, hash(index), peer, h, review.PortraitPart)))
                return manual ? new(index, peer is null ? "Manual" : "Linked", candidates) : null;
            return new(index, "Changed", candidates);
        }
        if (conflict) return new(index, "Count", candidates);
        if (HasPair(current)) return new(index, "Several", candidates);
        if (group && candidates.Length > 0) return new(index, "Overlap", candidates);
        if (Portrait(c) && c.Name.Trim().Length >= 2)
        {
            var matches = candidates.Where(i => i < index && pictures[i].Direction!.EntityId != c.EntityId &&
                string.Equals(c.Name.Trim(), pictures[i].Direction!.Name.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length > 0) return new(index, "Name", matches);
        }
        return manual ? new(index, "Manual", candidates) : null;
    }

    internal static SongClipReference Confirm(SongClipReference item, string hash)
    {
        var c = item.Direction!;
        return item with { Direction = c with { CastReview = new(Key(item, hash, null, null, null)) } };
    }

    internal static SongClipReference Separate(SongClipReference item, string hash, bool asGroup, bool detach)
    {
        var c = item.Direction!;
        var id = detach ? Guid.NewGuid().ToString("N") : c.EntityId;
        var one = SongClipDirectionReference.One(c.Layout) || c.GroupPart is not null;
        var count = int.TryParse(c.CountInFrame, out var n) && (n <= 0 ||
            !c.CanDuplicate && n > (one ? 1 : c.Subjects)) ? (one ? "1" : "") : c.CountInFrame;
        var updated = c with { EntityId = id, CountInFrame = count };
        if (asGroup && c.Layout != "group")
            updated = updated with { Layout = "group", Subjects = null, Gender = "unspecified", Age = "",
                CountInFrame = n > 0 ? c.CountInFrame : "" };
        var result = item with { Direction = updated };
        if (SongClipDirectionReference.Active(result) is null)
            result = result with { Direction = updated with { Reading = null } };
        SongClipDirectionReference.Validate(result);
        return Confirm(result, hash);
    }

    // A group reference represents the chosen *other* participant. Its peer has their
    // own portrait, so each person can be used alone or the two can be selected together.
    internal static SongClipReference Link(SongClipReference group, SongClipReference portrait,
        string portraitPart, string selectedPart, string name, bool keepRole, string groupHash, string portraitHash)
    {
        if (!Actor(group.Direction) || !Portrait(portrait.Direction) || !Position(portraitPart) ||
            !Position(selectedPart) || portraitPart == selectedPart || group.File == portrait.File)
            throw new InvalidDataException(SongClipReferences.Invalid);
        var c = group.Direction!;
        var peer = portrait.Direction!.EntityId;
        var updated = c with
        {
            EntityId = c.EntityId == peer ? Guid.NewGuid().ToString("N") : c.EntityId,
            Layout = "group", Subjects = c.Subjects > 1 ? c.Subjects : 2, GroupPart = selectedPart,
            CountInFrame = "1", Name = name.Trim(), CanDuplicate = false, Reading = null,
            Gender = c.GroupPart == selectedPart ? c.Gender : "unspecified",
            Age = c.GroupPart == selectedPart ? c.Age : "", CastReview = null
        };
        if (!keepRole) updated = updated with { Category = "support", Lead = false, Role = "none", CanSing = false };
        var selected = group with { Direction = updated, Kind = SongClipDirectionReference.Kind(updated) };
        var review = new SongClipCastReview(Key(selected, groupHash, peer, portraitHash, portraitPart), peer, portraitPart);
        var linked = selected with { Direction = updated with { CastReview = review } };
        SongClipDirectionReference.Validate(linked);
        return linked;
    }
}
