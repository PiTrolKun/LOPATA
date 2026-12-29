using System.IO;
using System.Text;

namespace AIHub.Services.SongClip;

// Both the reader and exporter consume the same materialized version, including off-screen scenes.
internal sealed class SongClipInspectionDocument
{
    internal sealed record Paragraph(string Title, string Text);
    internal sealed record Scene(int Index, string Title, Paragraph[] Sections);
    internal enum Part { Story, Script, Both }

    internal string Title { get; }
    internal string Mode { get; }
    internal string Status { get; }
    internal string ProjectId { get; }
    internal string AttemptId { get; }
    internal bool Partial { get; }
    internal Paragraph Story { get; }
    internal Scene[] Scenes { get; }
    internal string Style { get; }
    private readonly OutputModelUse[] _models;
    private readonly SongClipRunMode _mode;
    private readonly Func<string, string> _localize;
    internal string L(string key) => _localize("SongClip.Inspect." + key);

    internal SongClipInspectionDocument(SongClipAttempt attempt, SongClipInspection source, Func<string, string> localize)
    {
        _localize = localize;
        ProjectId = attempt.ProjectId;
        AttemptId = attempt.Id;
        Title = attempt.Name.ReplaceLineEndings(" ").Trim();
        _mode = SongClipRunMode.From(attempt);
        Mode = SongClipRunMode.Label(_mode, localize);
        Partial = source.Partial;
        Status = L(Partial ? "Partial" : "Current");
        var pictures = SongClipReferences.For(attempt);
        var roles = source.Montage?.ReferenceRoles ?? source.Visual?.ReferenceRoles;
        var story = attempt.InspectionNotes?.Story ?? source.Story?.Text;
        var style = source.Montage?.GlobalStyle ?? source.Visual?.GlobalStyle ?? "";
        var wish = attempt.Settings.Prompt.Trim();
        Story = !string.IsNullOrWhiteSpace(story) ? new("", story.Trim()) :
            new(L(Partial ? "StoryPending" : "NoStory"), wish.Length > 0 ? L("Description") + "\n" + wish :
                style.Length > 0 ? L("Style") + "\n" + style : L(Partial ? "Waiting" : "SeeScript"));
        Style = style;
        _models = (source.Montage?.Assistants ?? source.Visual?.Assistants ?? [])
            .Concat(attempt.ApprovedScript?.SceneModels ?? [])
            .Concat(source.Story == null ? [] : new[] { source.Story.Model }).Distinct().ToArray();

        Scenes = source.Montage?.Shots.Select(s => MakeScene(s.Index, s.StartSeconds, s.StartSeconds + s.DurationSeconds,
            s.Prompt, s.LyricAnchors, s.ReferenceIndices, s.ShotSize, s.CameraAngle, s.Transition)).ToArray()
            ?? source.Visual?.Scenes.Select(s => MakeScene(s.Index, s.StartSeconds, s.EndSeconds, s.Prompt, s.LyricAnchors,
                SongClipSubjectVariants.Markers().Matches(s.Prompt).Select(SongClipSubjectVariants.SourceIndex).Distinct()))
                .ToArray() ?? [];

        Scene MakeScene(int index, double start, double end, string prompt, string[] lyrics, IEnumerable<int> references,
            string size = "", string angle = "", string transition = "")
        {
            var sections = new List<Paragraph>();
            void Include(string label, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value)) sections.Add(new(L(label), value.Trim()));
            }
            Include("Lyrics", string.Join("\n", lyrics));
            Include("Action", prompt);
            Include("Framing", string.Join(" · ", new[] { size, angle }.Where(x => !string.IsNullOrWhiteSpace(x))));
            Include("Transition", transition);
            Include("Cast", string.Join("\n", references.Select(Reference)));
            Include("Team", attempt.InspectionNotes?.Scenes.GetValueOrDefault(index));
            return new(index, $"{index} · {Time(start)}–{Time(end)}", sections.ToArray());
        }

        string Reference(int index)
        {
            var picture = index > 0 && index <= pictures.Length ? pictures[index - 1] : null;
            var role = roles?.FirstOrDefault(r => r.Index == index);
            var kind = (picture?.Kind ?? role?.Kind) switch
            {
                "performer" => localize("SongClip.ReferencePerformer"),
                "object" => localize("SongClip.ReferenceObject"),
                "world" => localize("SongClip.ReferenceWorld"),
                _ => null
            };
            string?[] parts = [$"№ {index}", picture?.Direction?.Name, kind, picture?.Description, role?.Description];
            return string.Join(" · ", parts.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
        }
    }

    private static string Time(double seconds)
    {
        var ms = (long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);
        return FormattableString.Invariant($"{ms / 60000:D2}:{ms / 1000 % 60:D2}.{ms % 1000:D3}");
    }

    internal string Markdown(Part part)
    {
        var origin = new OutputProvenance
        {
            Scenario = "song-to-clip/inspection", SongClipMode = _mode,
            ModelHistory = _models.Length == 0 ? "not-applicable" : "recorded", Models = _models
        };
        var text = new StringBuilder().Append("# ").AppendLine(Title).AppendLine()
            .AppendLine($"{Mode} · {Status}").AppendLine()
            .AppendLine($"<!-- LOPATA_VIDEO {origin.Json()} -->").AppendLine();
        void Write(Paragraph paragraph)
        {
            if (paragraph.Title.Length > 0) text.Append("### ").AppendLine(paragraph.Title).AppendLine();
            text.AppendLine(paragraph.Text).AppendLine();
        }
        if (part != Part.Script)
        {
            text.Append("# ").AppendLine(L("Story")).AppendLine();
            Write(Story);
        }
        if (part != Part.Story)
        {
            text.Append("# ").AppendLine(L("Script")).AppendLine();
            if (Style.Length > 0) Write(new(L("Style"), Style));
            if (Scenes.Length == 0) text.AppendLine(L("Waiting"));
            foreach (var scene in Scenes)
            {
                text.Append("## ").AppendLine(scene.Title).AppendLine();
                foreach (var paragraph in scene.Sections) Write(paragraph);
            }
        }
        return text.ToString();
    }

    internal async Task SaveAsync(SongClipStore store, Part part, string target, CancellationToken token)
    {
        if (!Path.GetExtension(target).Equals(".md", StringComparison.OrdinalIgnoreCase) || !store.CanExportTo(ProjectId, target))
            throw new InvalidDataException(_localize("SongClip.Library.ExportOutside"));
        var copy = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(copy, Markdown(part), new UTF8Encoding(false), token);
            token.ThrowIfCancellationRequested();
            File.Move(copy, target, true);
        }
        finally
        {
            if (File.Exists(copy)) File.Delete(copy);
        }
    }
}
