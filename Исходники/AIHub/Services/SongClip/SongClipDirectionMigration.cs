namespace AIHub.Services.SongClip;

// Draft projection only. Never apply this to the reference list of an attempt.
internal static class SongClipDirectionMigration
{
    internal static bool Missing(SongClipReference item) =>
        string.IsNullOrWhiteSpace(item.Description) || string.IsNullOrWhiteSpace(item.Kind);

    internal static SongClipReference[] Cards(SongClipReference[] references)
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in references)
            if (item.Direction is { } card && !string.IsNullOrWhiteSpace(item.CharacterId))
                known.TryAdd(item.CharacterId, card.EntityId);

        SongClipReference Convert(SongClipReference item)
        {
            if (item.Direction is not null || item.Kind is not ("performer" or "world" or "object"))
                return item;
            var identity = Guid.NewGuid().ToString("N");
            if (!string.IsNullOrWhiteSpace(item.CharacterId) && !known.TryAdd(item.CharacterId, identity))
                identity = known[item.CharacterId];
            // Legacy "performer" allows singing. It says nothing about lead vs backing vocals.
            var inherited = new SongClipDirectionCard
            {
                EntityId = identity,
                Category = item.Kind,
                Views = 1,
                Subjects = 1,
                CanSing = item.Kind == "performer"
            };
            return item with { Direction = inherited };
        }

        return references.Select(Convert).ToArray();
    }
}
