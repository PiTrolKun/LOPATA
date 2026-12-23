using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIHub.Services.SongClip;

internal enum SongClipScriptLanguage { English, Russian }

internal sealed record SongClipMarkdownEdit(int Scene, string BaseRevision, string Text);
internal sealed record SongClipMarkdownImport(string Project, string Version, string SourceBinding,
    SongClipScriptLanguage Language, SongClipMarkdownEdit[] Edits,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TimingHash = null);

internal sealed class SongClipMarkdownException(string key, int? scene = null, Exception? inner = null)
    : IOException("SongClip.Screenwriter." + key, inner)
{
    internal int? Scene { get; } = scene;
}

internal static class SongClipScreenwriterMarkdown
{
    private const int Format = 1;
    private const string HeaderMarker = "<!-- lopata-songclip-script ";
    private const string SceneMarker = "<!-- lopata-scene ";
    private const string CommentEnd = " -->";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Header(int Format, string Project, string Version, string SourceBinding,
        SongClipScriptLanguage Language, JsonElement Provenance);
    private sealed record SceneHeader(int Scene, double Start, double End, string Revision, string TextHash, string Turbo);

    internal static bool IsComplete(SongClipScreenwriterState? state, SongClipScriptVersion? version) =>
        state is not null && version?.HasCompletePlan(state.Analysis) == true;

    internal static int Available(SongClipScriptVersion version, SongClipScriptLanguage language) =>
        version.Scenes.Count(scene => HasDescription(scene.Current, language));

    internal static string Export(SongClipAttempt attempt, SongClipScreenwriterState state, SongClipScriptVersion version,
        SongClipScriptLanguage language)
    {
        if (!IsComplete(state, version)) throw new SongClipMarkdownException("MarkdownNeedsScript");
        if (Available(version, language) != version.Scenes.Count) throw new SongClipMarkdownException("MarkdownLanguageUnavailable");
        var russian = language == SongClipScriptLanguage.Russian;
        var plan = version.CurrentPlan();
        var slots = version.Slots(state.Analysis);
        var recordedModels = version.Scenes.SelectMany(scene => russian
            ? scene.Current.EnglishModels.Concat(scene.Current.RussianModels) : scene.Current.EnglishModels);
        var provenance = new OutputProvenance
        {
            Scenario = "song-to-clip/screenwriter-export",
            ModelHistory = russian && version.Scenes.Any(scene => scene.Current.RussianModel is null)
                ? "recorded; some translation history unknown" : "recorded",
            Models = plan.Assistants.Concat(recordedModels).Distinct().ToArray()
        };
        using var facts = JsonDocument.Parse(provenance.Json());
        var header = new Header(Format, attempt.ProjectId, version.Id, state.SourceBinding, language, facts.RootElement);
        var title = string.Join(" ", attempt.Name.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (title.Length == 0) title = russian ? "Сценарий клипа" : "Music video script";
        var document = new StringBuilder().Append("# ").AppendLine(title).AppendLine()
            .AppendLine(Comment(HeaderMarker, header)).AppendLine();
        for (var index = 0; index < version.Scenes.Count; index++)
        {
            var history = version.Scenes[index];
            var slot = slots[index];
            var text = Description(history.Current, language);
            var turbo = Turbo(attempt, plan.Shots[index], history, russian);
            var entry = new SceneHeader(slot.Index, slot.StartSeconds, slot.EndSeconds, Revision(history, language),
                SongClipMontageProtocol.Hash(text), turbo);
            document.AppendLine(Comment(SceneMarker, entry)).AppendLine(Heading(slot, russian)).AppendLine()
                .AppendLine(turbo).AppendLine().AppendLine(Escape(text)).AppendLine();
        }
        return document.ToString();
    }

    internal static SongClipMarkdownImport Read(string document, SongClipAttempt attempt, SongClipScreenwriterState state,
        SongClipScriptVersion version)
    {
        if (!IsComplete(state, version)) throw new SongClipMarkdownException("MarkdownNeedsScript");
        var lines = document.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        if (lines.Length < 8 || !lines[0].StartsWith("# ", StringComparison.Ordinal) || lines[1].Length != 0)
            throw new SongClipMarkdownException("MarkdownFileInvalid");
        var header = ReadComment<Header>(lines[2], HeaderMarker);
        if (header.Format != Format || !Enum.IsDefined(header.Language)
            || header.Provenance.ValueKind != JsonValueKind.Object)
            throw new SongClipMarkdownException("MarkdownFileInvalid");
        if (header.Project != attempt.ProjectId || header.Version != version.Id || header.SourceBinding != state.SourceBinding)
            throw new SongClipMarkdownException("MarkdownFileMismatch");

        var slots = version.Slots(state.Analysis);
        var cursor = 3;
        while (cursor < lines.Length && string.IsNullOrWhiteSpace(lines[cursor])) cursor++;
        var seen = new HashSet<int>();
        var edits = new List<SongClipMarkdownEdit>();
        while (cursor < lines.Length)
        {
            var scene = ReadComment<SceneHeader>(lines[cursor++], SceneMarker);
            if (scene.Scene < 1 || scene.Scene > slots.Length || !seen.Add(scene.Scene))
                throw new SongClipMarkdownException("MarkdownSceneInvalid", scene.Scene);
            var slot = slots[scene.Scene - 1];
            if (cursor + 3 >= lines.Length || slot.Index != scene.Scene || scene.Start != slot.StartSeconds || scene.End != slot.EndSeconds
                || lines[cursor] != Heading(slot, header.Language == SongClipScriptLanguage.Russian)
                || lines[cursor + 1].Length != 0 || lines[cursor + 2] != scene.Turbo || lines[cursor + 3].Length != 0
                || string.IsNullOrEmpty(scene.Revision) || string.IsNullOrEmpty(scene.TextHash))
                throw new SongClipMarkdownException("MarkdownSceneInvalid", scene.Scene);

            var start = cursor + 4;
            cursor = start;
            while (cursor < lines.Length && !lines[cursor].StartsWith(SceneMarker, StringComparison.Ordinal)) cursor++;
            var text = Normalize(Unescape(string.Join('\n', lines.AsSpan(start, cursor - start).ToArray())));
            if (text.Length == 0) throw new SongClipMarkdownException("MarkdownSceneInvalid", scene.Scene);
            if (SongClipMontageProtocol.Hash(text) != scene.TextHash) edits.Add(new(scene.Scene, scene.Revision, text));
        }
        if (seen.Count != slots.Length)
            throw new SongClipMarkdownException("MarkdownSceneInvalid", slots.First(slot => !seen.Contains(slot.Index)).Index);
        return new(header.Project, header.Version, header.SourceBinding, header.Language, edits.OrderBy(edit => edit.Scene).ToArray(),
            SongClipMontageProtocol.Hash(slots));
    }

    internal static SongClipMarkdownEdit[] EditsToApply(SongClipMarkdownImport import, SongClipAttempt attempt,
        SongClipScreenwriterState state, SongClipScriptVersion version)
    {
        if (!IsComplete(state, version) || import.Project != attempt.ProjectId || import.Version != version.Id
            || import.SourceBinding != state.SourceBinding) throw new SongClipMarkdownException("MarkdownFileMismatch");
        if (import.TimingHash is { } timingHash ? timingHash != SongClipMontageProtocol.Hash(version.Slots(state.Analysis))
            : version.HasAdjustedLayout) throw new SongClipMarkdownException("MarkdownFileMismatch");
        if (!Enum.IsDefined(import.Language) || import.Edits is null) throw new SongClipMarkdownException("MarkdownFileInvalid");
        var edits = new List<SongClipMarkdownEdit>();
        var seen = new HashSet<int>();
        foreach (var edit in import.Edits)
        {
            if (edit.Scene < 1 || edit.Scene > version.Scenes.Count || !seen.Add(edit.Scene))
                throw new SongClipMarkdownException("MarkdownSceneInvalid", edit.Scene);
            var history = version.Scenes[edit.Scene - 1];
            if (Description(history.Current, import.Language) == edit.Text) continue;
            if (Revision(history, import.Language) != edit.BaseRevision || history.PendingRussian is not null)
                throw new SongClipMarkdownException("MarkdownSceneConflict", edit.Scene);
            ValidateEdit(version, edit.Scene, edit.Text, import.Language, allowChineseSource: true);
            edits.Add(edit);
        }
        return edits.ToArray();
    }

    internal static void ValidateEdit(SongClipScriptVersion version, int scene, string text, SongClipScriptLanguage language,
        bool allowChineseSource = false)
    {
        var plan = version.BasePlan!;
        var shot = version.CurrentShot(scene);
        var current = version.Scenes[scene - 1].Current.Text;
        var expected = SongClipScreenwriterTranslation.ReferenceMarkers(current).Distinct();
        var actual = SongClipScreenwriterTranslation.ReferenceMarkers(text).Distinct();
        try
        {
            if (!expected.SequenceEqual(actual)) throw new InvalidDataException();
            if (!allowChineseSource || !SongClipScreenwriterTranslation.HasHan(text))
            {
                if (language == SongClipScriptLanguage.English) SongClipScreenwriterTranslation.RequireEnglish(text);
                else if (!text.Any(c => c is >= '\u0400' and <= '\u052F')) throw new InvalidDataException();
            }
            SongClipMontageProtocol.ValidateEditedShot(shot with { Prompt = text }, plan.ReferenceRoles);
        }
        catch (InvalidDataException error) { throw new SongClipMarkdownException("MarkdownSceneInvalid", scene, error); }
    }

    private static string Revision(SongClipSceneHistory history, SongClipScriptLanguage language) =>
        SongClipMontageProtocol.Hash(new { history.Position, history.Current.Text, Visible = Description(history.Current, language) });

    private static bool HasDescription(SongClipSceneRevision revision, SongClipScriptLanguage language) =>
        language == SongClipScriptLanguage.Russian ? !string.IsNullOrWhiteSpace(revision.RussianText)
            : SongClipScreenwriterTranslation.IsEnglish(revision.Text);

    private static string Description(SongClipSceneRevision revision, SongClipScriptLanguage language) =>
        Normalize((language == SongClipScriptLanguage.Russian ? revision.RussianText : revision.Text) ?? "");

    private static string Normalize(string text) => text.ReplaceLineEndings("\n").Trim();

    private static string Heading(SongClipMontageSlot slot, bool russian) =>
        $"{(russian ? "## Сцена" : "## Scene")} {slot.Index.ToString(CultureInfo.InvariantCulture)} · {Time(slot.StartSeconds)}–{Time(slot.EndSeconds)}";

    private static string Time(double seconds) => TimeSpan.FromSeconds(seconds).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);

    private static string Turbo(SongClipAttempt attempt, SongClipMontageShot shot, SongClipSceneHistory history, bool russian)
    {
        var situational = SongClipDeno.IsSituational(attempt);
        var enabled = situational
            ? SongClipSceneTurbo.Choose(shot with { Prompt = history.Current.Text }, history.TurboOverride).Turbo
            : SongClipDeno.IsTurbo(attempt);
        var result = russian ? (enabled ? "**Турбо** — включено" : "**Турбо** — выключено")
            : (enabled ? "**Turbo** — on" : "**Turbo** — off");
        if (!situational) return result;
        return result + (history.TurboOverride.HasValue ? (russian ? " · вручную" : " · manual") : (russian ? " · автоматика" : " · automatic"));
    }

    private static string Comment<T>(string marker, T value) => marker + JsonSerializer.Serialize(value, Json) + CommentEnd;

    private static T ReadComment<T>(string line, string marker)
    {
        if (!line.StartsWith(marker, StringComparison.Ordinal) || !line.EndsWith(CommentEnd, StringComparison.Ordinal))
            throw new SongClipMarkdownException("MarkdownFileInvalid");
        try
        {
            return JsonSerializer.Deserialize<T>(line[marker.Length..^CommentEnd.Length], Json)
                ?? throw new SongClipMarkdownException("MarkdownFileInvalid");
        }
        catch (JsonException error) { throw new SongClipMarkdownException("MarkdownFileInvalid", inner: error); }
    }

    private static string Escape(string text) => string.Join('\n', text.Split('\n')
        .Select(line => line.TrimStart('\\').StartsWith(SceneMarker, StringComparison.Ordinal) ? "\\" + line : line));

    private static string Unescape(string text) => string.Join('\n', text.Split('\n')
        .Select(line => line.StartsWith('\\') && line.TrimStart('\\').StartsWith(SceneMarker, StringComparison.Ordinal) ? line[1..] : line));
}
