using AIHub.Services;
using AIHub.Services.Character3D;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace AIHub;

internal sealed partial class Character3DWindow
{
    private sealed record Incoming(SceneArchive Store, CharacterProject Project, HashSet<string> Keys, string? File);
    private Incoming? _candidate;
    private string? _protectedPackage;
    private bool _switching;
    private void Install(Incoming item)
    {
        item.Store.Checkpoint(item.Project, first:true);
        _store = item.Store;
        _project = item.Project;
        _protectedPackage = item.Store.RestoredMissingFiles && item.File != null ? Path.GetFullPath(item.File) : null;
        _file = _protectedPackage == null ? item.File : null;
        _allowed.Clear();
        _allowed.UnionWith(item.Keys);
    }

    // The WebGL adapter has checked the actual meshes and constraints. A failed
    // preview, lost viewport or failed disk write must leave the active draft intact.
    internal bool FinishOpen(bool accept)
    {
        if (accept) Install(_candidate ?? throw new InvalidOperationException("stale"));
        _candidate = null;
        return true;
    }

    internal object StageOpen(SceneArchive store, CharacterProject project, string? path)
    {
        if (_candidate != null || _closed || _work != null || _starting ||
            Path.GetFullPath(store.Recovery).Equals(Path.GetFullPath(_store.Recovery),StringComparison.OrdinalIgnoreCase) ||
            File.Exists(store.Recovery) || File.Exists(store.Previous))
            throw new InvalidOperationException("stale");
        var result = project.Presentation();
        _candidate = new(store,project,SceneArchive.Resources(project),path);
        return result;
    }

    private async Task<object> CreateDraftAsync(JsonElement d)
    {
        var project = CharacterProject.Create(d.GetProperty("name").GetString()!, T("Исходная", "Original"), d.GetProperty("scene"));
        var required = SceneArchive.Resources(project);
        if (!required.IsSubsetOf(_allowed)) throw new InvalidDataException("asset");
        var next = _project == null ? _store : new SceneArchive(Path.Combine(Drafts,CharacterProject.Key()));
        if (next != _store) await CopyAssetsAsync(_store, next, required);
        Install(new(next,project,required,null));
        return project.Presentation();
    }

    private static Task CopyAssetsAsync(SceneArchive previous, SceneArchive next, IEnumerable<string> assets) =>
        Task.Run(() =>
        {
            foreach (var key in assets)
                if (next.Add(File.ReadAllBytes(previous.PathFor(key)),Path.GetExtension(key)) != key)
                    throw new InvalidDataException("asset");
        });

    private static string DraftFile(string folder)
    {
        var current = Path.Combine(folder,"scene.json");
        return File.Exists(current) ? current : Path.Combine(folder,"scene.previous.json");
    }
    private static string Drafts => Path.Combine(Home, "Drafts");
    private string? LocateOriginal(string key) => Dispatcher.Invoke(() =>
    {
        var ext = Path.GetExtension(key);
        var open = new Microsoft.Win32.OpenFileDialog
        {
            Title = T($"Не найден ресурс {key[..12]}… Выберите оригинал для сверки SHA-256",
                $"Missing resource {key[..12]}… Choose the original for SHA-256 verification"),
            Filter = $"{ext}|*{ext}"
        };
        return open.ShowDialog(this) == true ? open.FileName : null;
    });
    private sealed record DraftInfo(string Id,string Name,DateTime Time);
    private static DraftInfo DescribeDraft(string path)
    {
        string id = Path.GetFileName(path);
        string file = DraftFile(path);
        var name = id[..6];
        try
        {
            // Read only the first few fields, even if a draft has a long history.
            Span<byte> header = stackalloc byte[2048];
            using var stream = File.OpenRead(file);
            var reader = new Utf8JsonReader(header[..stream.Read(header)],false,default);
            while(reader.Read())
                if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1 &&
                    reader.ValueTextEquals("name"u8) && reader.Read() && reader.TokenType == JsonTokenType.String)
                {
                    if (reader.GetString() is { Length: >0 and <=100 } title) name = title;
                    break;
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new(id,name,File.GetLastWriteTimeUtc(file));
    }
    private static DraftInfo[] Recent() => !Directory.Exists(Drafts) ? [] :
        Directory.EnumerateDirectories(Drafts).Where(p => Guid.TryParseExact(Path.GetFileName(p),"N",out _) &&
            File.Exists(DraftFile(p))).OrderByDescending(p => File.GetLastWriteTimeUtc(DraftFile(p)))
            .Take(32).Select(DescribeDraft).ToArray();
    private async Task<object?> OpenAsync(JsonElement d)
    {
        var owner = _viewport;
        var next = new SceneArchive(Path.Combine(Drafts,CharacterProject.Key()));
        CharacterProject project;
        string? path = null;
        if (d.TryGetProperty("draft",out var draft))
        {
            var key = draft.GetString()!;
            if (!Recent().Any(draftInfo => draftInfo.Id == key)) throw new InvalidDataException("draft");
            var previous = new SceneArchive(Path.Combine(Drafts,key));
            try { project = await Task.Run(() => next.RestoreDraft(previous,false,LocateOriginal)); }
            catch (Exception ex) when ((ex is IOException or InvalidDataException) && File.Exists(previous.Previous))
            {
                var fallback = await Task.Run(() => next.RestoreDraft(previous,true,LocateOriginal));
                if (System.Windows.MessageBox.Show(this,T(
                    $"Последняя запись не прошла проверку. Восстановить предыдущую копию «{fallback.Name}» в новом черновике?",
                    $"The latest checkpoint is invalid. Restore the verified copy of “{fallback.Name}” as a new draft?"),
                    Title,System.Windows.MessageBoxButton.YesNo) != System.Windows.MessageBoxResult.Yes) return null;
                project = fallback;
            }
            catch (FutureSceneException ex)
            {
                System.Windows.MessageBox.Show(this,T($"«{ex.Title}» · Формат {ex.Schema}. Для открытия обновите ЛОПАТУ.",
                    $"“{ex.Title}” · Format {ex.Schema}. Update LOPATA to open this draft."),Title);
                return null;
            }
        }
        else
        {
            var open = new Microsoft.Win32.OpenFileDialog { Filter = "LOPATA 3D|*.lopata3d" };
            if (open.ShowDialog(this) != true) return null;
            path = open.FileName;
            try { project = await Task.Run(() => next.Open(path,LocateOriginal)); }
            catch (FutureSceneException ex)
            {
                if (System.Windows.MessageBox.Show(this,T(
                    $"«{ex.Title}» · Формат {ex.Schema}. В этой версии доступно только название. Сохранить исходный пакет отдельной копией?",
                    $"“{ex.Title}” · Format {ex.Schema}. Only the title can be displayed. Save a separate copy of the original package?"),
                    Title,System.Windows.MessageBoxButton.YesNo) == System.Windows.MessageBoxResult.Yes)
                {
                    var save = new Microsoft.Win32.SaveFileDialog { Filter = "LOPATA 3D|*.lopata3d", DefaultExt = ".lopata3d",
                        FileName = SafeName(Path.GetFileNameWithoutExtension(path)) + T(" — копия"," — copy") };
                    if (save.ShowDialog(this) == true)
                    {
                        if (Path.GetFullPath(path).Equals(Path.GetFullPath(save.FileName),StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("copy");
                        await Task.Run(() => SceneArchive.Atomic(save.FileName, output =>
                        {
                            using var original = File.OpenRead(path);
                            original.CopyTo(output);
                        }));
                    }
                }
                return null;
            }
        }
        if (_closed || owner != _viewport) return null;
        return StageOpen(next,project,path);
    }
    private static string SafeName(string name) =>
        string.Concat(name.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim(' ','.') is { Length: > 0 } text ? text : "LOPATA";
    private async Task<bool> SaveAsync(CharacterProject p, bool copy)
    {
        string? path = _file;
        if (path == null || copy)
        {
            var save = new Microsoft.Win32.SaveFileDialog { FileName = SafeName(p.Name), Filter = "LOPATA 3D|*.lopata3d", DefaultExt = ".lopata3d" };
            if (save.ShowDialog(this) != true) return false;
            path = save.FileName;
            if (_protectedPackage != null && Path.GetFullPath(path).Equals(_protectedPackage,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("copy");
        }
        await Task.Run(() => _store.Save(p, path));
        _file = path;
        return true;
    }

    private async Task<object[]> ImportAsync(string kind)
    {
        var result = new List<object>();
        if (kind is "library" or "card")
        {
            var selected = kind == "library" ? Character3DTransfer.PickCharacter(this) : Character3DTransfer.PickCard(this);
            foreach (var item in selected.Take(16))
            {
                var asset = _store.Add(item.Png, ".png");
                _allowed.Add(asset);
                result.Add(new { asset, name = item.Name, source = item.SourceId });
            }
        }
        else if (kind is "glb" or "image")
        {
            var open = new Microsoft.Win32.OpenFileDialog { Filter = kind == "glb" ? "glTF Binary|*.glb" : "PNG, JPEG|*.png;*.jpg;*.jpeg", Multiselect = kind == "image" };
            if (open.ShowDialog(this) != true) return [];
            if (open.FileNames.Length > 16)
                throw new InvalidOperationException(T("За один раз можно выбрать до 16 файлов.", "Choose up to 16 files at a time."));
            foreach (var file in open.FileNames)
            {
                if (new FileInfo(file).Length > 64 << 20) throw new InvalidDataException("size");
                var key = await Task.Run(() => _store.Add(File.ReadAllBytes(file), kind == "glb" ? ".glb" :
                    Path.GetExtension(file).Equals(".png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg"));
                _allowed.Add(key);
                result.Add(new { asset = key, name = Path.GetFileName(file), source = kind });
            }
        }
        return result.ToArray();
    }

    private static byte[] Png(JsonElement value)
    {
        const string prefix = "data:image/png;base64,";
        var data = value.GetString()!;
        if (!data.StartsWith(prefix,StringComparison.Ordinal)) throw new InvalidDataException("png");
        var bytes = Convert.FromBase64String(data[prefix.Length..]);
        if (bytes.Length < 32 || !bytes.AsSpan(0,8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}))
            throw new InvalidDataException("png");
        return bytes;
    }

    private static void WritePng(string path, byte[] bytes, CharacterProject p, string role)
    {
        var stage = path + CharacterProject.Key() + ".png";
        try
        {
            File.WriteAllBytes(stage, bytes);
            var stamp = new OutputProvenance { Scenario = "character_3d/" + role, CreatedUtc = p.Tip.Created };
            PngMetadataWriter.Write(stage, new Dictionary<string,string> {
                ["LOPATA.Provenance"] = stamp.Json(), ["XML:com.adobe.xmp"] = stamp.Xmp(),
                ["LOPATA.Scene"] = p.Id + "/" + p.Branch + "/" + p.Tip.Id });
            File.Move(stage, path, true);
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }

    private async Task<bool> ExportAsync(CharacterProject p, JsonElement d)
    {
        var revision = d.GetProperty("revision").GetString()!;
        if (d.TryGetProperty("asset", out var value))
        {
            var key = value.GetString()!;
            if (!p.Results.Any(r => r.Asset == key && r.Revision == revision)) throw new InvalidDataException("asset");
            var output = new Microsoft.Win32.SaveFileDialog
            {
                Title = T("Куда сохранить выбранный кадр?", "Where should the selected frame be saved?"),
                Filter = "PNG|*.png", DefaultExt = ".png", AddExtension = true, OverwritePrompt = true,
                FileName = SafeName(p.Name) + "-" + revision[..6] + "-" + key[..8]
            };
            if (output.ShowDialog(this) != true) return false;
            var bytes = await File.ReadAllBytesAsync(_store.PathFor(key));
            SceneArchive.Atomic(output.FileName, s => s.Write(bytes));
            return true;
        }
        if (revision != p.Tip.Id) throw new InvalidOperationException("stale");
        if (d.TryGetProperty("glb", out var glb))
        {
            var choose = new Microsoft.Win32.SaveFileDialog { Filter = "GLB|*.glb", FileName = SafeName(p.Name) + "-" + p.Tip.Id[..6] };
            if (choose.ShowDialog(this) != true) return false;
            var bytes = glb.GetBytesFromBase64();
            if (bytes.Length < 20 || !bytes.AsSpan(0,4).SequenceEqual("glTF"u8) || BitConverter.ToUInt32(bytes,8)!=bytes.Length)
                throw new InvalidDataException("glb");
            using var doc = JsonDocument.Parse(bytes.AsMemory(20, BitConverter.ToInt32(bytes,12)));
            var provenance = doc.RootElement.GetProperty("asset").GetProperty("extras").GetProperty("provenance");
            if (provenance.GetProperty("revision").GetString() != p.Tip.Id || provenance.GetProperty("program").GetString() != "LOPATA")
                throw new InvalidDataException("glb");
            SceneArchive.Atomic(choose.FileName, stream => stream.Write(bytes));
            return true;
        }
        if (d.TryGetProperty("images",out var images))
        {
            var pick = new OpenFolderDialog { Title = T("Сохранить комплект в новой папке", "Export set in a new folder") };
            if (pick.ShowDialog(this) != true) return false;
            var destination = Path.GetFullPath(Path.Combine(pick.FolderName, SafeName(p.Name) + "-" + CharacterProject.Key()[..8]));
            await Task.Run(() => ExportSet(destination,p,d,images));
            return true;
        }
        var save = new Microsoft.Win32.SaveFileDialog { Filter = "PNG|*.png", FileName = SafeName(p.Name) + "-" + p.Tip.Id[..6] };
        if (save.ShowDialog(this) != true) return false;
        WritePng(save.FileName,Png(d.GetProperty("png")),p,"preview");
        return true;
    }

    private static void ExportSet(string destination, CharacterProject p, JsonElement d, JsonElement images)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        var folder = Path.Combine(parent,".lopata-" + CharacterProject.Key());
        if (Directory.Exists(folder)) throw new IOException("export");
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var prop in images.EnumerateObject())
            {
                if (prop.Name is not ("front" or "side" or "back" or "sheet" or "contour" or "portrait" or "mask" or "geometry" or "normals" or "parts" or "id" or "depth"))
                    throw new InvalidDataException("role");
                WritePng(Path.Combine(folder,prop.Name+".png"),Png(prop.Value),p,prop.Name);
            }
            var provenance = new OutputProvenance { Scenario = "character_3d/maps", CreatedUtc = p.Tip.Created };
            if (d.TryGetProperty("pose",out var pose))
            {
                var fields = pose.Deserialize<Dictionary<string, JsonElement>>()!;
                fields["provenance"] = JsonSerializer.SerializeToElement(provenance,SceneArchive.Json);
                File.WriteAllBytes(Path.Combine(folder,"pose.json"),JsonSerializer.SerializeToUtf8Bytes(fields,SceneArchive.Json));
            }
            var metadata = new { p.Id, p.Branch, revision = p.Tip.Id, p.Coordinates, p.Tip.Scene, provenance };
            File.WriteAllBytes(Path.Combine(folder,"scene.json"),JsonSerializer.SerializeToUtf8Bytes(metadata,SceneArchive.Json));
            Directory.Move(folder,destination);
        }
        finally
        {
            if (Directory.Exists(folder) && Path.GetDirectoryName(Path.GetFullPath(folder)) == parent)
            {
                foreach (var file in Directory.EnumerateFiles(folder)) File.Delete(file);
                Directory.Delete(folder);
            }
        }
    }
}
