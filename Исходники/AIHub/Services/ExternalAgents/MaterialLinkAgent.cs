using System.Text.Json;
using System.Text.Json.Serialization;
using AIHub.Services.MaterialLinks;

namespace AIHub.Services.ExternalAgents;

internal static class MaterialLinkAgent
{
    private static readonly JsonSerializerOptions SelectionJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    internal static object Handle(MaterialLinkQueue queue, AgentEnvironmentRequest request)
    {
        var args = request.Arguments ?? throw new ArgumentException("Expected arguments.");
        if (request.Action == "media_link_inspect")
            return new { jobs = queue.Inspect(args.GetProperty("links").GetString()!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Select(Result) };
        if (!Guid.TryParse(args.GetProperty("jobId").GetString(), out var id)) throw new ArgumentException("Invalid job ID.");
        return request.Action switch
        {
            "media_link_status" => Result(queue.Get(id)),
            "media_link_start" => Result(queue.Enqueue(id, args.GetProperty("materials").EnumerateArray().Select(Select).ToArray(),
                args.TryGetProperty("folder", out var folder) ? folder.GetString() : null)),
            "media_link_control" => Result(args.GetProperty("action").GetString() switch
            {
                "pause" => queue.Stop(id, true), "cancel" => queue.Stop(id, false), "resume" => queue.Retry(id),
                _ => throw new ArgumentException("Unknown link queue action.")
            }),
            _ => throw new ArgumentException("Unknown material link tool.")
        };
    }

    private static MaterialChoice Select(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("kind", out _))
            throw new ArgumentException("Each material needs a kind.");
        return item.Deserialize<MaterialChoice>(SelectionJson) ?? throw new ArgumentException("Invalid material.");
    }

    private static object Result(MaterialJob job) => new
    {
        jobId = job.Id, job.Site, state = job.State == MaterialState.WaitingForConsent ? "waiting_for_consent" : job.State.ToString().ToLowerInvariant(), job.Progress, job.Speed, job.Eta,
        job.Problem, job.Folder, job.AttachmentJobs,
        materials = job.Info is not { } info ? null : new
        {
            info.Title, info.Description, info.Duration, info.Chapters, info.Provider,
            video = info.Video.Select((format, index) => new { format, isDefault = index == 0 }),
            audio = info.Audio.Select((format, index) => new { format, isDefault = index == 0 }),
            subtitles = info.Captions.Select((track, index) => new { track, isDefault = index == 0 }),
            text = info.CanSaveText,
            cover = info.Cover is not null, metadata = true
        },
        outputs = job.Outputs.Select(output => new
        {
            kind = output.Choice.Kind.ToString().ToLowerInvariant(), output.Path, output.Bytes, output.FormatId,
            output.Width, output.Height, output.Fps, output.AudioKbps, output.Language, output.Provider
        })
    };
}
