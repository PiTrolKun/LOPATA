using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Services.CharacterCards;
using Lopata.Updates;
using CheckBox = System.Windows.Controls.CheckBox;
using Image = System.Windows.Controls.Image;
using MessageBox = System.Windows.MessageBox;

namespace AIHub.Services.Character3D;

// Books and game projects accept image files. No automatic import into a reader or a running game.
internal static class ShapeIllustrations
{
    internal static SceneResult[] Candidates(CharacterProject project, SceneResult selected)
    {
        if (!project.Results.Contains(selected)) throw new InvalidDataException("asset");
        return project.Results.Where(r => r.Branch == selected.Branch && r.Revision == selected.Revision &&
            r.Asset.EndsWith(".png", StringComparison.Ordinal)).Prepend(selected).DistinctBy(r => r.Asset).ToArray();
    }

    internal static async Task<bool> ExportAsync(Window owner, Func<string, string> l, SceneArchive store,
        CharacterProject project, SceneResult selected, byte[] png, CardShapeOrigin origin)
    {
        var title = l("Character3D.Illustrations");
        var dialog = ShapeCardDialogs.Dialog(owner, title, "Illustrations");
        var content = new StackPanel();
        content.Children.Add(MusicWishUi.Text(l("Character3D.Package"), true));
        content.Children.Add(MusicWishUi.Text(string.Format(l("Character3D.Link"), origin.ProjectId, origin.VersionId)));
        var candidates = Candidates(project, selected);
        var chosen = new HashSet<string> { selected.Asset };
        var preview = new Image { Source = CardImages.Preview(png, 600), MaxHeight = 265 };
        content.Children.Add(preview);
        var list = new StackPanel();
        for (var i = 0; i < candidates.Length; i++)
        {
            var item = candidates[i];
            var label = $"{i + 1}  ·  {item.Created.ToLocalTime():g}  ·  {item.Asset[..8]}.png";
            var include = new CheckBox { Content = label, IsChecked = i == 0, IsEnabled = i != 0, Margin = new(6) };
            AutomationProperties.SetAutomationId(include, "Character3D.Include." + i);
            include.Checked += (_, _) => chosen.Add(item.Asset);
            include.Unchecked += (_, _) => chosen.Remove(item.Asset);
            var row = new DockPanel();
            var view = MusicWishUi.Button("⌕", "Character3D.Preview." + i, () =>
            {
                try { preview.Source = CardImages.Preview(item == selected ? png : Read(store, item), 600); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
                {
                    include.IsChecked = false;
                    include.IsEnabled = false;
                    MessageBox.Show(dialog, l("Cards.ImageInvalid"), title, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            });
            AutomationProperties.SetName(view, label);
            DockPanel.SetDock(view, Dock.Right);
            row.Children.Add(view);
            row.Children.Add(include);
            list.Children.Add(row);
        }
        content.Children.Add(new ScrollViewer { Content = list, MaxHeight = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        ShapeCardDialogs.Mount(dialog, content, l, l("ProfessionalImage.Export"), () => dialog.DialogResult = true);
        if (dialog.ShowDialog() != true) return false;
        var folder = new Microsoft.Win32.OpenFolderDialog { Title = title };
        if (folder.ShowDialog(owner) != true) return false;
        var token = ApplicationBackgroundOperations.ExitToken;
        var destination = await Task.Run(() => WritePackage(folder.FolderName, store, project, selected, chosen, token), token);
        MessageBox.Show(owner, destination, title, MessageBoxButton.OK, MessageBoxImage.Information);
        return true;
    }

    private static byte[] Read(SceneArchive store, SceneResult item)
    {
        var path = store.PathFor(item.Asset);
        SafeUpdatePath.RejectLinks(path);
        using var stream = File.OpenRead(path);
        if (stream.Length is < 32 or > (64 << 20)) throw new InvalidDataException("size");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (!bytes.AsSpan().StartsWith(new byte[] { 137,80,78,71,13,10,26,10 }) ||
            Convert.ToHexStringLower(SHA256.HashData(bytes)) + ".png" != item.Asset)
            throw new InvalidDataException("asset");
        return bytes;
    }

    internal static string WritePackage(string folder, SceneArchive store, CharacterProject project,
        SceneResult selected, IReadOnlySet<string> chosen, CancellationToken token)
    {
        var items = Candidates(project, selected).Where(r => chosen.Contains(r.Asset)).ToArray();
        if (items.Length != chosen.Count || !chosen.Contains(selected.Asset) ||
            !Guid.TryParseExact(selected.Revision, "N", out _) || !Guid.TryParseExact(project.Id, "N", out _))
            throw new InvalidDataException("asset");
        var destination = Path.Combine(folder, $"LOPATA-3D-{project.Id[..6]}-{selected.Revision[..6]}-{CharacterProject.Key()[..8]}");
        var staging = destination + ".part";
        SafeUpdatePath.RejectLinks(staging);
        if (Directory.Exists(staging)) throw new IOException("Cards.CannotOpen");
        Directory.CreateDirectory(staging);
        var written = new List<string>();
        try
        {
            var files = new List<object>();
            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                var bytes = Read(store, item);
                var file = $"{files.Count + 1:000}-{item.Asset[..8]}.png";
                Write(file, bytes);
                files.Add(new { file, item.Role, item.Created, job = item.Snapshot?.Job, sha256 = item.Asset[..64],
                    width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16)),
                    height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20)) });
            }
            // Only include stable actor IDs and camera values. Private file paths and generation prompts stay in the scene.
            var scene = project.Revisions[selected.Revision].Scene;
            var view = scene.GetProperty("camera");
            var camera = new { position = view.GetProperty("position"), target = view.GetProperty("target"),
                projection = view.GetProperty("projection"), orthoHeight = view.GetProperty("orthoHeight") };
            var actors = scene.GetProperty("objects").EnumerateArray().Where(o =>
                o.GetProperty("kind").GetString() is "female" or "male" or "cat" &&
                (!o.TryGetProperty("visible", out var visible) || visible.ValueKind != JsonValueKind.False))
                .Select(o => o.GetProperty("id").GetString()).ToArray();
            var manifest = new { schema = 1, project = project.Id, selected.Branch, selected.Revision, camera, actors, files };
            Write("source-3d.json", JsonSerializer.SerializeToUtf8Bytes(manifest, SceneArchive.Json));
            token.ThrowIfCancellationRequested();
            Directory.Move(staging, destination);
            return destination;
        }
        catch
        {
            foreach (var path in written) File.Delete(path);
            Directory.Delete(staging);
            throw;
        }

        void Write(string file, byte[] bytes)
        {
            var path = Path.Combine(staging, file);
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            written.Add(path);
            stream.Write(bytes);
        }
    }
}
