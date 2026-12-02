using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.VisualScenario;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private const string RefinementDirectory = "scene-refinement";
    private const string RefinementDocumentFile = "professional-image.json";

    internal ProfessionalImageProject OpenSceneRefinement(ThrowingGameProject project, string basisPath)
    {
        using var basis = OpenRefinementBasis(basisPath);
        var basisHash = RefinementBasisHash(basis);
        var root = GetRefinementRoot(project, basisHash);

        // Opening an existing scene must not race the first import, including after an interrupted create.
        using var mutex = new Mutex(false, $@"Local\LOPATA-ThrowingGameScene-{project.Id}-{basisHash}");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(10)))
                throw new IOException("ProfessionalImages.ProjectChanged");
        }
        catch (AbandonedMutexException) { /* Windows transferred ownership. */ }

        try
        {
            var editorStore = new ProfessionalImageStore(root);
            var editor = OpenStoredRefinement(root, editorStore);
            if (editor?.CurrentVersion is not null) return editor;
            var raster = ReadRefinementRaster(basis.Name);
            editor ??= editorStore.Create(project.Title, VisualComponents.Turbo);
            editorStore.Import(editor, raster);
            return editor;
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    internal ProfessionalImageProject? FindSceneRefinement(ThrowingGameProject project, string basisPath)
    {
        using var basis = OpenRefinementBasis(basisPath);
        var root = GetRefinementRoot(project, RefinementBasisHash(basis));
        var editor = OpenStoredRefinement(root, new ProfessionalImageStore(root));
        return editor?.CurrentVersion is not null ? editor : null;
    }

    internal bool IsSceneRefinementFolder(string editorFolder) => TryGetRefinementLocation(editorFolder) is not null;

    internal ThrowingGameProject? FindSceneRefinementOwner(string editorFolder)
    {
        if (TryGetRefinementLocation(editorFolder) is not { } location) return null;
        try
        {
            var editor = OpenStoredRefinement(location.Root, new ProfessionalImageStore(location.Root));
            if (editor?.CurrentVersion is null || !SameRefinementPath(editor.RootFolder, editorFolder)) return null;
            return Load(location.ProjectId);
        }
        catch (Exception error) when (IsUnreadableProject(error))
        {
            TraceUnreadableProject(location.ProjectId, error);
            return null;
        }
    }

    private (string ProjectId, string Root)? TryGetRefinementLocation(string editorFolder)
    {
        try
        {
            if (!Path.IsPathFullyQualified(editorFolder)) return null;
            var editor = new DirectoryInfo(Path.GetFullPath(editorFolder));
            if (!IsProjectId(editor.Name) || editor.Parent is not { } hash ||
                !IsRefinementBasisHash(hash.Name) || hash.Parent is not { Name: RefinementDirectory, Parent: { } project } ||
                !IsProjectId(project.Name)) return null;

            var work = storage ?? ManagedWorkStorage.Current;
            var projectFolder = work.ManagedFolder(Family, project.Name) ?? work.LegacyJob(Family, project.Name);
            return SameRefinementPath(projectFolder, project.FullName) ? (project.Name, hash.FullName) : null;
        }
        catch (Exception error) when (IsUnreadableProject(error))
        {
            return null;
        }
    }

    private string GetRefinementRoot(ThrowingGameProject project, string basisHash)
    {
        var manifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, project.Id);
        var root = Path.Combine(Path.GetDirectoryName(manifest)!, RefinementDirectory, basisHash);
        SafeUpdatePath.RejectLinks(root);
        return root;
    }

    private static ProfessionalImageProject? OpenStoredRefinement(string root, ProfessionalImageStore store)
    {
        SafeUpdatePath.RejectLinks(root);
        if (!Directory.Exists(root)) return null;

        ProfessionalImageProject? project = null;
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            var id = Path.GetFileName(folder);
            if (!IsProjectId(id)) continue;
            var manifest = Path.Combine(folder, RefinementDocumentFile);
            SafeUpdatePath.RejectLinks(manifest);
            if (!File.Exists(manifest)) continue;
            var opened = store.Open(folder, makeCurrent: false);
            if (opened.Id != id || project is not null)
                throw new InvalidDataException("ProfessionalImages.InvalidProject");
            project = opened;
        }
        return project;
    }

    private static FileStream OpenRefinementBasis(string path)
    {
        SafeUpdatePath.RejectLinks(path);
        // Keep the same source available for the initial import after hashing it.
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private static string RefinementBasisHash(FileStream stream)
    {
        if (stream.Length is <= 0 or > LayerSource.MaxInputBytes)
            throw new InvalidDataException("ImageLayers.InvalidImage");
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static LayerSource ReadRefinementRaster(string path)
    {
        var bitmap = ThrowingGamePerspectiveRaster.ReadImage(path);
        var raster = bitmap.Format == PixelFormats.Bgra32 ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var stride = checked(raster.PixelWidth * 4);
        var pixels = new byte[checked(stride * raster.PixelHeight)];
        raster.CopyPixels(pixels, stride, 0);
        return new LayerSource(Path.GetFileName(path), [], raster.PixelWidth, raster.PixelHeight, pixels);
    }

    private static bool IsRefinementBasisHash(string value) => value.Length == 64 &&
        value.All(character => character is (>= 'a' and <= 'f') or (>= '0' and <= '9'));

    private static bool SameRefinementPath(string left, string right) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);
}
