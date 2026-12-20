using System.IO;
using System.Text.Json;
using AIHub.Services.ExternalAgents;

namespace AIHub.Tests;

[TestClass]
public sealed class CodexPluginMaintenanceTests
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("ЛОПАТА Codex ");
    private AgentConnectionSetup _setup = null!;
    private string _profile = null!;
    private string _cache = null!;
    private const string Summary = "Local plugin";
    private const string Version = "0.9.14-beta";
    private const string Skill = "skills/lopata/SKILL.md";
    private static string Plugin => AgentConnectionSetup.PluginName;
    private static string Market => AgentConnectionSetup.MarketName;

    [TestInitialize]
    public void Start()
    {
        var app = Path.Combine(_root.FullName, "Программа");
        _profile = Path.Combine(_root.FullName, "Профиль клиента");
        _cache = Path.Combine(_profile, "plugins", "cache", Market, Plugin, Version);
        Directory.CreateDirectory(Path.Combine(app, "Assets", "ExternalAgents"));
        foreach (var file in new[] { "SKILL.md", "emblem.png" })
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "ExternalAgents", file),
                Path.Combine(app, "Assets", "ExternalAgents", file));
        File.WriteAllText(Path.Combine(app, "Lopata.Agent.exe"), "");
        _setup = new(app, Path.Combine(_root.FullName, "Данные"));
        var old = _setup.Package(Summary, Version);
        CodexPluginPackage.Publish(_setup, old);
        _setup.RecordRegistration();
        foreach (var (key, bytes) in old.Where(f => f.Key.StartsWith(CodexPluginPackage.Prefix, StringComparison.Ordinal)))
        {
            var path = Path.Combine(_cache, key[CodexPluginPackage.Prefix.Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }
    }

    [TestCleanup]
    public void Finish() => _root.Delete(true);

    private string Listing(bool enabled = true, string? source = null, string version = Version)
    {
        var item = new
        {
            pluginId = Plugin + "@" + Market, installed = true, enabled, version,
            source = new { source = "local", path = source ?? _setup.PluginDirectory },
            marketplaceSource = new { sourceType = "local", source = @"\\?\" + _setup.MarketplaceRoot },
            authPolicy = "ON_INSTALL", installPolicy = "AVAILABLE"
        };
        return JsonSerializer.Serialize(new { installed = new[] { item } });
    }

    private CodexPluginStatus Inspect(string? json = null, string summary = Summary) =>
        CodexPluginMaintenance.Inspect(_setup, _profile, summary, json ?? Listing()).Status;

    [TestMethod]
    public void UsesListedVersionEvenWhenAnotherCacheIsNewerAndSkipsVersionOnlyChanges()
    {
        var extra = Directory.CreateDirectory(Path.Combine(_cache, "..", "999.0.0"));
        File.WriteAllText(Path.Combine(extra.FullName, ".mcp.json"), "{}");
        Assert.AreEqual(CodexPluginStatus.Current, Inspect());
        Assert.AreEqual(CodexPluginStatus.Disabled, Inspect(Listing(enabled: false)));
        Assert.AreEqual(CodexPluginStatus.Absent, Inspect("""{"installed":[]}"""));
        Assert.AreEqual(CodexPluginStatus.Unknown, Inspect("{}"));
        Assert.AreEqual(CodexPluginStatus.Conflict, Inspect(Listing(source: _profile)));
        Assert.AreEqual(CodexPluginStatus.Unknown, Inspect(Listing(version: @"..\wrong")));
    }

    [TestMethod]
    public void DistinguishesEditedMissingAndUpgradeableFiles()
    {
        Assert.AreEqual(CodexPluginStatus.Outdated, Inspect(summary: "Improved"));
        File.AppendAllText(Path.Combine(_cache, Skill), "User edits");
        Assert.AreEqual(CodexPluginStatus.Conflict, Inspect());
        File.Delete(Path.Combine(_cache, Skill));
        Assert.AreEqual(CodexPluginStatus.Damaged, Inspect());
    }

    [TestMethod]
    public void ProtectsCatalogEditsAndAdditionalFilesEvenWithReceipt()
    {
        var path = _setup.MarketplaceManifest;
        var original = File.ReadAllText(path);
        File.WriteAllText(path, original.Replace("AVAILABLE", "CUSTOM"));
        Assert.AreEqual(CodexPluginStatus.Conflict, Inspect());
        Assert.ThrowsExactly<InvalidDataException>(() => _setup.PrepareMarketplace(Summary));
        StringAssert.Contains(File.ReadAllText(path), "CUSTOM");
        File.WriteAllText(path, original);
        var extra = Path.Combine(_setup.PluginDirectory, "local.txt");
        File.WriteAllText(extra, "local");
        Assert.ThrowsExactly<InvalidDataException>(() => _setup.PrepareMarketplace(Summary));
        Assert.AreEqual("local", File.ReadAllText(extra));
    }

    [TestMethod]
    public void DoesNotRefreshUntrustedCommandsAndRechecksBeforeInstall()
    {
        var before = CodexPluginMaintenance.Inspect(_setup, _profile, "Improved", Listing());
        Assert.AreEqual(CodexPluginStatus.Outdated, before.Status);
        _setup.PrepareMarketplace("Improved");
        var command = Path.Combine(_cache, ".mcp.json");
        File.WriteAllText(command, File.ReadAllText(command).Replace("--codex-plugin", "--other"));
        var after = CodexPluginMaintenance.Inspect(_setup, _profile, "Improved", Listing(), before.Installed);
        Assert.AreEqual(CodexPluginStatus.Conflict, after.Status);
        Assert.AreEqual(CodexPluginStatus.Disabled, Inspect(Listing(enabled: false)));
    }

    [TestMethod]
    public void InterruptedPublishRestoresKnownCatalogAndRejectsAnUnrelatedBackup()
    {
        var root = _setup.MarketplaceRoot;
        Directory.Move(root, root + ".previous");
        CodexPluginPackage.Recover(_setup, Summary);
        Assert.AreEqual(CodexPluginStatus.Current, Inspect());
        var previous = Directory.CreateDirectory(root + ".previous");
        var custom = Path.Combine(previous.FullName, "custom.txt");
        File.WriteAllText(custom, "keep");
        Assert.ThrowsExactly<InvalidDataException>(() => CodexPluginPackage.Recover(_setup, Summary));
        Assert.AreEqual("keep", File.ReadAllText(custom));
    }

    [TestMethod]
    public void PreviousManagedProfileCanRetryAndAnEditedOneCannot()
    {
        _setup.PrepareMarketplace("New summary");
        Assert.AreEqual(CodexPluginStatus.Outdated, Inspect(summary: "New summary"));
        File.AppendAllText(Path.Combine(_cache, Skill), "change");
        Assert.AreEqual(CodexPluginStatus.Conflict, Inspect(summary: "New summary"));
    }

    [TestMethod]
    public void ExportIsSeparateAndRejectsAnExistingDestination()
    {
        var path = Path.Combine(_root.FullName, "Эталон");
        _setup.ExportMarketplace(path, Summary);
        Assert.ThrowsExactly<ArgumentException>(() => _setup.ExportMarketplace(path, "Other"));
        Assert.IsTrue(CodexPluginPackage.Matches(CodexPluginPackage.Read(path, false, _setup.Package(Summary)),
            _setup.Package(Summary)));
        Assert.AreEqual(CodexPluginStatus.Current, Inspect());
    }
}
