using System.Text.Json;
using System.Text.Json.Nodes;

try
{
    await Verify(args);
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine($"{error.GetType().Name}: {error.Message}");
    return 1;
}

static async Task Verify(string[] args)
{
    if (args is not ([_, _, _] or [_, _, _, "--change-engine-set"]) || !OperatingSystem.IsWindows())
        throw new ArgumentException("Expected two Windows UPDATE_STAND Release directories, a scratch directory and optional --change-engine-set.");
    bool changeEngineSet = args.Length == 4;
    var previous = AgentBuild.Open(args[0]);
    var candidate = AgentBuild.Open(args[1]);
    if (string.IsNullOrEmpty(previous.Version) || string.IsNullOrEmpty(candidate.Version) ||
        previous.Version == candidate.Version)
        throw new ArgumentException("Use two different agent versions.");

    var stand = new Stand(args[2], previous, candidate);
    void SelectEngineSet(string activeId)
    {
        if (changeEngineSet)
            File.WriteAllText(Path.Combine(stand.Profile, "engine-sets.json"), JsonSerializer.Serialize(new { activeId }));
    }
    const string scenario = "sound_workshop";
    var draft = new
    {
        scenario,
        data = new { title = "Точный голос", effects = new[] { new { id = "pitch", value = 1.005 } } }
    };

    async Task<JsonObject> Inspect(McpSession session, string version)
    {
        var tools = (await session.Request("tools/list"))["tools"]!.AsArray();
        var info = await session.Call("lopata_info");
        var catalog = (await session.Call("project_scenarios")).AsArray();
        var contracts = new JsonObject();
        foreach (var item in catalog)
        {
            var id = item!["scenario"]!.ToString();
            var contract = await session.Call("project_instructions", new { scenario = id });
            if (contract["scenario"]!.ToString() != id || string.IsNullOrEmpty(contract["instructions"]?.ToString()) ||
                contract["openIn"]!.ToString() != item["openIn"]!.ToString() || contract["dataSchema"]?["properties"] == null)
                throw new InvalidDataException($"Missing or inconsistent {id} project instructions for {version}.");
            contracts.Add(id, contract);
        }
        var ready = await session.Call("environment_check", new { scenario });
        if (tools.Count == 0 || tools.Any(t => t!["name"]!.ToString().StartsWith("dev_", StringComparison.Ordinal)) ||
            info["developmentTools"]!.GetValue<bool>() || info["version"]!.ToString() != version ||
            !string.Equals(info["executable"]!.ToString(), Path.Combine(stand.Active, "Lopata.Agent.exe"),
                StringComparison.OrdinalIgnoreCase) || info["capabilitiesRevision"]!.ToString().Length != 64 ||
            contracts[scenario]?["dataSchema"]?["properties"]?["effects"] == null ||
            ready["state"]!.ToString() != "ready" || ready["requiresModels"]!.GetValue<bool>())
            throw new InvalidDataException($"Invalid tools, build, instructions or component plan for {version}.");
        return new JsonObject
        {
            ["tools"] = tools.DeepClone(), ["info"] = info, ["catalog"] = catalog, ["contracts"] = contracts
        };
    }

    static int StudioLimit(JsonNode snapshot)
    {
        var schema = snapshot["contracts"]!["music"]!["dataSchema"]!;
        var studio = schema["properties"]!["variation"]!["default"]!.ToString();
        var clause = schema["allOf"]!.AsArray().Single(branch =>
            branch!["if"]!["properties"]!["variation"]!["enum"]![0]!.ToString() == studio);
        return clause!["then"]!["properties"]!["durationSeconds"]!["maximum"]!.GetValue<int>();
    }

    SelectEngineSet("001");
    using var original = new McpSession(stand.Active, stand.Profile);
    await original.Initialize(previous.Version);
    var initial = await Inspect(original, previous.Version);
    stand.RequireIsolatedActivity();
    stand.VerifyPreset();
    using (stand.Lock())
    {
        await original.Call("project_create", draft, blocked: true);
        stand.Exchange(rollback: false);
        SelectEngineSet("003");
        // Cover a full idle poll while the updater is still holding the staged files.
        await Task.Delay(TimeSpan.FromMilliseconds(2200));
        await original.Call("lopata_info", blocked: true);
        stand.VerifyPreset();
    }
    await original.ToolChanged();
    var relayed = await Inspect(original, candidate.Version);
    using var fresh = new McpSession(stand.Active, stand.Profile);
    await fresh.Initialize(candidate.Version);
    var updated = await Inspect(fresh, candidate.Version);
    if (!JsonNode.DeepEquals(relayed, updated))
        throw new InvalidDataException("Relayed responses differ from those of a new connection.");
    if (changeEngineSet && (StudioLimit(initial) == StudioLimit(updated) ||
            JsonNode.DeepEquals(initial["info"]!["capabilitiesRevision"], updated["info"]!["capabilitiesRevision"])))
        throw new InvalidDataException("Expected a different music contract and revision after switching engine sets.");
    stand.RequireIsolatedActivity();
    stand.VerifyPreset();

    var project = await original.Call("project_create", draft);
    if (project["openIn"]!.ToString() != updated["contracts"]![scenario]!["openIn"]!.ToString() ||
        project["title"]!.ToString() != draft.data.title)
        throw new InvalidDataException("Unexpected project name or menu path.");
    stand.VerifyPreset(project);
    stand.VerifySingleCreate();

    using (stand.Lock())
    {
        stand.Exchange(rollback: true);
        SelectEngineSet("001");
        await fresh.Call("lopata_info", blocked: true);
    }
    await Task.WhenAll(original.ToolChanged(), fresh.ToolChanged());
    if (!JsonNode.DeepEquals(initial, await Inspect(original, previous.Version)) ||
        !JsonNode.DeepEquals(initial, await Inspect(fresh, previous.Version)))
        throw new InvalidDataException("Rollback did not restore the original contract in both connections.");
    await original.Finish();
    await fresh.Finish();
    stand.VerifyPreset(project);

    object Summary(JsonNode snapshot) => new
    {
        version = snapshot["info"]!["version"],
        revision = snapshot["info"]!["capabilitiesRevision"],
        tools = snapshot["tools"]!.AsArray().Count,
        scenarios = snapshot["catalog"]!.AsArray().Count,
        studioMaxSeconds = StudioLimit(snapshot)
    };
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        test = "release-stand-stdio", changeEngineSet, before = Summary(initial), after = Summary(updated),
        changedScenarios = initial["contracts"]!.AsObject().Select(pair => pair.Key)
            .Union(updated["contracts"]!.AsObject().Select(pair => pair.Key))
            .Where(id => !JsonNode.DeepEquals(initial["contracts"]![id], updated["contracts"]![id])),
        originalNotifications = original.Notifications, freshNotifications = fresh.Notifications,
        blockedWrites = 1, savedPresets = 1, rollbackVerified = true
    }));
}
