using AIHub.Services;
using MusicLora = AIHub.Services.MusicLora;

namespace AIHub.Models;

public enum MusicHistoryMode { Text, Settings, Off }
public enum MusicProjectOutcome { Pending, Running, Paused, Completed, Cancelled, Failed, Interrupted }

public sealed record MusicProjectSnapshot
{
    public string Lyrics { get; init; } = "";
    public MusicRhymeStep[] RhymeSteps { get; init; } = [];
    public string Model { get; init; } = MusicExpertCatalog.Model;
    public string Variation { get; init; } = MusicComponentCatalog.ModelId;
    public string ModelRevision { get; init; } = MusicComponentCatalog.Revision;
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Comment { get; init; } = "";
    public int Variants { get; init; } = 1;
    public int? DurationSeconds { get; init; }
    public string OutputFolder { get; init; } = "";
    public MusicExpertSettings Expert { get; init; } = new();
    public Dictionary<string, MusicExpertSettings> ModelSettings { get; init; } = new();
    public MusicOutputSettings Output { get; init; } = new();
    public bool SeparateTracks { get; init; }
    public MusicAudioTask AudioTask { get; init; } = new();
    public MusicMelody Melody { get; init; } = new();
    public MusicScoreWorkspace Scores { get; init; } = new();
    public AIHub.Services.MusicAceIdeas.MusicAceIdeaWorkspace AceIdeas {get;init;}=new();
    public MusicWishSnapshot Wishes { get; init; } = MusicWishSnapshot.Capture(new());
    public MusicLora.MusicLoraSelection Loras { get; init; } = new();
    public MusicProjectSnapshot Snapshot() => this with { Expert = Expert.Snapshot(), Wishes = Wishes.Snapshot(),
        ModelSettings = ModelSettings.ToDictionary(p => p.Key, p => p.Value.Snapshot()), Loras = Loras.Snapshot(), AudioTask = AudioTask.Snapshot(), Melody = Melody.Snapshot(), Scores=Scores.Snapshot(),AceIdeas=AceIdeas.Snapshot(), RhymeSteps = RhymeSteps.Select(s => s.Snapshot()).ToArray() };
    public void Validate()
    {
        if (Lyrics is null || Title is null || Artist is null || Comment is null || string.IsNullOrWhiteSpace(Model)
            || string.IsNullOrWhiteSpace(Variation) || string.IsNullOrWhiteSpace(ModelRevision)
            || OutputFolder is null || Variants is < 1 or > 8 || DurationSeconds is { } seconds && !AcceptsStoredDuration(Variation, seconds)
            || Expert is null || Output is null || Loras is null || Wishes is null || Wishes.Selections is null || Wishes.Performers is null)
            throw new System.IO.InvalidDataException("Invalid music project snapshot.");
        Expert.Validate(); Output.Validate(); Loras.Validate();
        if (AudioTask is null) throw new System.IO.InvalidDataException("Music.Transform.InvalidInput");
        AudioTask.Validate();
        if (Melody is null) throw new System.IO.InvalidDataException("Music.Midi.Invalid");
        Melody.Validate();
        if(Scores is null)throw new System.IO.InvalidDataException("Music.Score.Invalid");Scores.Validate();
        if(AceIdeas is null)throw new System.IO.InvalidDataException("Music.AceIdeas.Invalid");AceIdeas.Validate();
        if (RhymeSteps is null || RhymeSteps.Length > 500) throw new System.IO.InvalidDataException("Music.Rhyme.InvalidInput");
        foreach (var step in RhymeSteps) step.Validate();
        if (Expert.Variation != Variation || ModelSettings is null || ModelSettings.Count > 100)
            throw new System.IO.InvalidDataException("Invalid project model settings.");
        foreach (var pair in ModelSettings) {
            if (pair.Value is null || pair.Key != pair.Value.Variation) throw new System.IO.InvalidDataException("Invalid project settings bank.");
            pair.Value.Validate();
        }
        if (Wishes.Selections.Any(p => p.Value is null || p.Value.Any(v => v is null))
            || Wishes.Performers.Any(p => p is null || p.Name is null || p.Id is null || p.Timbres is null || p.Delivery is null))
            throw new System.IO.InvalidDataException("Invalid music project wishes.");
    }
    // Older drafts could store up to six minutes for any variation. Projects also remain readable
    // when the installed Studio set has a smaller limit than the one used to create the project.
    private static bool AcceptsStoredDuration(string variation, int seconds) =>
        seconds > 0 && (seconds <= MusicDurationPolicy.LegacySeconds || MusicModelVariants.Supported(variation)
            && seconds <= MusicDurationPolicy.MaximumManualSeconds(variation, MusicStudioRuntime.Current.Revision));

    public static MusicProjectSnapshot FromJob(MusicGenerationJob job) => new() {
        Model = MusicModelVariants.Family(job.Variation),
        Lyrics = job.Lyrics, Title = job.EditorTitle, Artist = job.Artist, Comment = job.Comment, ModelRevision = job.ModelRevision, Variation = job.Variation,
        Variants = job.Variants.Length, DurationSeconds = job.DurationAutomatic ? null : job.DurationSeconds, OutputFolder = job.OutputFolder,
        Expert = job.Expert.Snapshot(), Output = job.Output ?? new() { Format = MusicAudioFormat.Wav }, SeparateTracks = job.SeparateTracks,
        AudioTask = job.AudioTask?.Snapshot() ?? new(),
        Melody = job.Melody?.Snapshot() ?? new(),
        Scores=job.Scores?.Snapshot()??new(),
        Wishes = job.Wishes?.Snapshot() ?? MusicWishSnapshot.Capture(new()), Loras = new() {
            ByModel = new() { [job.Variation] = job.Loras.Select(x => new MusicLora.MusicLoraChoice(x.Id, x.Strength)).ToArray() } } };
}

public sealed record MusicProjectStep(int Number, string JobId, DateTimeOffset CreatedAt, MusicProjectSnapshot Snapshot)
{
    public MusicProjectOutcome Outcome { get; init; }
    public string Message { get; init; } = "";
}

public sealed record MusicProject(string Id, long Number, DateTimeOffset CreatedAt)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExternalAgentProject { get; init; }
    public int Schema { get; init; } = 1;
    public string Name { get; init; } = "";
    public bool Manual { get; init; }
    public bool Persistent { get; init; }
    public MusicProjectSnapshot Saved { get; init; } = new();
    public MusicProjectStep[] Steps { get; init; } = [];
}
