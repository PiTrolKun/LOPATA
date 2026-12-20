using System.IO;
using System.Text.Json;

namespace AIHub.Services.ExternalAgents;

internal enum CodexPluginStatus
{
    Absent, Disabled, Unknown, Conflict, Damaged, Outdated, Current, Updated, Unverified, Manual
}

internal sealed record CodexPluginCheck(CodexPluginStatus Status, string? Version = null,
    Dictionary<string, byte[]>? Installed = null);

internal static class CodexPluginMaintenance
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly string Id = AgentConnectionSetup.PluginName + "@" + AgentConnectionSetup.MarketName;
    internal static CodexPluginStatus? LastStatus { get; private set; }

    internal static async Task<CodexPluginStatus> CheckAsync(AgentConnectionSetup setup, string summary,
        bool update, CancellationToken token)
    {
        await Gate.WaitAsync(token);
        try
        {
            var status = await CheckCoreAsync(setup, summary, update, token);
            LastStatus = status;
            return status;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            OwnedProcessRegistry.Log("codex_plugin_check_failed", "external_agents", detail: ex.GetType().Name);
            LastStatus = CodexPluginStatus.Unknown;
            return CodexPluginStatus.Unknown;
        }
        finally { Gate.Release(); }
    }

    private static async Task<CodexPluginStatus> CheckCoreAsync(AgentConnectionSetup setup, string summary,
        bool update, CancellationToken token)
    {
        var profile = CodexPluginConnection.Profile;
        var cli = await CodexPluginClient.FindCliAsync(token);
        async Task<CodexPluginCheck> InspectAsync()
        {
            var list = await CodexPluginClient.RunAsync(cli,
                ["plugin", "list", "--marketplace", AgentConnectionSetup.MarketName, "--json"], token);
            return Inspect(setup, profile, summary, list);
        }

        if (setup.RegisteredHere) CodexPluginPackage.Recover(setup, summary);
        CodexPluginCheck check;
        try { check = await InspectAsync(); }
        catch (InvalidOperationException) when (setup.HasRegistration)
        {
            // Older Codex versions may support opening the card but lack JSON inventory.
            return CodexPluginStatus.Manual;
        }
        if (check.Status == CodexPluginStatus.Outdated && update)
        {
            if (!setup.HasRegistration || AgentInstallation.ReadBuild() != AgentInstallation.Running)
                return CodexPluginStatus.Conflict;
            token.ThrowIfCancellationRequested();
            // The registration and app directory must agree before refreshing even the source.
            var before = check.Installed!;
            setup.PrepareMarketplace(summary);
            try
            {
                // Check enablement, source and the *same* cache immediately before plugin add.
                var listed = await CodexPluginClient.RunAsync(cli,
                    ["plugin", "list", "--marketplace", AgentConnectionSetup.MarketName, "--json"], token);
                var confirmed = Inspect(setup, profile, summary, listed, before);
                if (confirmed.Status == CodexPluginStatus.Current)
                    return await CodexPluginProbe.RespondsAsync(setup, token)
                        ? CodexPluginStatus.Current : CodexPluginStatus.Unverified;
                if (confirmed.Status != CodexPluginStatus.Outdated) return confirmed.Status;
                token.ThrowIfCancellationRequested();
                // Once Codex starts the transaction, closing the dialog must not kill it midway.
                await CodexPluginClient.RunAsync(cli, ["plugin", "add", Id, "--json"], CancellationToken.None);
                check = await InspectAsync();
                if (check.Status != CodexPluginStatus.Current)
                    return check.Status == CodexPluginStatus.Outdated ? CodexPluginStatus.Manual : check.Status;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                OwnedProcessRegistry.Log("codex_plugin_refresh_failed", "external_agents", detail: ex.GetType().Name);
                return CodexPluginStatus.Manual;
            }
            return await CodexPluginProbe.RespondsAsync(setup, token)
                ? CodexPluginStatus.Updated : CodexPluginStatus.Unverified;
        }
        if (check.Status != CodexPluginStatus.Current) return check.Status;
        return await CodexPluginProbe.RespondsAsync(setup, token)
            ? CodexPluginStatus.Current : CodexPluginStatus.Unverified;
    }

    internal static CodexPluginCheck Inspect(AgentConnectionSetup setup, string profile, string summary,
        string listing, Dictionary<string, byte[]>? approved = null)
    {
        try
        {
            using var json = JsonDocument.Parse(listing);
            var plugins = json.RootElement.GetProperty("installed").EnumerateArray()
                .Where(e => e.GetProperty("pluginId").GetString() == Id).ToArray();
            if (plugins.Length == 0) return new(CodexPluginStatus.Absent);
            if (plugins.Length != 1) return new(CodexPluginStatus.Conflict);
            var entry = plugins[0];
            if (!entry.GetProperty("installed").GetBoolean()) return new(CodexPluginStatus.Absent);
            if (!entry.GetProperty("enabled").GetBoolean()) return new(CodexPluginStatus.Disabled);
            var source = entry.GetProperty("source");
            var marketplace = entry.GetProperty("marketplaceSource");
            if (source.GetProperty("source").GetString() != "local"
                || !SamePath(source.GetProperty("path").GetString(), setup.PluginDirectory)
                || marketplace.GetProperty("sourceType").GetString() != "local"
                || !SamePath(marketplace.GetProperty("source").GetString(), setup.MarketplaceRoot)
                || entry.GetProperty("installPolicy").GetString() != "AVAILABLE"
                || entry.GetProperty("authPolicy").GetString() != "ON_INSTALL")
                return new(CodexPluginStatus.Conflict);
            var version = entry.GetProperty("version").GetString();
            if (string.IsNullOrEmpty(version) || version is "." or ".." || version.EndsWith('.')
                || !version.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '+' or '-'))
                return new(CodexPluginStatus.Unknown);
            var cache = Path.Combine(profile, "plugins", "cache", AgentConnectionSetup.MarketName,
                AgentConnectionSetup.PluginName, version);
            var expected = setup.Package(summary, version);
            var files = CodexPluginPackage.Read(cache, true, expected);
            var catalog = CodexPluginPackage.Read(setup.MarketplaceRoot, false, expected);
            if (CodexPluginPackage.Version(files) != version) return new(CodexPluginStatus.Conflict);
            // A build-only change requires fresh tool discovery, not a reinstall.
            if (CodexPluginPackage.Matches(files, expected)
                && CodexPluginPackage.Matches(catalog, setup.Package(summary, CodexPluginPackage.Version(catalog))))
                return new(CodexPluginStatus.Current, version);
            if (approved != null)
            {
                if (!CodexPluginPackage.Matches(files, approved)
                    || !CodexPluginPackage.Matches(catalog, setup.Package(summary)))
                    return new(CodexPluginStatus.Conflict);
            }
            else if (!CodexPluginPackage.Managed(setup, files, summary)
                || !CodexPluginPackage.Managed(setup, catalog, summary))
                return new(CodexPluginStatus.Conflict);
            return new(CodexPluginStatus.Outdated, version, files);
        }
        catch (InvalidDataException) { return new(CodexPluginStatus.Conflict); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
        { return new(CodexPluginStatus.Damaged); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or KeyNotFoundException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        { return new(CodexPluginStatus.Unknown); }
    }

    private static bool SamePath(string? value, string expected)
    {
        if (value == null || !Path.IsPathFullyQualified(value)) return false;
        if (value.StartsWith(@"\\?\", StringComparison.Ordinal)) value = value[4..];
        return Path.GetFullPath(value).Equals(Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase);
    }
}
