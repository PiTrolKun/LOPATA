using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

internal sealed record AgentBuild(string Root, string Version)
{
    internal static AgentBuild Open(string path)
    {
        var root = Path.GetFullPath(path);
        foreach (var name in new[] { "AIHub.dll", "AIHub.deps.json", "AIHub.runtimeconfig.json", "Lopata.Agent.exe", "Localization/ru.json" })
            if (!File.Exists(Path.Combine(root, name))) throw new FileNotFoundException(name);

        // The isolated AppDataPaths static constructor is compiled only under UPDATE_STAND.
        // Fail closed before launching any process or asking it to write a test preset.
        var image = Path.Combine(root, "AIHub.dll");
        var marker = Encoding.Unicode.GetBytes("LOPATA_UPDATE_STAND_ROOT");
        if (File.ReadAllBytes(image).AsSpan().IndexOf(marker) < 0)
            throw new InvalidOperationException("Use only isolated builds compiled with -p:DefineConstants=UPDATE_STAND.");
        return new(root, FileVersionInfo.GetVersionInfo(image).ProductVersion!);
    }

    internal void Stage(string target)
    {
        Directory.CreateDirectory(target);
        var source = new DirectoryInfo(Root);
        foreach (var file in source.EnumerateFiles("*.dll").Concat(source.EnumerateFiles("AIHub.*.json"))
                     .Append(new FileInfo(Path.Combine(Root, "Lopata.Agent.exe"))))
            file.CopyTo(Path.Combine(target, file.Name));
        // AgentModelPlan reads the voice catalog even for a simple lopata_info call.
        foreach (var folder in new[] { "Localization", "Tools/VideoNarrators" })
        {
            Directory.CreateDirectory(Path.Combine(target, folder));
            foreach (var file in new DirectoryInfo(Path.Combine(Root, folder)).EnumerateFiles("*.json"))
                file.CopyTo(Path.Combine(target, folder, file.Name));
        }
    }
}

internal sealed class Stand
{
    private readonly string root;
    internal string Profile => Path.Combine(root, "Профиль проверки");
    internal string Active => Path.Combine(root, "Текущая установка");
    private string Incoming => Path.Combine(root, "Следующая сборка");
    private string Retired => Path.Combine(root, "Предыдущая сборка");
    private string Presets => Path.Combine(Profile, "SoundWorkshop", "Presets");

    internal Stand(string parent, AgentBuild before, AgentBuild after)
    {
        root = Path.Combine(Path.GetFullPath(parent), Guid.NewGuid().ToString("N"));
        if (Directory.Exists(root)) throw new IOException("An unused test directory is required.");
        Directory.CreateDirectory(Profile);
        before.Stage(Active);
        after.Stage(Incoming);
    }

    internal FileStream Lock()
    {
        var journal = Directory.CreateDirectory(Path.Combine(Active, ".lopata-update"));
        return File.Open(Path.Combine(journal.FullName, "update.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
    }

    internal void Exchange(bool rollback)
    {
        // Keep the directory name and the original stdio process alive, including its loaded DLL.
        var from = rollback ? Retired : Incoming;
        var to = rollback ? Incoming : Retired;
        Directory.CreateDirectory(to);
        foreach (var current in Directory.GetFiles(Active))
            File.Move(current, Path.Combine(to, Path.GetFileName(current)));
        foreach (var folder in new[] { "Localization", "Tools" })
            Directory.Move(Path.Combine(Active, folder), Path.Combine(to, folder));
        foreach (var replacement in Directory.GetFiles(from))
            File.Move(replacement, Path.Combine(Active, Path.GetFileName(replacement)));
        foreach (var folder in new[] { "Localization", "Tools" })
            Directory.Move(Path.Combine(from, folder), Path.Combine(Active, folder));
    }

    internal void RequireIsolatedActivity()
    {
        var traces = Directory.GetFiles(Profile, "*.activity", SearchOption.AllDirectories);
        if (traces.Length == 0) throw new InvalidDataException("Agent is not using the isolated profile.");
    }

    internal void VerifySingleCreate()
    {
        var creates = Directory.GetFiles(Profile, "*.activity", SearchOption.AllDirectories)
            .Select(path => JsonNode.Parse(File.ReadAllBytes(path))!)
            .Where(item => item["tool"]!.ToString() == "project_create").ToArray();
        if (creates.Length != 1 || creates[0]["client"]!["name"]!.ToString() != "Codex")
            throw new InvalidDataException("Expected exactly one project_create action attributed to Codex.");
    }

    internal void VerifyPreset(JsonNode? response = null)
    {
        var files = Directory.Exists(Presets) ? Directory.GetFiles(Presets, "*.json") : [];
        if (files.Length != (response == null ? 0 : 1))
            throw new InvalidDataException($"Unexpected number of saved presets: {files.Length}.");
        if (response == null) return;
        var preset = JsonNode.Parse(File.ReadAllBytes(files[0]))!;
        if (Path.GetFileNameWithoutExtension(files[0]) != response["projectId"]!.ToString() ||
            preset["Name"]!.ToString() != response["title"]!.ToString() ||
            !preset["ExternalAgentProject"]!.GetValue<bool>() ||
            preset["Effects"]![0]!["Value"]!.GetValue<double>() != 1.005)
            throw new InvalidDataException("Unexpected preset identity, origin or pitch.");
    }
}
