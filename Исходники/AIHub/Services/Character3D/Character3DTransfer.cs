using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using AIHub.Controls.Characters;
using AIHub.Services.CharacterCards;
using AIHub.Services.Characters;
using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.Shorts;
using AIHub.Services.VoiceNotifications;
using Lopata.Updates;
using MessageBox = System.Windows.MessageBox;

namespace AIHub.Services.Character3D;

internal sealed record Character3DReference(string Name, string SourceId, byte[] Png);
internal sealed record ShapeDestination(string Title, string[] Inputs, int Limit, string? Issue = null,
    string? ProjectId = null, long Revision = 0)
{
    internal int Index => Inputs.Length + 1;
    internal bool Fits => Issue is null && Index <= Limit;
    internal bool SameTarget(ShapeDestination plan) =>
        Fits && plan.Fits && ProjectId == plan.ProjectId && Revision == plan.Revision && Title == plan.Title &&
        Limit == plan.Limit && Inputs.SequenceEqual(plan.Inputs);
}

// Only the desktop host can resolve local paths. The canvas receives a copy with an opaque origin.
internal static class Character3DTransfer
{
    private static MainWindow Host(Window owner) =>
        owner.Owner as MainWindow ?? throw new InvalidOperationException("Cards.CannotOpen");

    internal static IReadOnlyList<Character3DReference> PickCharacter(Window owner)
    {
        var host = Host(owner);
        var selection = CharacterPickerWindow.Pick(owner, host.Character3DText, _ => []);
        if (selection is null) return [];
        return CopySelection(selection, CharacterLibrary.Default);
    }

    internal static IReadOnlyList<Character3DReference> CopySelection(CharacterSelection selection, CharacterLibrary library)
    {
        if (selection.Images.Length > 16) throw new InvalidDataException("Cards.ImageInvalid");
        var result = new List<Character3DReference>();
        var remaining = LayerSource.MaxInputBytes;
        foreach (var image in selection.Images)
        {
            if (image != selection.Card.Main && !selection.Card.Additional.Contains(image))
                throw new InvalidDataException("Characters.InvalidCard");
            using var stream = File.OpenRead(library.ImagePath(image));
            if (stream.Length is <= 0 or > (64 << 20) || stream.Length > remaining) throw new InvalidDataException("Cards.ImageInvalid");
            var png = new byte[(int)stream.Length];
            stream.ReadExactly(png);
            remaining -= png.Length;
            if (!image.Hash.Equals(Convert.ToHexStringLower(SHA256.HashData(png)), StringComparison.Ordinal))
                throw new InvalidDataException("Characters.InvalidCard");
            result.Add(new(selection.Card.Performer.Name, $"library:{selection.Card.Id}:{image.Id}", png));
        }
        return result;
    }

    internal static IReadOnlyList<Character3DReference> PickCard(Window owner)
    {
        var host = Host(owner);
        return ShapeCardDialogs.Pick(owner, host.Character3DText) is { } sheet ? [sheet] : [];
    }

    internal static Character3DReference CopyLook(CardStore store, string projectId, string lookId)
    {
        var project = store.Load(projectId);
        var source = store.Read(project.Id, lookId);
        return new(project.Name, $"card:{project.Id}:{lookId}", source);
    }

    // The actor and the source are separate. Coordinates always refer to the unmodified image,
    // including for reflected views. Never accept arbitrary URLs or encoded brush data.
    internal static void ValidateReferences(JsonElement refs)
    {
        static void Check(bool value)
        {
            if (!value) throw new InvalidDataException("reference");
        }
        static void Point(JsonElement p)
        {
            Check(p.GetProperty("x").GetDouble() is >= 0 and <= 1.0001 &&
                  p.GetProperty("y").GetDouble() is >= 0 and <= 1.0001);
        }
        static void Frame(JsonElement r)
        {
            Point(r);
            var width = r.GetProperty("w").GetDouble();
            var height = r.GetProperty("h").GetDouble();
            Check(width >= .005 && height >= .005 &&
                r.GetProperty("x").GetDouble() + width <= 1.0001 &&
                r.GetProperty("y").GetDouble() + height <= 1.0001);
        }
        Check(refs.GetArrayLength() <= 64);
        var hasPortrait = false;
        foreach (var r in refs.EnumerateArray())
        {
            var asset = r.GetProperty("asset").GetString();
            Check(asset != null && SceneArchive.ValidAsset(asset) && Path.GetExtension(asset) is ".png" or ".jpg" or ".webp");
            Check(r.GetProperty("name").GetString() is { Length: > 0 } &&
                r.GetProperty("source").GetString() is { Length: > 0 and <= 256 });
            if (r.TryGetProperty("role", out var role))
                Check(role.GetString() is "body" or "face" or "clothes" or "hair" or "pose" or "color" or "other");
            if (r.TryGetProperty("portrait", out var portrait))
            {
                Check(!hasPortrait);
                Frame(portrait);
                hasPortrait = true;
            }
            if (r.TryGetProperty("brush", out var brush))
            {
                Check(brush.GetArrayLength() <= 2500);
                foreach (var p in brush.EnumerateArray())
                {
                    Point(p);
                    Check(p.GetProperty("size").GetDouble() is >= .002 and <= .05 &&
                        p.GetProperty("value").GetInt32() is >= 0 and <= 3 &&
                        p.GetProperty("stroke").GetInt32() is > 0 and <= 2500);
                }
            }
            if (!r.TryGetProperty("views", out var views)) continue;
            Check(views.GetArrayLength() is >= 1 and <= 12);
            foreach (var frame in views.EnumerateArray())
            {
                Frame(frame);
                Check(frame.GetProperty("side").GetString() is "front" or "left" or "right" or "back" or "angle" or "unknown");
                Check(frame.GetProperty("subject").GetInt32() is >= 1 and <= 32);
                if (!frame.TryGetProperty("points", out var points)) continue;
                var count = 0;
                foreach (var point in points.EnumerateObject())
                {
                    Check(++count <= 64);
                    Point(point.Value);
                }
            }
        }
    }

    internal static SceneResult WardrobeSelection(CharacterProject project, string asset, string revision, string branch)
    {
        if (branch != project.Branch || revision != project.Tip.Id)
            throw new InvalidOperationException("stale");
        return project.Results.SingleOrDefault(r => r.Asset == asset && r.Role == "drawing" &&
            r.Revision == revision && r.Branch == branch) ?? throw new InvalidDataException("Cards.ImageInvalid");
    }

    internal static string CopyOutfitSample(Character3DReference sample)
    {
        // Never allow a card's title or source ID to become a path.
        var folder = ManagedWorkStorage.Current.Job("CharacterCards", Guid.NewGuid().ToString("N"), temporary: true);
        var path = Path.Combine(folder, "outfit.png");
        SafeUpdatePath.RejectLinks(path);
        Directory.CreateDirectory(folder);
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.Write(sample.Png);
        IdeogramReferences.Validate([path]);
        return path;
    }

    internal static string? OpenWardrobe(Window owner, string pngPath, string name, string projectId, string versionId)
    {
        var host = Host(owner);
        string L(string key) => host.Character3DText(key);
        var store = new CardStore(CardLocations.DefaultRoot());
        var (sheet, link) = Prepare(pngPath, projectId, versionId, expectedAsset: Path.GetFileName(pngPath));
        var match = Existing(store, link);
        var chosen = ShapeCardDialogs.Confirm(owner, L, name, sheet, link, match, store.Root);
        if (chosen is null) return null;
        if (match is null)
        {
            Save(store, chosen, sheet, L("Cards.Base"));
            VoiceNotificationEvents.Publish(L("Character3D.Saved"), "character_3d", VoiceNotificationContext.Project(chosen.Id));
        }
        CardLocations.Remember(store.Root, chosen.Id);
        if (host.TryShowShapeWardrobe(chosen.Id))
        {
            owner.WindowState = WindowState.Minimized;
            host.Activate();
        }
        else
            MessageBox.Show(owner, L("Character3D.WardrobeBusy"), L("Cards.Wardrobe"), MessageBoxButton.OK, MessageBoxImage.Information);
        return chosen.Id;
    }

    internal static async Task<bool> OpenReferenceAsync(Window owner, SceneArchive store, CharacterProject project,
        SceneResult source, string target)
    {
        var host = Host(owner);
        string L(string key) => host.Character3DText(key);
        var (name, projectId, versionId) = (project.Name, project.Id, source.Revision);
        var still = target is "editor" or "simple" or "assets";
        if ((!still && target is not ("professional" or "shorts" or "song_clip" or "lightpro" or "illustrations")) ||
            !Guid.TryParseExact(projectId, "N", out _) || !Guid.TryParseExact(versionId, "N", out _) ||
            !project.Results.Contains(source)) throw new InvalidDataException("Cards.ArchiveInvalid");
        var pngPath = store.PathFor(source.Asset);
        SafeUpdatePath.RejectLinks(pngPath);
        // Keep the approved file read-only through preview, confirmation and the actual import.
        await using var stream = File.OpenRead(pngPath);
        if (stream.Length is < 32 or > (64 << 20)) throw new InvalidDataException("Cards.ImageInvalid");
        var png = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(png, ApplicationBackgroundOperations.ExitToken);
        if (!png.AsSpan(0, 8).SequenceEqual(new byte[] { 137,80,78,71,13,10,26,10 }))
            throw new InvalidDataException("Cards.ImageInvalid");
        var origin = new CardShapeOrigin(projectId, versionId, Convert.ToHexString(SHA256.HashData(png)));
        if (source.Asset != origin.ImageSha256.ToLowerInvariant() + ".png")
            throw new InvalidDataException("Cards.ImageInvalid");
        if (target == "illustrations")
            return await ShapeIllustrations.ExportAsync(owner, L, store, project, source, png, origin);
        var title = "3D · " + (name.Length > 90 ? name[..90] : name);
        var plan = still ? host.PlanStill(target, title) : host.ShapeDestination(target, title);
        if (!ShapeCardDialogs.AcceptReference(owner, L, png, origin, target, plan)) return false;
        var accepted = still
            ? await host.OpenStillAsync(target, title, pngPath, png, origin, plan)
            : host.ShowShapeReference(target, title, pngPath, png, origin, plan);
        if (!accepted)
        {
            MessageBox.Show(owner, L("Character3D.Busy"), L("Character3D.Transfer"), MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        owner.WindowState = WindowState.Minimized;
        host.Activate();
        return true;
    }

    internal static void AddStaging(ProfessionalImageStore store, ProfessionalImageProject project, string path,
        string label, CardShapeOrigin origin)
    {
        if (!origin.IsValid || project.References.Any(r => r.Role == "staging"))
            throw new InvalidDataException("Character3D.ExistingPose");
        using var stream = File.OpenRead(path);
        if (Convert.ToHexString(SHA256.HashData(stream)) != origin.ImageSha256)
            throw new InvalidDataException("Cards.ImageInvalid");
        store.AddReference(project, path, "staging", name: $"{label} · {origin.ProjectId} / {origin.VersionId}");
    }

    internal static ShortsProject NewShort(ShortsProjects projects, byte[] bytes, string name, CardShapeOrigin origin, string role)
    {
        if (!origin.IsValid || Convert.ToHexString(SHA256.HashData(bytes)) != origin.ImageSha256)
            throw new InvalidDataException("Cards.ImageInvalid");
        var project = projects.Rename(projects.New(), name);
        var folder = projects.CharacterAttachments(project.Id, null);
        var path = Path.Combine(folder, $"3d-{origin.ProjectId}-{origin.VersionId}.png");
        SafeUpdatePath.RejectLinks(path);
        Directory.CreateDirectory(folder);
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) file.Write(bytes);
        var draft = project.Workspace with
        {
            Timing = ShortsTiming.Automatic, References = [new ShortsReference(path, role)]
        };
        return projects.SaveWorkspace(project, draft, manual: true);
    }

    internal static (byte[] Sheet, CardShapeOrigin Origin) Prepare(string approvedPng, string projectId, string versionId,
        string? expectedAsset = null)
    {
        if (!Guid.TryParseExact(projectId, "N", out _) || !Guid.TryParseExact(versionId, "N", out _))
            throw new InvalidDataException("Cards.ArchiveInvalid");
        SafeUpdatePath.RejectLinks(approvedPng);
        using var stream = File.OpenRead(approvedPng);
        if (stream.Length is <= 0 or > LayerSource.MaxInputBytes) throw new InvalidDataException("Cards.ImageInvalid");
        var input = new byte[(int)stream.Length];
        stream.ReadExactly(input);
        if (expectedAsset is not null && Convert.ToHexStringLower(SHA256.HashData(input)) + ".png" != expectedAsset)
            throw new InvalidDataException("Cards.ImageInvalid");
        OutputProvenance? original = null;
        if (PngTextMetadata.Read(approvedPng).TryGetValue("LOPATA", out var json))
        {
            try
            {
                if (JsonSerializer.Deserialize<OutputProvenance>(json) is { Program: "LOPATA", Models: not null } facts
                    && facts.Models.All(item => item is not null))
                    original = facts;
            }
            catch (JsonException) { /* Older sheets may have no structured model history. */ }
        }
        var sheet = CardImages.ShapeSheet(input, original);
        return (sheet, new(projectId, versionId, PixelHash(sheet)));
    }

    private static string PixelHash(byte[] sheet) =>
        Convert.ToHexString(SHA256.HashData(LayerSource.Load("card", sheet).Pixels));

    internal static CardProject? Existing(CardStore store, CardShapeOrigin link)
    {
        foreach (var project in store.List().Where(item => item.ShapeOrigin == link))
        {
            var basis = store.Read(project.Id, project.Looks[0].Id);
            if (PixelHash(basis) == link.ImageSha256) return project;
        }
        return null;
    }

    internal static void Save(CardStore store, CardProject project, byte[] sheet, string title)
    {
        if (project.ShapeOrigin is not { IsValid: true } link || project.Revision != 0 || project.Looks.Count != 0 ||
            PixelHash(sheet) != link.ImageSha256) throw new InvalidDataException("Cards.ArchiveInvalid");
        store.Add(project, new(Guid.NewGuid().ToString("N"), title, DateTimeOffset.UtcNow), sheet);
    }
}
