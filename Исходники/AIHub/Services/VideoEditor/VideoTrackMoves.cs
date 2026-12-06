namespace AIHub.Services.VideoEditor;

internal sealed record VideoTrackTransfer(string SourceId, string? TargetId, bool Subtitle = false);
internal sealed record VideoTrackMovePlan(VideoTrackTransfer[] Transfers, string? Error = null)
{
    internal bool CreatesTracks => Transfers.Any(transfer => transfer.TargetId is null);
}

internal static class VideoTrackMoves
{
    internal static int InsertionIndex(List<VideoTrack> tracks, string kind)
    {
        var index = tracks.FindIndex(track => track.Kind == kind);
        return index < 0 ? tracks.Count : index;
    }

    internal static VideoTrackMovePlan Plan(VideoProject project, IReadOnlyCollection<VideoItemId> items,
        VideoItemId anchor, string? targetId, bool create)
    {
        var clips = VideoSelectionEditing.Clips(project, items, requireUnlocked: false).ToHashSet();
        var owners = project.Tracks.Where(track => track.Clips.Any(clips.Contains)).ToArray();
        if (owners.Any(track => track.Locked)) return new([], "SelectionLocked");
        if (!create && targetId is null) return new([]);
        if (anchor.Subtitle) return PlanSubtitles(project, items, anchor, targetId, create);

        var source = owners.FirstOrDefault(track => track.Clips.Any(clip => clip.Id == anchor.Id));
        if (source is null) return new([], "MoveIncompatible");
        var sameKind = owners.Where(track => track.Kind == source.Kind).ToArray();
        if (create)
        {
            var linkIds = sameKind.SelectMany(track => track.Clips)
                .Where(clips.Contains).Select(clip => clip.LinkId).OfType<string>().ToHashSet();
            var toCreate = owners.Where(track => track.Kind == source.Kind ||
                track.Clips.Any(clip => clips.Contains(clip) && clip.LinkId is { } id && linkIds.Contains(id))).ToArray();
            if (project.Tracks.Count + toCreate.Length > 256) return new([], "MoveTrackLimit");
            return new(toCreate.Select(track => new VideoTrackTransfer(track.Id, null)).ToArray());
        }

        var tracks = project.Tracks.Where(track => track.Kind == source.Kind).ToList();
        var target = tracks.FindIndex(track => track.Id == targetId);
        if (target < 0) return new([], "MoveIncompatible");
        var offset = target - tracks.IndexOf(source);
        var result = new List<VideoTrackTransfer>();
        foreach (var owner in sameKind)
        {
            var destination = tracks.IndexOf(owner) + offset;
            if (destination < 0 || destination >= tracks.Count) return new([], "MoveGroupOutside");
            if (tracks[destination].Locked) return new([], "MoveTargetLocked");
            if (tracks[destination] != owner) result.Add(new(owner.Id, tracks[destination].Id));
        }
        return new(result.ToArray());
    }

    private static VideoTrackMovePlan PlanSubtitles(VideoProject project, IReadOnlyCollection<VideoItemId> items,
        VideoItemId anchor, string? targetId, bool create)
    {
        var source = project.Narration.FirstOrDefault(cue => cue.Id == anchor.Id);
        if (source is null) return new([], "MoveIncompatible");
        var selected = items.Where(item => item.Subtitle).Select(item => item.Id).ToHashSet();
        var rows = project.Narration.GroupBy(VideoSubtitles.RowKey).ToArray();
        var owners = rows.Where(row => row.Any(cue => selected.Contains(cue.Id))).ToArray();
        if (create) return new(owners.Select(row => new VideoTrackTransfer(row.Key, null, true)).ToArray());

        var sameLanguage = rows.Where(row => row.First().Language == source.Language).Select(row => row.Key).ToList();
        var target = sameLanguage.FindIndex(key => key == targetId);
        if (target < 0) return new([], "MoveIncompatible");
        var offset = target - sameLanguage.IndexOf(VideoSubtitles.RowKey(source));
        var result = new List<VideoTrackTransfer>();
        foreach (var owner in owners)
        {
            var start = sameLanguage.IndexOf(owner.Key);
            if (start < 0) continue;
            var destination = start + offset;
            if (destination < 0 || destination >= sameLanguage.Count) return new([], "MoveGroupOutside");
            if (start != destination) result.Add(new(owner.Key, sameLanguage[destination], true));
        }
        return new(result.ToArray());
    }

    internal static string? Apply(VideoProject project, IReadOnlyCollection<VideoItemId> items, VideoItemId anchor,
        double delta, string? targetId, bool create, Func<string, string> trackName)
    {
        var plan = Plan(project, items, anchor, targetId, create);
        if (plan.Error is { } error) throw new InvalidOperationException("VideoEditor." + error);
        var selected = VideoSelectionEditing.Clips(project, items).ToHashSet();
        var owners = project.Tracks.ToDictionary(track => track.Id);
        var moves = plan.Transfers.Where(transfer => !transfer.Subtitle).Select(transfer =>
        {
            var source = owners[transfer.SourceId];
            var moving = source.Clips.Where(selected.Contains).ToArray();
            return (Source: source, Clips: moving, Target: transfer.TargetId is { } id ? owners[id] : new VideoTrack { Kind = source.Kind },
                IsNew: transfer.TargetId is null);
        }).ToArray();

        if (delta != 0) VideoSelectionEditing.Move(project, items, delta);
        foreach (var move in moves.Where(move => move.IsNew).GroupBy(move => move.Target.Kind))
        {
            var insertion = InsertionIndex(project.Tracks, move.Key);
            var count = project.Tracks.Count(track => track.Kind == move.Key);
            foreach (var item in move)
            {
                var name = trackName(move.Key);
                do { item.Target.Name = name + " " + ++count; }
                while (project.Tracks.Any(track => track.Name.Equals(item.Target.Name, StringComparison.OrdinalIgnoreCase)));
                project.Tracks.Insert(insertion++, item.Target);
            }
        }
        // Take all clips out of their old rows before adding any to a destination row.
        foreach (var move in moves) move.Source.Clips.RemoveAll(move.Clips.Contains);
        foreach (var move in moves) move.Target.Clips.AddRange(move.Clips);
        ApplySubtitles(project, items, plan, trackName);
        return project.Tracks.FirstOrDefault(track => track.Clips.Any(clip => clip.Id == anchor.Id))?.Id;
    }

    private static void ApplySubtitles(VideoProject project, IReadOnlyCollection<VideoItemId> items,
        VideoTrackMovePlan plan, Func<string, string> trackName)
    {
        if (!plan.Transfers.Any(transfer => transfer.Subtitle)) return;
        var selected = items.Where(item => item.Subtitle).Select(item => item.Id).ToHashSet();
        var rows = project.Narration.GroupBy(VideoSubtitles.RowKey).ToDictionary(row => row.Key, row => row.ToArray());
        var next = rows.Count;
        var changes = plan.Transfers.Where(transfer => transfer.Subtitle).Select(transfer =>
        {
            var source = rows[transfer.SourceId];
            var moved = source.Where(cue => selected.Contains(cue.Id)).ToArray();
            if (transfer.TargetId is { } id)
            {
                var target = rows[id][0];
                return (Moved: moved, Track: target.SubtitleTrackId, Title: target.SubtitleTitle, New: false,
                    Default: rows[id].Any(cue => cue.SubtitleDefault), Forced: rows[id].Any(cue => cue.SubtitleForced));
            }
            return (Moved: moved, Track: Guid.NewGuid().ToString("N"), Title: trackName("subtitle") + " " + ++next, New: true,
                Default: moved.Length == source.Length && source.Any(cue => cue.SubtitleDefault), Forced: source.Any(cue => cue.SubtitleForced));
        }).ToArray();
        foreach (var change in changes)
        foreach (var cue in change.Moved)
        {
            cue.SubtitleTrackId = change.Track;
            cue.SubtitleTitle = change.Title;
            cue.SubtitleDefault = change.Default;
            cue.SubtitleForced = change.Forced;
        }
        var newRows = changes.Where(change => change.New).SelectMany(change => change.Moved).ToArray();
        if (newRows.Length == 0) return;
        var shifted = newRows.ToHashSet();
        project.Narration.RemoveAll(shifted.Contains);
        project.Narration.AddRange(newRows);
    }
}
