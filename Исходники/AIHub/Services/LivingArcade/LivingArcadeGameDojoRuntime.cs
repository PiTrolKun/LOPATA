using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.LivingArcade;

/// <summary>One optional local vision session uses the audited llama.cpp process and managed device selection.</summary>
internal sealed class LivingArcadeGameDojoRuntime : IAsyncDisposable
{
    internal const string Revision = "50605a4623711c45d823dae092fcea43b09546ce";
    private const string Model = "GameDojo-4B.Q4_K_M.gguf";
    internal const string Projector = "GameDojo-4B.mmproj-Q8_0.gguf";
    private const long ModelBytes = 2_741_242_752;
    private const long ProjectorBytes = 366_894_784;
    internal const long TotalBytes = ModelBytes + ProjectorBytes;
    internal static IReadOnlyList<PinnedTreeFile> Files { get; } =
    [
        new(Model, ModelBytes, "3FB77C5FD3C7E50198081D2368D38B9D481976B1F443E56C28D7FD446B9F5303"),
        new(Projector, ProjectorBytes, "73EE2C4697DAE6CA8C2D55AFB9EBBF2B6A9D0D3191E8835138691D8E2C20382B")
    ];
    private static readonly string[] Moves = ["hold", "approach", "retreat", "left", "right"];
    private static readonly string[] ClearShot = [.. Moves, "fire"];
    private static readonly string[] RiskyShot = [.. Moves, "risk_fire"];
    private readonly LlamaServerRuntimeService _runtime = new(
        new UserContextService(new UserProfileStore(), new IpLocationService()), false,
        new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
    private readonly HttpClient _client = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
    private DebugModelInfo? _model;
    private bool _disposed;

    internal bool IsReady => _model is { } model && _runtime.IsRunningModel(model.Path);

    internal static string InstallDirectory(string root) => Path.Combine(root, "Arcade", "GameDojo-4B", Revision);

    internal static string? FindLocalDirectory(StorageSettings storage) => LocalDirectories(storage).FirstOrDefault();

    private static IEnumerable<string> LocalDirectories(StorageSettings storage) =>
        storage.Models.Locations.Select(location => location.Path?.Trim())
            .OfType<string>().Where(Path.IsPathFullyQualified).Select(InstallDirectory)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(directory => Files.All(file => IsPresent(directory, file)));

    internal static bool IsPresent(string directory, PinnedTreeFile file)
    {
        try { return new FileInfo(RuntimeFileAudit.Contained(directory, file.Path)).Length == file.Size; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { return false; }
    }

    internal static async Task<string?> FindVerifiedLocalDirectoryAsync(StorageSettings storage, CancellationToken token,
        Action<string>? log = null)
    {
        using var operation = ComponentAudit.CaptureOperation();
        foreach (var directory in LocalDirectories(storage))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                await RuntimeFileAudit.VerifyAsync(LivingArcadeGameDojoDownload.ArtifactId, directory, Revision, Files, token, log)
                    .ConfigureAwait(false);
                return directory;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                OwnedProcessRegistry.Log("gamedojo_audit_failed", "LivingArcade", detail: error.GetType().Name);
            }
        }
        token.ThrowIfCancellationRequested();
        return null;
    }

    internal async Task WarmAsync(CancellationToken token, Action<string>? log = null)
    {
        if (IsReady) return;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(75));
        using var lease = await ModelStorageWorkGate.Current.EnterWorkAsync(limit.Token).ConfigureAwait(false);
        var directory = await FindVerifiedLocalDirectoryAsync(new StorageSettingsStore().LoadOrCreate(), limit.Token, log)
                .ConfigureAwait(false)
            ?? throw new FileNotFoundException("Arcade.GameDojo.Unavailable");
        var model = new DebugModelInfo { Name = "GameDojo-4B", Format = "GGUF", Role = "living-arcade",
            Path = RuntimeFileAudit.Contained(directory, Model), SizeBytes = ModelBytes };
        _runtime.ConfigureArcadeVision(RuntimeFileAudit.Contained(directory, Projector));
        _runtime.ConfigurePrivateNoRetry();
        await _runtime.PrepareAsync(model, log ?? (_ => { }), limit.Token).ConfigureAwait(false);
        _model = model;
    }

    internal async Task<GameDojoPlan?> DecideAsync(GameDojoObservation scene, byte[] jpeg, CancellationToken token)
    {
        if (!IsReady || !Uri.TryCreate(_runtime.Endpoint, UriKind.Absolute, out var endpoint) || !endpoint.IsLoopback)
            return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var selected = scene.Visible.First(enemy => enemy.Id == scene.EnemyId);
        var available = !selected.CanFire ? Moves : !scene.AllyInFireLine ? ClearShot
            : scene.MayRiskAlly ? RiskyShot : Moves;
        var alliedOrders = scene.Visible.Where(enemy => enemy.Id != selected.Id && enemy.ActiveOrder.Length > 0)
            .OrderBy(enemy => Math.Abs(enemy.X - selected.X) + Math.Abs(enemy.Y - selected.Y))
            .Take(8).Select(enemy => new { enemy.Id, enemy.Role, enemy.ActiveOrder });
        var report = JsonSerializer.Serialize(new
        {
            unit = selected, scene.PlayerX, scene.AllyInFireLine, scene.BlockingAllyId, scene.MayRiskAlly,
            nearbyOrders = alliedOrders,
            visibleEnemies = scene.Visible.Count
        });
        var request = JsonSerializer.Serialize(new
        {
            messages = new object[]
            {
                new { role = "system", content = """
                    Command the gold-marked enemy in this fictional arcade scene. Green is the player; all other
                    enemies are your allies. Base the order on the unit's goal, profile, recent health and allied orders.
                    Plan two actions of about one second each. Use hold to wait, approach or retreat to change
                    distance, left or right to clear an allied firing line, and fire when the line is clear.
                    If an ally is in the line, normally hold or change lane. When risk_fire is available,
                    a separate part of the volley can reach the badly wounded player. Choose risk_fire only
                    if a chance to finish the player is worth hurting the blocking ally for this unit's role.
                    Output only the two allowed action names in the JSON record.
                    """ },
                new { role = "user", content = new object[]
                {
                    new { type = "image_url", image_url = new { url = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg) } },
                    new { type = "text", text = report }
                }}
            },
            max_tokens = 48, temperature = 0.0, cache_prompt = false,
            chat_template_kwargs = new { enable_thinking = false },
            response_format = new
            {
                type = "json_schema",
                json_schema = new { name = "arcade_enemy_order", strict = true, schema = new
                {
                    type = "object",
                    properties = new[] { "first", "second" }.ToDictionary(
                        key => key, _ => new { type = "string", @enum = available }),
                    required = new[] { "first", "second" }, additionalProperties = false
                }}
            }
        });
        using var body = new StringContent(request, Encoding.UTF8, "application/json");
        using var response = await _client.PostAsync(new Uri(endpoint, "/v1/chat/completions"), body, deadline.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token).ConfigureAwait(false);
        var choice = json.RootElement.GetProperty("choices")[0];
        if (choice.GetProperty("finish_reason").GetString() != "stop") return null;
        var answer = choice.GetProperty("message").GetProperty("content").GetString();
        if (!TryReadPlan(answer, out var plan)) return null;
        if (!available.Contains(ActionName(plan.First), StringComparer.Ordinal)
            || !available.Contains(ActionName(plan.Second), StringComparer.Ordinal)) return null;
        return plan;
    }

    internal static bool TryReadPlan(string? answer, out GameDojoPlan plan)
    {
        plan = default;
        if (string.IsNullOrWhiteSpace(answer) || answer.Length > 512) return false;
        try
        {
            using var json = JsonDocument.Parse(answer);
            var value = json.RootElement;
            if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 2
                || !ReadMove(value, "first", out var first) || !ReadMove(value, "second", out var second))
                return false;
            plan = new(first, second);
            return true;
        }
        catch (JsonException) { return false; }

        static bool ReadMove(JsonElement value, string key, out GameDojoAction move)
        {
            move = default;
            if (!value.TryGetProperty(key, out var member) || member.ValueKind != JsonValueKind.String
                || member.GetString() is not { } name) return false;
            if (name == "risk_fire") { move = GameDojoAction.RiskFire; return true; }
            return (name == "fire" || Moves.Contains(name, StringComparer.Ordinal))
                && Enum.TryParse(name, ignoreCase: true, out move);
        }
    }

    private static string ActionName(GameDojoAction action) => action == GameDojoAction.RiskFire
        ? "risk_fire" : action.ToString().ToLowerInvariant();

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try { await _runtime.RetireArcadeVisionAsync().ConfigureAwait(false); }
        finally { _runtime.Dispose(); _client.Dispose(); }
    }
}
