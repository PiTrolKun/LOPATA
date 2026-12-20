using System.Text.Json;

namespace AIHub.Services.ExternalAgents;

// A fresh stdio handshake with the exact command verified in the cache. It does not imply
// that another running client has already reloaded the skill in an existing conversation.
internal static class CodexPluginProbe
{
    internal static async Task<bool> RespondsAsync(AgentConnectionSetup setup, CancellationToken token)
    {
        try
        {
            var scenario = AgentProjects.NavigationEntries().First().Id;
            var input = string.Join('\n',
                Request(1, "initialize", new { protocolVersion = "2025-11-25", capabilities = new { },
                    clientInfo = new { name = "LOPATA", version = ApplicationBuildVersion.Value } }),
                """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
                Request(2, "tools/list", new { }),
                Request(3, "tools/call", new { name = "lopata_info", arguments = new { } }),
                Request(4, "tools/call", new { name = "project_instructions", arguments = new { scenario } })) + "\n";
            var output = await CodexPluginClient.RunAsync(setup.Agent, ["--codex-plugin"], token, input: input);
            var results = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => JsonSerializer.Deserialize<JsonElement>(s))
                .Where(e => e.TryGetProperty("id", out _))
                .ToDictionary(e => e.GetProperty("id").GetInt32(), e => e.GetProperty("result"));
            var info = Payload(results[3]);
            var instructions = Payload(results[4]);
            var tools = results[2].GetProperty("tools");
            var expected = JsonSerializer.SerializeToElement(AgentTools.List(), AgentProtocol.Json);
            return info.GetProperty("version").GetString() == ApplicationBuildVersion.Value
                && info.GetProperty("capabilitiesRevision").GetString() == AgentTools.CapabilitiesRevision()
                && string.Equals(info.GetProperty("executable").GetString(), setup.Agent, StringComparison.OrdinalIgnoreCase)
                && results[1].GetProperty("serverInfo").GetProperty("version").GetString() == ApplicationBuildVersion.Value
                && JsonElement.DeepEquals(tools, expected)
                && instructions.GetProperty("scenario").GetString() == scenario
                && instructions.GetProperty("dataSchema").ValueKind == JsonValueKind.Object
                && !string.IsNullOrEmpty(instructions.GetProperty("openIn").GetString());
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            OwnedProcessRegistry.Log("codex_plugin_probe_failed", "external_agents", detail: ex.GetType().Name);
            return false;
        }
    }

    private static string Request(int id, string method, object parameters) =>
        JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });

    private static JsonElement Payload(JsonElement result)
    {
        if (result.GetProperty("isError").GetBoolean()) throw new InvalidOperationException();
        return JsonSerializer.Deserialize<JsonElement>(result.GetProperty("content")[0].GetProperty("text").GetString()!);
    }
}
