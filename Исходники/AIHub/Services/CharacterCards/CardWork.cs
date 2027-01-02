using System.IO;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services.CharacterCards;

internal enum CardAction { Import, Create, Discuss, Dress }
internal enum CardStyleSource { None, SelectedLook, Sample }

internal sealed record CardDressReferences(string BaseCard, string? Style, CardStyleSource Source)
{
    internal string[] Images => Style is null ? [BaseCard] : [BaseCard, Style];

    internal bool IsDuplicate(string result, CancellationToken token) =>
        CardEngine.SameCardPixels(BaseCard, result, token) ||
        (Source == CardStyleSource.SelectedLook && CardEngine.SameCardPixels(Style!, result, token));
}

internal sealed record CardSource(string Path, bool Photo, int Age = 0, bool Beige = false, CardInspection? Check = null)
{
    public CardGender Gender { get; init; }
    internal bool IsCurrent(CardProject project) =>
        Age == project.Age && Gender == project.Gender && Beige == project.Beige && Check is not null;
}

internal sealed record CardWork(CardAction Action, string Root, string ProjectId, string Name, int Age,
    bool Beige, CardSource?[] Sources, int Slot = 0, string? LookId = null, string? Sample = null, string Text = "")
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public CardGender Gender { get; init; }
    public int Seed { get; init; } = Random.Shared.Next(1, int.MaxValue - 8);
    internal bool Wardrobe => Action is CardAction.Discuss or CardAction.Dress;

    internal static bool NeedsAdvisor(CardAction action) => action != CardAction.Dress;

    internal string DirectoryFor(string step)
    {
        if (string.IsNullOrEmpty(step) || !step.All(char.IsAsciiLetterOrDigit) || !Guid.TryParseExact(Id, "N", out _)) throw new InvalidDataException("Cards.ArchiveInvalid");
        var path = Path.Combine(ManagedWorkStorage.Current.Job("CharacterCards", Id, temporary: true), step);
        SafeUpdatePath.RejectLinks(path);
        Directory.CreateDirectory(path);
        return path;
    }

    internal CardProject Project(CardStore store)
    {
        if (Age is < 1 or > 999 || Sources is not { Length: 3 } || Slot is < 0 or > 2 || !Enum.IsDefined(Action) || !Enum.IsDefined(Gender)
            || !Guid.TryParseExact(ProjectId, "N", out _) || !Guid.TryParseExact(Id, "N", out _))
            throw new InvalidDataException("Cards.ArchiveInvalid");
        if (!Wardrobe) return new() { Id = ProjectId, Name = Name, Age = Age, Gender = Gender, Beige = Age < 18 || Beige };
        var project = store.Load(ProjectId);
        if (project.Age != Age || project.Gender != Gender || LookId is null || !project.HasLook(LookId))
            throw new InvalidDataException("Cards.ArchiveChanged");
        return project;
    }

    internal string Reference(CardStore store) => WriteReference(store, LookId!, "card.png");

    internal CardDressReferences DressReferences(CardStore store, CardProject project)
    {
        if (Action != CardAction.Dress || project.Id != ProjectId || project.SelectedId != LookId)
            throw new InvalidOperationException("Cards.ArchiveChanged");
        var first = project.Looks[0].Id;
        var basis = WriteReference(store, first, "base.png");
        if (!string.IsNullOrWhiteSpace(Sample)) return new(basis, Sample, CardStyleSource.Sample);
        // A look on a 3D branch is only a preview unless explicitly attached as a sample.
        if (LookId == first || project.ShapeOrigin is not null) return new(basis, null, CardStyleSource.None);
        return new(basis, Reference(store), CardStyleSource.SelectedLook);
    }

    private string WriteReference(CardStore store, string lookId, string filename)
    {
        var card = store.Read(ProjectId, lookId);
        var path = Path.Combine(DirectoryFor("reference"), filename);
        SafeUpdatePath.RejectLinks(path);
        if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(card))
        {
            var temp = path + "." + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(temp, card);
            File.Move(temp, path, true);
        }
        return path;
    }
}

internal sealed class CardCheckpoint
{
    public string? WorkId { get; set; }
    public CardSource?[] Inspected { get; set; } = new CardSource?[3];
    public string?[] Rendered { get; set; } = new string?[3];
    public string?[] Approved { get; set; } = new string?[3];
    public StudioContextMeter? Meter { get; set; }
    public string? Reply { get; set; }
    public string? DressPrompt { get; set; }
    internal const int MaxAttempts = 3;
    public int[] Retries { get; set; } = new int[3];
    public bool TurnRetried { get; set; } // A single profile retry in checkpoints through 0.11.35.

    internal int RetryCount(int index) => index == 1 && TurnRetried ? Math.Max(1, Retries[index]) : Retries[index];

    internal (string Step, int Seed) ViewDraw(int index, int seed)
    {
        var retry = RetryCount(index);
        if (index == 1 && TurnRetried && retry == 1) return ("view1retry", seed + 3);
        if (retry == 0) return ("view" + index, seed + index);
        // Keep all nine draws distinct, including resumed jobs with old seeds near Int32.MaxValue.
        var next = 1 + (int)(((long)seed - 1 + retry * 3 + index) % (int.MaxValue - 1));
        return ($"view{index}retry{retry}", next);
    }
}

// The only state outside a project is its location. Neither exported PNGs nor their names are used to reopen a look.
internal static class CardLocations
{
    private static string DirectoryPath => Path.Combine(AppDataPaths.BaseDirectory, "CharacterCardLibrary");

    internal static string DefaultRoot()
    {
        try
        {
            var path = Path.Combine(DirectoryPath, "folder.txt");
            if (File.Exists(path) && File.ReadAllText(path) is { } saved && Path.IsPathFullyQualified(saved)) return saved;
            return ManagedWorkStorage.Current.Results("CharacterCards");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "LOPATA", "CharacterCards");
        }
    }

    internal static string Locate(string id, string fallback)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("Cards.ArchiveInvalid");
        var path = Path.Combine(DirectoryPath, id + ".path");
        return File.Exists(path) ? File.ReadAllText(path) : fallback;
    }

    internal static void Remember(string root, string? projectId = null)
    {
        if (projectId is not null && !Guid.TryParseExact(projectId, "N", out _)) throw new InvalidDataException("Cards.ArchiveInvalid");
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath, projectId is null ? "folder.txt" : projectId + ".path");
        SafeUpdatePath.RejectLinks(path);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, Path.GetFullPath(root));
        File.Move(temp, path, true);
    }
}
