using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;
using AIHub.Services.VideoPreparation;
using Lopata.Updates;

namespace AIHub.Services.SongClip;

internal static partial class SongClipPortableCheckpoint
{
    private const string Format = "LOPATA.SongClip.Montage/1";

    private static JsonElement ReadWorkerJson(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        SongClipProjectArchive.CheckDocument(bytes);
        return JsonSerializer.Deserialize<JsonElement>(bytes, new JsonSerializerOptions { AllowDuplicateProperties = false });
    }

    // Only the canonical state written by the montage worker is portable. Hash its exact JSON
    // slices, including the worker's own float formatting and Unicode, without reserializing.
    private static string Digest(JsonElement value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value.GetRawText())));

    private static async Task<Dictionary<string, string>> CheckScenesAsync(SongClipStore store, SongClipAttempt attempt,
        SongClipMontagePlan plan, Payload payload, IReadOnlyDictionary<string, string> files, CancellationToken token)
    {
        var state = ReadWorkerJson(payload.State);
        var identity = state.GetProperty("identity");
        var requestHash = Digest(identity);
        var seed = payload.Seed;
        var inputHash = Digest(JsonSerializer.SerializeToElement(new { requestHash, seed }));
        if (state.GetPropertyCount() != 5 || state.GetProperty("format").GetString() != Format
            || state.GetProperty("seed").GetInt64() != seed || state.GetProperty("requestHash").GetString() != requestHash
            || state.GetProperty("inputHash").GetString() != inputHash
            || payload.Receipts.Length > plan.Shots.Length || payload.Receipts.Length != files.Count)
            throw Mismatch();

        var device = identity.GetProperty("settings").GetProperty("device").GetString();
        var duration = identity.GetProperty("duration").GetDouble();
        var prompts = identity.GetProperty("referencePromptSha256").Deserialize<string[]>() ?? throw Mismatch();
        if (device is not { Length: > 5 and <= 10 } || !device.StartsWith("cuda:", StringComparison.Ordinal)
            || !device[5..].All(char.IsAsciiDigit) || Math.Abs(duration - payload.Script.Analysis.DurationSeconds) > .00001
            || prompts.Length != plan.Shots.Length
            || prompts.Any(hash => hash is not { Length: 64 } || !hash.All(char.IsAsciiHexDigit)))
            throw Mismatch();
        var (expected, exact) = await WorkerIdentityAsync(store, attempt, plan, payload.Script, device, duration, prompts, token);
        if (!JsonElement.DeepEquals(identity, expected)) throw Mismatch();

        var shots = identity.GetProperty("montagePlan").GetProperty("shots");
        var previous = inputHash;
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < payload.Receipts.Length; ++i)
        {
            token.ThrowIfCancellationRequested();
            var name = $"{i + 1:D6}.mp4";
            if (!files.TryGetValue(name, out var path)) throw Mismatch();
            var piece = ReadWorkerJson(payload.Receipts[i]);
            var shot = exact.Shots[i];
            var startFrame = (int)Math.Round(shot.StartSeconds * 24);
            var outputFrames = (int)Math.Ceiling((shot.StartSeconds + shot.DurationSeconds) * 24 - 1e-7) - startFrame;
            var rawFrames = Math.Max(22, 5 + 17 * (int)Math.Ceiling((outputFrames - 5) / 17d));
            var committed = JsonSerializer.SerializeToElement(new
            {
                format = Format,
                inputHash,
                index = i + 1,
                startFrame,
                outputFrames,
                rawFrames,
                shotSha256 = Digest(shots[i]),
                seed = (seed + i) % (1L << 53),
                previousHash = previous
            });
            if (piece.GetPropertyCount() != 4 || !JsonElement.DeepEquals(piece.GetProperty("identity"), committed))
                throw Mismatch();
            CheckRoute(piece.GetProperty("route"), shot, attempt);
            var data = piece.GetProperty("data");
            var media = piece.GetProperty("media");
            var frame = SongClipDeno.Generation(attempt.Settings);
            if (media.GetPropertyCount() != 4 || media.GetProperty("frames").GetInt32() != outputFrames
                || media.GetProperty("fps").GetString() != "24/1" || media.GetProperty("width").GetInt32() != frame.Width
                || media.GetProperty("height").GetInt32() != frame.Height || data.GetPropertyCount() != 3
                || data.GetProperty("file").GetString() != "montage-clips/" + name) throw Mismatch();

            SafeUpdatePath.RejectLinks(path);
            await using var stream = File.OpenRead(path);
            if (stream.Length is < 12 or > (1L << 30) || stream.Length != data.GetProperty("size").GetInt64()) throw Mismatch();
            var header = new byte[12];
            await stream.ReadExactlyAsync(header, token);
            if (!header.AsSpan(4, 4).SequenceEqual("ftyp"u8)) throw Mismatch();
            stream.Position = 0;
            previous = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token));
            if (data.GetProperty("sha256").GetString() != previous) throw Mismatch();
            hashes.Add(name, previous);
        }
        // On resume the worker independently reproduces prompts and routes, verifies actual MP4
        // geometry and frame counts with its audited ffprobe, then commits only missing shots.
        return hashes;
    }

    private static void CheckRoute(JsonElement route, SongClipMontageShot shot, SongClipAttempt attempt)
    {
        if (route.GetProperty("index").GetInt32() != shot.Index
            || route.GetProperty("performerVisible").GetBoolean() != shot.PerformerVisible
            || route.GetProperty("transition").GetString() != shot.Transition
            || route.GetProperty("previousFrame").GetBoolean() != (shot.Transition != "fresh")
            || !route.GetProperty("referenceIndices").EnumerateArray().Select(i => i.GetInt32()).SequenceEqual(shot.ReferenceIndices)
            || route.GetPropertyCount() != (SongClipDeno.IsSituational(attempt) ? 10 : 8)
            || !route.TryGetProperty("description", out _) || !route.TryGetProperty("strategy", out _)
            || !route.TryGetProperty("identityProfile", out _)) throw Mismatch();
        if (SongClipDeno.IsSituational(attempt) && (shot.SceneAcceleration is not { } choice
            || !JsonElement.DeepEquals(route.GetProperty("sceneAcceleration"), JsonSerializer.SerializeToElement(choice))
            || route.GetProperty("codecOpsd").GetBoolean() != (choice.Turbo && shot.ReferenceIndices.Length >= 3
                && SongClipDenoCodecOpsd.IsSelected(attempt)))) throw Mismatch();
    }

    internal static async Task<(JsonElement Identity, SongClipMontagePlan Exact)> WorkerIdentityAsync(
        SongClipStore store, SongClipAttempt attempt, SongClipMontagePlan plan, SongClipApprovedScript script, string device,
        double duration, string[] promptHashes, CancellationToken token)
    {
        var cards = H3MontageRunner.BindingCards(attempt);
        var deno = SongClipDeno.Output(attempt.Settings);
        var request = new JsonObject
        {
            ["deno"] = new JsonObject { ["lipSync"] = SongClipDeno.LipSyncId(deno.LipSync!.Value) },
            ["pins"] = JsonSerializer.SerializeToNode(H3MontageRunner.RequestPins(attempt, cards, true)),
            ["ultraProfile"] = deno.UltraProfile
        };
        H3MontageRunner.BindDirection(request, attempt);
        var render = H3MontageRunner.PrepareRender(request, attempt, plan, script.ScoreBoard, script.Analysis);
        if (SongClipDeno.IsSituational(attempt)) render = SongClipSceneTurbo.Freeze(render);
        var exact = H3MontageRunner.ExactCut(request, render, script.Analysis, SongClipVisualProtocol.Source(attempt));
        SongClipUltraMotion.Bind(request, exact);
        request.Remove("deno");
        request.Remove("ultraProfile");
        request.Remove("vocalDirectionVersion");
        var adapters = H3MontageBinding.IdentityAdapters(attempt);
        string Adapter(string name) => adapters.Single(script => script.Path == name + ".py").Sha256.ToLowerInvariant();
        var references = new List<object>();
        foreach (var reference in SongClipReferences.For(attempt))
            references.Add(new
            {
                index = references.Count + 1,
                kind = reference.Kind,
                description = reference.Description,
                sha256 = await H3MontageBinding.HashAsync(store.Resolve(attempt.ProjectId, reference.File), token)
            });
        var names = VideoH3Profile.Models(false);
        var generation = SongClipDeno.Generation(attempt.Settings);
        var intermediate = deno.Quality.HasFlag(DenoQuality.Kandinsky)
            ? new SongClipDenoSettings(generation.Width, generation.Height) : SongClipDeno.Intermediate(attempt.Settings);
        var result = JsonSerializer.SerializeToNode(new
        {
            generationMode = SongClipModes.Montage,
            sourceRevision = H3MusicComponents.SourceRevision,
            anySongSourceRevision = H3MontageComponents.SourceRevision,
            sourceSha256 = H3MontageComponents.SourceTree.Where(file => file.Path is "__init__.py"
                or "director_parser.py" or "audio_preprocessor.py").ToDictionary(file => file.Path, file => file.Sha256.ToLowerInvariant()),
            songSha256 = await H3MontageBinding.HashAsync(store.Resolve(attempt.ProjectId, attempt.Song), token),
            references,
            montagePlan = exact,
            referencePromptSha256 = promptHashes,
            adapterSha256 = Adapter("song_clip_montage"),
            stateAdapterSha256 = Adapter("song_clip_montage_state"),
            mediaAdapterSha256 = Adapter("song_clip_montage_media"),
            motionAdapterSha256 = Adapter("song_clip_motion"),
            sharedStateSha256 = Adapter("song_clip_motion_state"),
            duration,
            framesPerSecond = 24,
            settings = new
            {
                modelId = H3MusicRunner.ModelId,
                model = names["Diffusion"],
                encoder = names["Encoder"],
                videoVae = names["VideoVae"],
                audioVae = names["AudioVae"],
                width = generation.Width,
                height = generation.Height,
                outputWidth = intermediate.Width,
                outputHeight = intermediate.Height,
                quality = attempt.Settings.Quality,
                steps = generation.Steps,
                seed = attempt.Settings.Seed,
                device,
                memoryMode = "auto",
                vramReserveGb = SongClipDeno.Accelerated(attempt) ? 4 : 2,
                clipSeconds = generation.ClipSeconds,
                halfTime = (bool?)null
            }
        })!.AsObject();
        foreach (var (name, value) in request) result.Add(name, value?.DeepClone());
        return (JsonSerializer.SerializeToElement(result), exact);
    }
}
