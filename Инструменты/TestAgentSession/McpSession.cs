using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

// Strict, single-request MCP client. Unexpected traffic (including duplicate replies) fails the test.
internal sealed class McpSession : IDisposable
{
    private const string Changed = "notifications/tools/list_changed";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private readonly Process agent;
    private readonly Task<string> errors;
    private int sequence;
    internal int Notifications { get; private set; }

    internal McpSession(string directory, string profile)
    {
        var encoding = new UTF8Encoding(false);
        var start = new ProcessStartInfo(Path.Combine(directory, "Lopata.Agent.exe"))
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = encoding, StandardOutputEncoding = encoding, StandardErrorEncoding = encoding
        };
        start.ArgumentList.Add("--codex-plugin");
        start.Environment["LOPATA_UPDATE_STAND_ROOT"] = profile;
        start.Environment["CODEX_HOME"] = Path.Combine(profile, "codex");
        agent = Process.Start(start) ?? throw new IOException("Cannot start the test agent.");
        errors = agent.StandardError.ReadToEndAsync();
    }

    internal async Task Initialize(string version)
    {
        var reply = await Request("initialize", new
        {
            protocolVersion = "2025-11-25", capabilities = new { },
            clientInfo = new { name = "Codex", version = "stand" }
        });
        if (reply["serverInfo"]?["version"]?.ToString() != version ||
            reply["capabilities"]?["tools"]?["listChanged"]?.GetValue<bool>() != true)
            throw new InvalidDataException("Unexpected build or missing tools.listChanged.");
        await Send(new { jsonrpc = "2.0", method = "notifications/initialized" });
    }

    internal async Task ToolChanged()
    {
        // Do not prompt the agent with another request. The idle connection must deliver the event.
        var notification = await Read();
        if (notification["method"]?.ToString() != Changed || notification.ContainsKey("id"))
            throw new InvalidDataException($"Missing or invalid {Changed}.");
        Notifications++;
    }

    internal async Task<JsonNode> Call(string name, object? arguments = null, bool blocked = false)
    {
        var reply = await Request("tools/call", new { name, arguments = arguments ?? new { } });
        var text = reply["content"]![0]!["text"]!.GetValue<string>();
        if (reply["isError"]!.GetValue<bool>() != blocked ||
            (blocked && !text.Contains("being updated", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"Unexpected response for {name} (update lock expected: {blocked}): " +
                (reply["isError"]!.GetValue<bool>() ? text : "success"));
        return blocked ? reply : JsonNode.Parse(text)!;
    }

    internal async Task<JsonNode> Request(string method, object? parameters = null)
    {
        int id = ++sequence;
        await Send(new { jsonrpc = "2.0", id, method, @params = parameters ?? new { } });
        var reply = await Read();
        if (reply["id"]?.GetValue<int>() != id || reply["result"] == null || reply.ContainsKey("error"))
            throw new InvalidDataException($"Expected one result for {method} #{id}. Received {reply["method"] ?? reply["id"]}.");
        return reply["result"]!;
    }

    private async Task Send(object message)
    {
        await agent.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message)).WaitAsync(Timeout);
        await agent.StandardInput.FlushAsync().WaitAsync(Timeout);
    }

    private async Task<JsonObject> Read()
    {
        var line = await agent.StandardOutput.ReadLineAsync().WaitAsync(Timeout);
        if (line == null) throw new EndOfStreamException("Agent connection closed unexpectedly.");
        var packet = JsonNode.Parse(line)!.AsObject();
        if (packet["jsonrpc"]?.ToString() != "2.0") throw new InvalidDataException("Not a JSON-RPC packet.");
        return packet;
    }

    internal async Task Finish()
    {
        agent.StandardInput.Close();
        var extra = await agent.StandardOutput.ReadToEndAsync().WaitAsync(Timeout);
        await agent.WaitForExitAsync().WaitAsync(Timeout);
        if (agent.ExitCode != 0 || !string.IsNullOrWhiteSpace(extra) || !string.IsNullOrWhiteSpace(await errors))
            throw new InvalidDataException($"Unexpected output or exit code {agent.ExitCode} at shutdown.");
    }

    public void Dispose()
    {
        if (!agent.HasExited) agent.Kill(entireProcessTree: true);
        agent.Dispose();
    }
}
