using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIHub.Services.VideoPreparation;
using AIHub.Models;

namespace AIHub.Services.SongClip;

internal sealed partial class SongClipProject
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LightProDraft? LightPro { get; set; }
}

internal sealed record LightChoice(string Answer, string Effect);
internal sealed record LightQuestion(string Topic, string Question, LightChoice[] Options, string Advice);
internal sealed record LightDecision(string Topic, string Question, string Answer, bool Delegated);
internal sealed record LightEntry(DateTimeOffset Time, int Version, string Kind, string Text);
internal sealed record LightWarning(string Fragment, string Reason, string Proposal, bool Accepted = false,
    string Scope = "story");
internal sealed partial class LightProDraft
{
    internal const string Kind = "song.clip.lightpro";
    public int Step { get; set; } = 1;
    public int MaterialReturnStep { get; set; }
    public bool NeedsRecap { get; set; }
    public int Version { get; set; } = 1;
    public LightProMaterials Materials { get; set; } = new();
    public string MaterialSummary { get; set; } = "";
    public string MaterialKey { get; set; } = "";
    public string Idea { get; set; } = "";
    public int IdeaKind { get; set; } = 1;
    public string Understanding { get; set; } = "";
    public string Suggestion { get; set; } = "";
    public string[] Topics { get; set; } = [];
    public List<LightQuestion> Asked { get; set; } = [];
    public LightQuestion? Current { get; set; }
    public List<LightDecision> Decisions { get; set; } = [];
    public string Input { get; set; } = "";
    public string PendingAnswer { get; set; } = "";
    public string Conflict { get; set; } = "";
    public string Correction { get; set; } = "";
    public string Intent { get; set; } = "";
    public bool Vertical { get; set; }
    public bool FullReview { get; set; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LightVocalPolicy? VocalPolicy { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool VocalPolicyChecked { get; set; }
    public string Story { get; set; } = "";
    public LightWarning[] Warnings { get; set; } = [];
    public bool StoryChecked { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LightDetailMoment[]? DetailMoments { get; set; }
    public LightProduction Production { get; set; } = new();
    public List<LightEntry> History { get; set; } = [];
    public string Pending { get; set; } = "";
    public SongClipAttempt? InputSnapshot { get; set; }
    public string SongHash { get; set; } = "";
    public string RevisionText { get; set; } = "";
    public int SceneIndex { get; set; }
    public int ApprovedVersion { get; set; }
    public string? StartedAttempt { get; set; }
    public bool Delegated { get; set; }
    // Never deserialize a launch permission. Reopening always restores manual review.
    [JsonIgnore] public int? AutoVersion { get; private set; }
    internal bool Automatic => AutoVersion == Version;
    internal void Record(string kind, string text) => History.Add(new(DateTimeOffset.UtcNow, Version, kind, text));
    internal void Trust(bool confirmed, bool start)
    {
        if (confirmed) Record("review.delegated", "10–12");
        if (!confirmed || !start) { Revoke(); return; }
        AutoVersion = Version;
        Record("launch.authorized", "once");
    }
    internal void Revoke()
    {
        if (Automatic) Record("launch.revoked", "");
        AutoVersion = null;
    }
    // A changed requirement belongs to the card and the next approved brief. Never infer
    // consent to change it from a request to revise a shot.
    internal bool ChangeResults(IReadOnlyDictionary<string,string> results)
    {
        var updates = Materials.OrderedEvents().Where(e => results.TryGetValue(e.Id, out var value)
            && value.Trim() != e.Result.Trim()).ToArray();
        if (updates.Length == 0) return false;
        Record("requirements.revised", JsonSerializer.Serialize(updates.Select(e =>
            new { e.Id, before = e.Result, after = results[e.Id].Trim() })));
        Change(8);
        foreach (var e in updates) e.Result = results[e.Id].Trim();
        MaterialKey = MaterialSummary = "";
        return true;
    }
    internal void ChangeStory(string story, string change)
    {
        if (Story.Length != 0)
        {
            Record("story.archived", Story);
            Change(10);
        }
        Record("story.change", change);
        Story = story;
        DetailMoments = null;
        Warnings = [];
        StoryChecked = false;
        RevisionText = "";
    }
    internal bool Consume(string attempt)
    {
        if (StartedAttempt == attempt) return false;
        StartedAttempt = attempt;
        Record(Automatic ? "launch.automatic" : "launch.manual", attempt);
        AutoVersion = null;
        return true;
    }
    internal void Change(int step)
    {
        Revoke();
        Version++;
        if (step <= 10) DetailCheck = null;
        if (step <= 6)
        {
            Understanding = Suggestion = Conflict = "";
            Topics = [];
            if (step > 5 || MaterialReturnStep is not (7 or 8))
            {
                if (PendingAnswer.Length > 0) Record("partial.archived", PendingAnswer);
                PendingAnswer = "";
                Asked.Clear();
                Current = null;
                Delegated = false;
            }
        }
        if (step <= 8) NeedsRecap = true;
        if (step <= 8) { ApprovedVersion = 0; Intent = ""; }
        if (step <= 9)
        {
            if (Story.Length != 0) Record("story.archived", Story);
            Story = "";
            DetailMoments = null;
            VocalPolicy = null;
            VocalPolicyChecked = false;
            StoryChecked = false;
            Warnings = [];
            InputSnapshot = null;
        }
        if (step <= 10)
        {
            if (Production.Scenes.Length > 0) Record("scenes.archived", JsonSerializer.Serialize(Production.Scenes));
            Production = new();
            SceneIndex = 0;
            RevisionText = "";
        }
    }

    internal string? NextTopic => Topics.FirstOrDefault(topic => !Decisions.Any(d => d.Topic == topic));
    internal bool CanAsk(string topic, string question) =>
        !string.IsNullOrWhiteSpace(question) && topic == NextTopic &&
        Asked.Count(x => x.Topic == topic) < 4 &&
        !Asked.Any(x => Canonical(x.Question) == Canonical(question)
            || x.Topic == topic && SameChoice(x.Question,question));
    private static string Canonical(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    private static bool SameChoice(string first, string second)
    {
        static HashSet<string> Terms(string text) => System.Text.RegularExpressions.Regex
            .Matches(text.ToLowerInvariant().Replace('ё','е'), @"[\p{L}\d]+")
            .Select(m => m.Value).Where(t => t is not ("бы" or "ли" or "вы" or "хотите" or "пожалуйста"
                or "please" or "would" or "you" or "like" or "the" or "a" or "to")).ToHashSet();
        var a = Terms(first);
        var b = Terms(second);
        return a.Count >= 3 && a.SetEquals(b);
    }
    internal void Decide(string answer, bool delegated)
    {
        if (Current is not { } current) return;
        Decisions.RemoveAll(a => a.Topic == current.Topic);
        Decisions.Add(new(current.Topic, current.Question, PendingAnswer + answer, delegated));
        PendingAnswer = "";
        Record(delegated ? "delegate" : "answer", current.Question + "\n" + answer);
        Current = null;
        Input = "";
    }
}
