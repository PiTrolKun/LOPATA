using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal sealed class LightPart
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

// Empty Parts means explicit silence. A gap between intervals means unknown.
internal sealed record LightSpan
{
    public double Start { get; init; }
    public double End { get; init; }
    public string[] Parts { get; init; } = [];
    public bool Confirmed { get; init; }
    internal bool Overlaps(LightSpan other) => Start < other.End && End > other.Start;
}

internal sealed class LightEvent
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public int Order { get; set; }
    public string Action { get; set; } = "";
    public string Result { get; set; } = "";
    public double? Start { get; set; }
    public double? End { get; set; }
}

internal sealed class LightCard
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Category { get; set; } = "performer";
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    public string Description { get; set; } = "";
    public string Keep { get; set; } = "";
    public string Target { get; set; } = "";
    public string[] Parts { get; set; } = [];
    // A proposed assignment remains a draft until the user presses the link button.
    public string[]? ProposedParts { get; set; }
    internal string[] SelectedParts => ProposedParts ?? Parts;
    public string[] Files { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LightLayer>? Layers { get; set; }
    internal IEnumerable<string> AllFiles => Files.Concat((Layers ?? []).Select(x => x.File).Where(f => f.Length > 0));
    internal IEnumerable<LightLayer> Wardrobe => (Layers ?? []).Where(x => !x.Empty);
    public List<LightEvent> Events { get; set; } = [];
    internal bool Empty => !Wardrobe.Any() && Files.Length == 0 && Name.Trim().Length == 0 && Description.Trim().Length == 0
        && Role.Trim().Length == 0 && Parts.Length == 0 && Target.Trim().Length == 0 && Keep.Trim().Length == 0 && Events.Count == 0;
}

internal sealed class LightProMaterials
{
    public bool Instrumental { get; set; }
    // A single manually added part is still editable in older drafts.
    public bool SinglePerformer { get; set; }
    public double Duration { get; set; }
    public List<LightPart> Parts { get; set; } = [];
    public List<LightSpan> Spans { get; set; } = [];
    public List<LightCard> Cards { get; set; } = [];
    public string Correction { get; set; } = "";
    public Dictionary<string, int> Numbers { get; set; } = [];
    public string Artist { get; set; } = "";
    public string Title { get; set; } = "";
    // Kept out of saved/imported data and model requests pending lightPRO §5.
    // public string DescriptionDetail { get; set; } = "Standard";
    // Verified end times prevent a long instrumental break from inheriting the last vocal line.
    public Dictionary<long, double> CueEnds { get; set; } = [];

    internal List<LightEvent> OrderedEvents() => Cards.SelectMany(c => c.Events)
        .OrderBy(x => x.Order > 0 ? x.Order : int.MaxValue).ToList();

    internal void MoveEvent(LightEvent item, LightEvent target)
    {
        var all = OrderedEvents();
        var source = all.IndexOf(item);
        var destination = all.IndexOf(target);
        if (source < 0 || destination < 0 || source == destination) return;
        all.RemoveAt(source);
        all.Insert(destination, item);
        for (var i = 0; i < all.Count; ++i) all[i].Order = i + 1;
        foreach (var card in Cards) card.Events.Sort((a, b) => a.Order.CompareTo(b.Order));
    }

    internal void AddEvent(LightCard card)
    {
        var events = OrderedEvents();
        for (var i = 0; i < events.Count; ++i) events[i].Order = i + 1;
        card.Events.Add(new() { Order = events.Count + 1 });
    }

    internal string NextId(string prefix)
    {
        var max = Numbers.GetValueOrDefault(prefix);
        foreach (var part in Parts)
            if (part.Id.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(part.Id.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
                max = Math.Max(value, max);
        return prefix + (max + 1).ToString(CultureInfo.InvariantCulture);
    }

    internal LightPart AddPart(string prefix, string name)
    {
        if (SinglePerformer) throw new InvalidOperationException(nameof(SinglePerformer));
        var part = new LightPart { Name = name, Id = NextId(prefix) };
        Numbers[prefix] = int.Parse(part.Id.AsSpan(prefix.Length), CultureInfo.InvariantCulture);
        Parts.Add(part);
        return part;
    }

    internal void RemovePart(string id)
    {
        if (SinglePerformer) throw new InvalidOperationException(nameof(SinglePerformer));
        if (id.Length > 1 && int.TryParse(id.AsSpan(1), out var number))
            Numbers[id[..1]] = Math.Max(number, Numbers.GetValueOrDefault(id[..1]));
        Parts.RemoveAll(part => part.Id == id);
        // Removing the final voice does not imply silence.
        Spans = Spans.Where(x => !x.Parts.Contains(id) || x.Parts.Length > 1)
            .Select(x => x with { Parts = x.Parts.Where(p => p != id).ToArray() }).ToList();
        foreach (var card in Cards)
        {
            card.Parts = card.Parts.Where(p => p != id).ToArray();
            if (card.ProposedParts != null) card.ProposedParts = card.ProposedParts.Where(p => p != id).ToArray();
        }
    }

    internal void FixSinglePerformer(LightPart choice, string timing)
    {
        if (SinglePerformer || Instrumental || !choice.Id.StartsWith('Ж') && !choice.Id.StartsWith('М'))
            throw new InvalidOperationException(nameof(SinglePerformer));
        var lead = Parts.FirstOrDefault(p => p.Id == choice.Id) ?? AddPart(choice.Id[..1], choice.Name);
        // Keep manually timed vocals outside the lyrics, including songs without LRC.
        Spans = Spans.Select(s => s.Parts.Length == 0 ? s : s with { Parts = [lead.Id], Confirmed = true }).ToList();
        foreach (var other in Parts.Where(p => p != lead).ToArray()) RemovePart(other.Id);
        SinglePerformer = true;
        AssignSinglePerformerLines(timing);
    }

    internal void AssignSinglePerformerLines(string timing, bool replaceTiming = false)
    {
        var lead = Parts.Single();
        var silence = Spans.Where(x => x.Parts.Length == 0).ToArray();
        var lines = Lines(timing);
        if (replaceTiming && lines.Count > 0) Spans.Clear();
        Assign(lines.Select(x => x.Interval), [lead.Id]);
        // Explicit instrumental breaks take precedence even inside a lyric interval.
        Assign(silence, []);
    }

    // Only assign selected intervals. Keep both sides of any split fragment and all explicit gaps.
    internal void Assign(IEnumerable<LightSpan> ranges, string[]? ids)
    {
        if (SinglePerformer && (ids == null || ids.Length > 0 && (ids.Length != 1 || ids[0] != Parts[0].Id)))
            throw new InvalidOperationException(nameof(SinglePerformer));
        var spans = Spans.ToList();
        foreach (var range in ranges)
        {
            if (!(range.Start >= 0 && range.Start < range.End && range.End <= Duration))
                throw new ArgumentOutOfRangeException(nameof(ranges));
            var changed = new List<LightSpan>();
            foreach (var old in spans)
            {
                if (!old.Overlaps(range)) { changed.Add(old); continue; }
                if (old.Start < range.Start) changed.Add(old with { End = range.Start });
                if (old.End > range.End) changed.Add(old with { Start = range.End });
            }
            if (ids is not null) changed.Add(range with { Parts = ids.Distinct().ToArray(), Confirmed = true });
            spans = changed;
        }
        Spans = spans.OrderBy(x => x.Start).ToList();
    }

    internal void Bind(LightCard card, string[] ids)
    {
        if (!Cards.Contains(card) || ids.Any(id => Parts.All(x => x.Id != id)))
            throw new ArgumentException(nameof(ids));
        foreach (var other in Cards.Where(x => x != card && x.Category == "performer"))
            other.Parts = other.Parts.Except(ids).ToArray();
        card.Parts = ids.Distinct().ToArray();
        card.ProposedParts = null;
    }

    // Only explicit numbered party tags are evidence. Gender / style / section tags are not identities.
    internal IReadOnlyList<(LightSpan Interval, string Text)> Lines(string timing, bool suggest = false)
    {
        var cues = new List<(double Start, string Text, string[] Tags)>();
        foreach (var row in timing.Split('\n'))
        {
            var labels = Regex.Matches(row, @"\[((?:[ЖМХГ][1-9]\d{0,3})(?:\s*[+,/]\s*[ЖМХГ][1-9]\d{0,3})*)\]")
                .SelectMany(x => Regex.Split(x.Groups[1].Value, @"\s*[+,/]\s*")).Distinct().ToArray();
            var parsed = new List<SongClipLyricCue>();
            SongClipVisualProtocol.ReadTimingRow(row, parsed);
            foreach (var cue in parsed.Where(x => x.StartSeconds < Duration))
                cues.Add((cue.StartSeconds, cue.Text, labels));
        }
        var groups = cues.GroupBy(x => x.Start).OrderBy(g => g.Key).ToArray();
        var rows = new List<(LightSpan, string)>();
        for (int i = 0; i < groups.Length; ++i)
        {
            var group = groups[i];
            double end = i + 1 < groups.Length ? groups[i + 1].Key : Duration;
            if (CueEnds.TryGetValue((long)Math.Round(group.Key * 100, MidpointRounding.AwayFromZero), out var verified)
                && verified > group.Key) end = Math.Min(verified, end);
            var slot = new LightSpan { Start = group.Key, End = end };
            rows.Add((slot, string.Join(" / ", group.Select(x => x.Text).Distinct())));
            var labels = group.SelectMany(x => x.Tags).Distinct().ToArray();
            if (!suggest || SinglePerformer || labels.Length == 0 || Spans.Any(x => x.Overlaps(slot))) continue;
            foreach (var tag in labels)
                if (Parts.All(x => x.Id != tag)) Parts.Add(new() { Id = tag, Name = tag });
            Spans.Add(slot with { Parts = labels });
        }
        return rows;
    }
}
