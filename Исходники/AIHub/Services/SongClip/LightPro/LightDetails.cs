using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIHub.Services.SongClip;

internal sealed class LightLayer
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Look { get; set; } = "";
    public string Over { get; set; } = "";
    public string Fit { get; set; } = "";
    public string Initial { get; set; } = "";
    public string Allowed { get; set; } = "";
    public string File { get; set; } = "";
    public string Description { get; set; } = "";
    public LightResolution? Resolution { get; set; }
    internal LightResolution? Accepted => File.Length != 0 || !string.IsNullOrWhiteSpace(Resolution?.Answer)
        ? Resolution : null;
    internal bool Empty => Accepted == null && new[] { Name, Look, Over, Fit, Initial, Allowed, File }.All(string.IsNullOrWhiteSpace);
    internal string Notes => string.Join(" · ", new[] { Name, Look, Over, Fit, Initial, Allowed, Resolution?.Answer }
        .Where(x => !string.IsNullOrWhiteSpace(x)));
    internal object ForDirector() => new { Name, Look, Over, Fit, Initial, Allowed, observed = Description,
        reference = File.Length > 0, accepted = Accepted?.Answer };
}

internal sealed record LightResolution(string Item, string Question, string Answer, bool Delegated, string Evidence, string CardId)
{
    public string Outer { get; init; } = "";
}
internal sealed record LightInquiry(string Kind, string CardId, string LayerId, string Item, string Evidence,
    string Question, string Advice)
{
    public string Outer { get; init; } = "";
    public string Input { get; set; } = "";
    public string Photo { get; set; } = "";
}
internal sealed record LightDetailCheck(int Step, string Key, LightInquiry[] Questions);

internal sealed partial class LightProDraft
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LightDetailCheck? DetailCheck { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LightResolution>? PropDetails { get; set; }

    internal LightInquiry? Inquiry => DetailCheck?.Questions.FirstOrDefault();
    internal IEnumerable<LightResolution> Resolutions => Materials.Cards.SelectMany(c => c.Wardrobe)
        .Select(layer => layer.Accepted).OfType<LightResolution>()
        .Concat((PropDetails ?? []).Where(p => p.CardId.Length == 0 ? !string.IsNullOrWhiteSpace(p.Answer) :
            Materials.Cards.Any(c => c.Id == p.CardId && (c.Files.Length > 0 || !string.IsNullOrWhiteSpace(p.Answer)))));

    // A reference is optional. A layer belongs to one actor, never to the cast as an extra subject.
    internal void ResolveDetail(string answer, bool delegateChoice)
    {
        if (DetailCheck is not { } batch || Inquiry is not { } current)
            throw new InvalidOperationException(nameof(Inquiry));
        var value = delegateChoice ? current.Advice : answer.Trim();
        if (value.Length == 0 && current.Photo.Length == 0) throw new InvalidOperationException(nameof(answer));
        var card = Materials.Cards.FirstOrDefault(c => c.Id == current.CardId);
        var decision = new LightResolution(current.Item, current.Question, value, delegateChoice, current.Evidence, current.CardId)
            { Outer = current.Outer };
        if (current.Kind == "layer" && card != null)
        {
            var layers = card.Layers ??= [];
            var layer = layers.FirstOrDefault(l => l.Id == current.LayerId)
                ?? layers.FirstOrDefault(l => LightCue.Normal(l.Name) == LightCue.Normal(current.Item));
            if (layer == null) layers.Add(layer = new() { Name = current.Item });
            layer.Resolution = decision;
            if (current.Photo.Length > 0)
            {
                layer.File = current.Photo;
                layer.Description = "";
            }
        }
        else
        {
            if (current.Photo.Length > 0)
            {
                if (card == null)
                {
                    Materials.Cards.Add(card = new() { Category = "prop", Name = current.Item });
                    decision = decision with { CardId = card.Id };
                }
                card.Files = [..card.Files, current.Photo];
                card.Description = "";
            }
            PropDetails ??= [];
            PropDetails.RemoveAll(x => x.CardId == current.CardId && LightCue.Normal(x.Item) == LightCue.Normal(current.Item));
            PropDetails.Add(decision);
        }
        Change(batch.Step);
        if (batch.Step == 10) InputSnapshot = null;
        DetailCheck = batch with { Key = "", Questions = batch.Questions[1..] };
        Record("detail.accepted", JsonSerializer.Serialize(new { decision, current.Photo, current.Kind }));
    }
}
