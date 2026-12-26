using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIHub.Models;
using AIHub.Services.SongClip;

namespace AIHub.Services.VideoPreparation;

internal sealed record VideoH3Window(double ClipSeconds, int? AudioContextFrames = null);
internal sealed record VideoH3Item(string Id, string SceneId, string Prompt, double Seconds, long Seed, string[] Images, string[] Video, string[] Audio, string Operation)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VideoH3Window? Window { get; init; }
}
internal sealed record VideoH3Job(string ProjectId, string ArchivePath, string ModelsRoot, int Connections, VideoH3Settings Settings,
    VideoH3Item[] Items, VideoH3Run Run)
{
    public DateTimeOffset? ScheduledUtc { get; init; }
    public bool FinalizeOnly { get; init; }
    public string ModelId { get; init; } = VideoH3Catalog.ModelId;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MaintenanceComfy { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public VideoH3DenoProfile? Deno { get; init; }
    internal const string Kind = "video.h3.generate";
    internal string CompletionMessageKey => !Run.Complete ? "H3FragmentReady"
        : Settings.RunMode == "review" ? "H3FragmentsGenerated" : "H3Generated";
    internal static VideoH3Job Create(VideoPreparationProject project, string archive, string root, int connections,
        string modelId = VideoH3Catalog.ModelId, bool? maintenanceComfy = null)
    {
        var state = VideoH3WorkspaceState.Ensure(project, modelId); VideoH3WorkspaceState.Validate(state);
        var settings = VideoShots.Copy(state.Settings);
        var deno = VideoH3DenoProfile.FromSettings(settings);
        deno?.Apply(settings);
        if (modelId == VideoH3LiteCatalog.ModelId && settings.Upscale) throw new InvalidDataException("VideoPrep.H3LiteUpscaleUnavailable");
        if (settings.ClipSeconds < 5 || settings.ClipSeconds > 15) throw new InvalidDataException("VideoPrep.H3PassDuration");
        if (settings.Continuation is not ("auto" or "new" or "extend")) throw new InvalidDataException("VideoPrep.H3OperationUnavailable");
        if (settings.Attention != "pytorch" || settings.Spectrum || settings.Turbo != "off" || settings.ContentLoraFile.Length != 0)
            throw new InvalidDataException("VideoPrep.H3AccelerationUnavailable");
        var items = VideoH3WorkspacePlans.From(project).Select(plan =>
        {
            state.Plans.TryGetValue(plan.Shot.Id, out var edit);
            var prompt = edit?.Prompt ?? plan.Prompt;
            if (string.IsNullOrWhiteSpace(prompt)) throw new InvalidDataException("VideoPrep.H3PromptRequired");
            var ids = edit?.ReferenceIds ?? plan.Shot.ReferenceIds.Concat(string.IsNullOrEmpty(plan.Frame?.ImageId) ? [] : new[] { plan.Frame!.ImageId }).Distinct().ToList();
            var images = ids.Select(id => project.References?.Images.SingleOrDefault(i => i.Id == id)
                ?? throw new InvalidDataException("VideoPrep.MissingAttachment")).Select(image => VideoReferences.PathFor(project, image)).ToArray();
            if (images.Length > 4) throw new InvalidDataException("VideoPrep.H3ReferenceLimit");
            if (edit is { VideoReferenceRoles.Count: > 0 } or { AudioReferenceRoles.Count: > 0 }) throw new InvalidDataException("VideoPrep.H3MediaUnavailable");
            if (edit is { Operation: not ("auto" or "new" or "extend") }) throw new InvalidDataException("VideoPrep.H3OperationUnavailable");
            return new VideoH3Item(plan.Shot.Id, plan.Scene.Id, prompt, edit?.Seconds > 0 ? edit.Seconds : plan.Seconds,
                edit?.Seed ?? settings.Seed, images, [], [], edit?.Operation is { } op && op != "auto" ? op : settings.Continuation);
        }).ToArray();
        if (items.Length == 0) throw new InvalidDataException("VideoPrep.H3NoPlans");
        var total = items.Sum(i => i.Seconds);
        if (settings.TargetSeconds > 0) items = items.Select(i => i with { Seconds = i.Seconds / total * settings.TargetSeconds }).ToArray();
        return CreateForItems(project, archive, root, connections, modelId, settings, items, deno,
            maintenanceComfy ?? VideoH3RuntimeCatalog.UsesMaintenanceComfy);
    }

    internal static VideoH3Job CreateForItems(VideoPreparationProject project, string archive, string root,
        int connections, string modelId, VideoH3Settings settings, VideoH3Item[] items, VideoH3DenoProfile? deno = null,
        bool maintenanceComfy = false)
    {
        var state = VideoH3WorkspaceState.Ensure(project, modelId);
        // Shorts validate their public 9:16 preset first. Only the applied worker
        // settings use the 16-pixel grid of the higher-resolution first pass.
        if (deno is { Output: 0 })
        {
            var start = deno.Passes(settings)[0];
            settings.Width = start.Width;
            settings.Height = start.Height;
        }
        var hashSettings = VideoShots.Copy(settings); hashSettings.ExportName = ""; hashSettings.RetryCount = 3;
        var hashInput = new StringBuilder();
        if (modelId == VideoH3LiteCatalog.ModelId)
        {
            hashInput.Append(modelId);
            foreach (var id in new[] { "AIHub.VideoH3LiteManifest", "AIHub.VideoH3LiteSourceTree" })
            { using var resource = typeof(VideoH3Job).Assembly.GetManifestResourceStream(id)!; hashInput.Append(Convert.ToHexString(SHA256.HashData(resource))); }
        }
        int workerOffset = -1;
        foreach (var resource in new[] { "AIHub.VideoH3Manifest", "AIHub.VideoH3RuntimeManifest", "AIHub.H3Worker", "AIHub.H3Native", "AIHub.H3Memory", "AIHub.H3Assemble", "AIHub.H3RefinementCache" })
        {
            using var source = typeof(VideoH3Job).Assembly.GetManifestResourceStream(resource) ?? throw new InvalidDataException("VideoPrep.H3FilesRequired");
            if (resource == "AIHub.H3Worker") workerOffset = hashInput.Length;
            hashInput.Append(Convert.ToHexString(SHA256.HashData(source)));
        }
        if (deno is not null)
        {
            hashInput.Append(JsonSerializer.Serialize(deno));
            foreach (var adapter in H3MontageBinding.QualityAdapters(deno.Quality)) hashInput.Append(adapter.Sha256);
        }
        var components = hashInput.ToString();
        hashInput.Clear();
        if (maintenanceComfy)
        {
            using var source = typeof(VideoH3Job).Assembly.GetManifestResourceStream(VideoH3RuntimeCatalog.MaintenanceResource)!;
            hashInput.Append(Convert.ToHexString(SHA256.HashData(source)));
        }
        foreach (var item in items)
        {
            hashInput.Append(JsonSerializer.Serialize(item with { Images = [] }));
            foreach (var image in item.Images) { using var input = File.OpenRead(image); hashInput.Append(Convert.ToHexString(SHA256.HashData(input))); }
        }
        var inputs = hashInput.ToString();
        var adapterHash = deno is null ? null : VideoH3DenoProfile.Pin().Sha256;
        var hash = InputHash(adapterHash);
        var run = Match(adapterHash);
        VideoH3Run? Match(string? adapter)
        {
            var key = InputHash(adapter);
            var active = state.Runs.LastOrDefault(r => r.InputHash == key && !r.Complete);
            if (active is not null || !state.Runs.Any(r => !r.Complete) || items.Any(i => i.Window is not null)) return active;
            // 0.11.44 had no per-pass overrides. Accept its exact identity for unchanged plans only.
            const string priorWorker = "5651B99382EE2C89CD7E7E338C9BEA2D134CF69FF58654E16E1345A5DE6E5D5F";
            var previous = components.Remove(workerOffset, priorWorker.Length).Insert(workerOffset, priorWorker);
            var prior = InputHash(adapter, previous);
            return state.Runs.LastOrDefault(r => !r.Complete && r.InputHash == prior);
        }
        if (run is null && deno is not null
            && (deno.Quality & ~(DenoQuality.Primary | DenoQuality.Kandinsky)) == 0)
        {
            // Only a complete match to the historical inputs may resume 8+2+2.
            // The installed worker is always audited against the current assembly.
            if (deno.Turbo) hashSettings.Steps = VideoH3DenoProfile.LegacyTurboSteps;
            run = Match("92AB2DF083CBB0B482B91F210760D8E805B1C4BB2015E52FDA3837F1C6B54D7A");
            if (run is null && deno.Quality == DenoQuality.None)
            {
                run = Match("5830C2968186FAE717ACF647FD6CD1BD5FA200CEB0B885480AD4D91AE168C40E");
            }
            if (run is not null) settings.Steps = hashSettings.Steps;
        }
        if (run is null) { run = new() { InputHash = hash, GenerationSeconds = 0 }; state.Runs.Add(run); }
        return new(project.Id, archive, root, connections, settings, items, run)
        { ModelId = modelId, Deno = deno, MaintenanceComfy = maintenanceComfy };

        string InputHash(string? adapter, string? content = null)
        {
            var binding = JsonSerializer.Serialize(hashSettings) + (content ?? components) + adapter + inputs;
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(binding)));
        }
    }
}
