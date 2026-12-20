using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AIHub.Services.ExternalAgents;

// Only the generated local marketplace belongs to LOPATA. The installed cache belongs to Codex.
internal static class CodexPluginPackage
{
    internal static readonly string Prefix = "plugins/" + AgentConnectionSetup.PluginName + "/";
    internal static readonly string Manifest = Prefix + ".codex-plugin/plugin.json";
    private static readonly string Skill = Prefix + "skills/lopata/SKILL.md";
    private const string Outer = ".agents/plugins/marketplace.json";
    private const int FileLimit = 1024 * 1024;

    internal static void CheckPath(string path)
    {
        for (var entry = new DirectoryInfo(Path.GetFullPath(path)); entry != null; entry = entry.Parent)
            if (entry.LinkTarget != null || (entry.Exists && entry.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                throw new InvalidDataException("Linked plugin path.");
    }

    // Reject unexpected paths before reading files. Never follow links out of the selected profile.
    internal static Dictionary<string, byte[]> Read(string root, bool cache, Dictionary<string, byte[]> expected)
    {
        CheckPath(root);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        ReadDirectory(root, cache ? Prefix : "");
        if (files.Count != expected.Count - (cache ? 1 : 0)) throw new FileNotFoundException("Incomplete plugin.");
        return files;

        void ReadDirectory(string directory, string prefix)
        {
            foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                var key = prefix + item.Name;
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException("Linked plugin file.");
                if (item is DirectoryInfo subdir && expected.Keys.Any(k => k.StartsWith(key + "/", StringComparison.Ordinal)))
                    ReadDirectory(subdir.FullName, key + "/");
                else if (item is FileInfo file && expected.ContainsKey(key) && file.Length <= FileLimit)
                    files.Add(key, File.ReadAllBytes(file.FullName));
                else throw new InvalidDataException("Unmanaged plugin contents.");
            }
        }
    }

    internal static bool Matches(Dictionary<string, byte[]> files, Dictionary<string, byte[]> expected) =>
        files.All(f => expected.TryGetValue(f.Key, out var value) && value.AsSpan().SequenceEqual(f.Value));

    internal static string Version(Dictionary<string, byte[]> files)
    {
        using var json = JsonDocument.Parse(files[Manifest]);
        return json.RootElement.GetProperty("version").GetString() ?? throw new InvalidDataException("Missing version.");
    }

    // Accept only known, unedited output from pre-maintenance builds. Later builds also retain
    // a receipt outside the marketplace, so new user edits cannot be mistaken for an upgrade.
    internal static bool Managed(AgentConnectionSetup setup, Dictionary<string, byte[]> files, string summary)
    {
        var version = Version(files);
        using var json = JsonDocument.Parse(files[Manifest]);
        var oldSummary = json.RootElement.GetProperty("description").GetString();
        if (oldSummary == null) return false;
        var receipt = Path.Combine(setup.StateDirectory, "plugin.sha256");
        var current = setup.Package(summary);
        if (files.TryGetValue(Outer, out var outer) && !outer.AsSpan().SequenceEqual(current[Outer])) return false;
        if (files[Prefix + ".mcp.json"].AsSpan().SequenceEqual(current[Prefix + ".mcp.json"])
            && File.Exists(receipt) && new FileInfo(receipt).Length <= 130
            && File.ReadAllLines(receipt).Contains(Digest(files), StringComparer.Ordinal)) return true;

        if (oldSummary != summary && oldSummary is not ("Создание проектов и диагностика установленной ЛОПАТЫ."
            or "Create projects and diagnose the installed copy of LOPATA.")) return false;
        var skillHash = Convert.ToHexStringLower(SHA256.HashData(
            Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(files[Skill]).Replace("\r\n", "\n"))));
        var template = setup.Package(oldSummary, version,
            legacy: skillHash == "bdef6f87df5a58092724832788844f5e9626edb9aaa5564c10202585ea668e48");
        if (skillHash is "bdef6f87df5a58092724832788844f5e9626edb9aaa5564c10202585ea668e48"
            or "404e225f6523ecdb0c5a45ea0b872e48b98d387b1afbfecc9a394782e72f715b"
            or "255b4537a041979a1c8ea4897b29fa956589b9fd5ea6e84e69ac80c81a77d96f")
            template[Skill] = files[Skill];
        return Matches(files, template);
    }

    private static string Digest(Dictionary<string, byte[]> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var key in files.Keys.Where(k => k != Outer).Order(StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(key));
            hash.AppendData(SHA256.HashData(files[key]));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static void Write(string root, Dictionary<string, byte[]> files)
    {
        CheckPath(root);
        foreach (var (key, bytes) in files)
        {
            var path = Path.Combine(root, key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(bytes);
        }
    }

    internal static void Recover(AgentConnectionSetup setup, string summary)
    {
        var root = setup.MarketplaceRoot;
        var previous = root + ".previous";
        if (!Directory.Exists(previous)) return;
        CheckPath(root);
        using var guard = File.Open(Path.Combine(setup.StateDirectory, "catalog.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        var expected = setup.Package(summary);
        var old = Read(previous, false, expected);
        if (!Managed(setup, old, summary)) throw new InvalidDataException("Unrecognized previous catalog.");
        if (!Directory.Exists(root)) Directory.Move(previous, root);
        else if (Matches(Read(root, false, expected), expected))
        {
            Record(setup, expected, old);
            Directory.Delete(previous, recursive: true);
        }
    }

    private static void Record(AgentConnectionSetup setup, Dictionary<string, byte[]> files, Dictionary<string, byte[]>? old)
    {
        // Keep the preceding fingerprint so a disconnected profile can catch up on its next check.
        var receipt = Path.Combine(setup.StateDirectory, "plugin.sha256");
        var temporary = receipt + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, old == null ? Digest(files) : Digest(files) + "\n" + Digest(old));
            File.Move(temporary, receipt, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    internal static void Publish(AgentConnectionSetup setup, Dictionary<string, byte[]> files)
    {
        var root = setup.MarketplaceRoot;
        var previous = root + ".previous";
        CheckPath(root);
        CheckPath(previous);
        Directory.CreateDirectory(setup.StateDirectory);
        using var guard = File.Open(Path.Combine(setup.StateDirectory, "catalog.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        if (Directory.Exists(previous)) throw new IOException("Previous catalog awaits recovery.");
        Dictionary<string, byte[]>? old = null;
        using var json = JsonDocument.Parse(files[Manifest]);
        var summary = json.RootElement.GetProperty("description").GetString()!;
        if (Directory.Exists(root))
        {
            var current = Read(root, false, files);
            if (Matches(current, files)) return;
            if (!Managed(setup, current, summary)) throw new InvalidDataException("Modified marketplace.");
        }

        var staging = root + "." + Guid.NewGuid().ToString("N");
        try
        {
            Write(staging, files);
            if (!Matches(Read(staging, false, files), files)) throw new InvalidDataException("Incomplete marketplace.");
            if (Directory.Exists(root))
            {
                old = Read(root, false, files);
                if (!Managed(setup, old, summary)) throw new InvalidDataException("Modified marketplace.");
                Directory.Move(root, previous);
            }
            try { Directory.Move(staging, root); }
            catch
            {
                if (Directory.Exists(previous) && !Directory.Exists(root)) Directory.Move(previous, root);
                throw;
            }
            Record(setup, files, old);
            if (old != null && Matches(Read(previous, false, files), old))
                Directory.Delete(previous, recursive: true);
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }
}
