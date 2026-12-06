using System.IO;
using System.Text.Json;
using AIHub.Services.ExternalAgents;
using Lopata.Updates;

namespace AIHub.Services.MaterialLinks;

internal sealed class MaterialLinkQueue
{
    private const int GlobalLimit = 32;
    private const int InitialSiteLimit = 2;
    private const int QueueLimit = 500;
    private static readonly JsonSerializerOptions QueueJson = new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
    private readonly object _gate = new();
    private readonly CancellationToken _lifetime;
    private readonly string _path;
    private readonly Func<MaterialJob, CancellationToken, Task<MaterialInfo>> _inspect;
    private readonly Dictionary<Guid, CancellationTokenSource> _active = [];
    private MaterialQueueData _data;

    internal MaterialLinkQueue(CancellationToken lifetime) : this(
        Path.Combine(AppDataPaths.ProjectRoot is null ? AppDataPaths.BaseDirectory : AppDataPaths.RuntimeDirectory, "MaterialLinks", "queue.json"),
        lifetime, MaterialLinkProcess.InspectAsync) { }

    internal MaterialLinkQueue(string path, CancellationToken lifetime, Func<MaterialJob, CancellationToken, Task<MaterialInfo>> inspect)
    {
        _lifetime = lifetime;
        _path = path;
        _inspect = inspect;
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        _data = File.Exists(_path)
            ? JsonSerializer.Deserialize<MaterialQueueData>(File.ReadAllText(_path), QueueJson) ?? throw new InvalidDataException("Invalid material queue.")
            : new([], new(StringComparer.OrdinalIgnoreCase), downloads);
        _data = _data with { Jobs = _data.Jobs.Select(job =>
        {
            if (IsRunning(job.State)) job = job with { State = MaterialState.Paused };
            if (Uri.TryCreate(job.Url, UriKind.Absolute, out var url) && MaterialLinkVkWall.PostId(url) is not null)
                job = job with { Site = MaterialLinkVkWall.SiteName };
            return job;
        }).ToArray() };
    }

    internal MaterialQueueData Snapshot() { lock (_gate) return _data; }
    internal MaterialJob Get(Guid id) { lock (_gate) return Find(id); }
    internal int SiteLimit(string site) { lock (_gate) return Limit(site); }

    internal MaterialJob[] Inspect(IEnumerable<string> values)
    {
        var links = values.Select(MaterialLinkInput.Parse).Distinct().ToArray();
        if (links.Length == 0) throw new MaterialLinkException("InvalidLink", "Enter a public media link.");
        lock (_gate)
        {
            if (_data.Jobs.Length + links.Length > QueueLimit)
                throw new MaterialLinkException("QueueFull", "Clear finished entries before adding more links.");
            var jobs = links.Select(url => new MaterialJob(Guid.NewGuid(), url.AbsoluteUri, MaterialLinkInput.Site(url),
                MaterialState.Inspecting, _data.Folder)).ToArray();
            Save(_data with { Jobs = [.. _data.Jobs, .. jobs] });
            Schedule();
            return jobs;
        }
    }

    internal MaterialJob Enqueue(Guid id, MaterialChoice[] choices, string? folder = null)
    {
        lock (_gate)
        {
            var job = Find(id);
            if (job.Info is null || _active.ContainsKey(id) && job.State != MaterialState.Ready || IsRunning(job.State))
                throw new MaterialLinkException("NotReady", "Wait for the link to be checked before starting its download.");
            if (choices.Length is 0 or > 32 || choices.Distinct().Count() != choices.Length)
                throw new MaterialLinkException("Selection", "Choose between one and 32 different materials.");
            foreach (var choice in choices) Validate(job.Info, choice);
            var destination = folder is null ? job.Folder : MaterialLinkInput.Folder(folder);
            Save(WithJob(job with
            {
                State = MaterialState.Waiting, Choices = choices, Folder = destination, Problem = null,
                Outputs = job.Folder.Equals(destination, StringComparison.OrdinalIgnoreCase)
                    ? job.Outputs.Where(output => choices.Contains(output.Choice) && File.Exists(output.Path)).ToArray() : []
            }));
            Schedule();
            return Find(id);
        }
    }

    internal void UpdateSettings(string folder, string site, int limit)
    {
        if (limit is < 1 or > GlobalLimit) throw new MaterialLinkException("InvalidLimit", $"Use a site limit from 1 to {GlobalLimit}.");
        lock (_gate)
        {
            var limits = new Dictionary<string, int>(_data.Limits, StringComparer.OrdinalIgnoreCase) { [site] = limit };
            Save(_data with { Folder = MaterialLinkInput.Folder(folder), Limits = limits });
            Schedule();
        }
    }

    internal int EnqueueReady(string folder)
    {
        var destination = MaterialLinkInput.Folder(folder);
        lock (_gate)
        {
            var count = 0;
            var jobs = _data.Jobs.Select(job =>
            {
                if (job.State != MaterialState.Ready || job.Info is not { } info) return job;
                MaterialKind? kind = info.Video.Length != 0 ? MaterialKind.Video : info.Audio.Length != 0 ? MaterialKind.Audio : null;
                if (kind is null) return job;
                count++;
                return job with { State = MaterialState.Waiting, Folder = destination, Choices = [new(kind.Value)] };
            }).ToArray();
            if (count == 0) return 0;
            Save(_data with { Jobs = jobs });
            Schedule();
            return count;
        }
    }

    internal MaterialJob Stop(Guid id, bool pause)
    {
        CancellationTokenSource? active;
        MaterialJob stopped;
        lock (_gate)
        {
            var job = Find(id);
            if (!IsRunning(job.State)) return job;
            stopped = job with { State = pause ? MaterialState.Paused : MaterialState.Canceled, Speed = null, Eta = null };
            Save(WithJob(stopped));
            _active.TryGetValue(id, out active);
        }
        try { active?.Cancel(); } catch (ObjectDisposedException) { }
        return stopped;
    }

    internal MaterialJob Retry(Guid id)
    {
        lock (_gate)
        {
            var job = Find(id);
            if (job.State is not (MaterialState.Failed or MaterialState.Canceled or MaterialState.Paused)) return job;
            if (_active.ContainsKey(id)) throw new MaterialLinkException("NotReady", "Wait for the current process to stop before retrying.");
            Save(WithJob(job with { State = job.Choices.Length == 0 ? MaterialState.Inspecting : MaterialState.Waiting, Problem = null }));
            Schedule();
            return Find(id);
        }
    }

    internal void ClearFinished(bool failed)
    {
        lock (_gate) Save(_data with { Jobs = _data.Jobs.Where(job => _active.ContainsKey(job.Id) || (failed
            ? job.State is not (MaterialState.Failed or MaterialState.Canceled) : job.State != MaterialState.Completed)).ToArray() });
    }

    private void Schedule()
    {
        if (_lifetime.IsCancellationRequested) return;
        var siteCounts = _data.Jobs.Where(j => _active.ContainsKey(j.Id)).GroupBy(j => j.Site)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        foreach (var job in _data.Jobs.Where(job => job.State is MaterialState.Waiting or MaterialState.Inspecting))
        {
            if (_active.Count >= GlobalLimit) break;
            if (_active.ContainsKey(job.Id) || siteCounts.GetValueOrDefault(job.Site) >= Limit(job.Site)) continue;
            var stage = job.State == MaterialState.Waiting ? "download" : "inspect";
            var scope = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
            _active.Add(job.Id, scope);
            siteCounts[job.Site] = siteCounts.GetValueOrDefault(job.Site) + 1;
            _ = Task.Run(() => ExecuteAsync(job.Id, stage, scope));
        }
    }

    private async Task ExecuteAsync(Guid id, string stage, CancellationTokenSource scope)
    {
        var token = scope.Token;
        try
        {
            using var audit = ComponentAudit.CaptureOperation();
            var executionState = stage == "download" ? MaterialState.Downloading : MaterialState.Inspecting;
            AgentEnvironmentJobs.UserDecision.Value = waiting => CompleteSafely(id, current => current with
            { State = waiting ? MaterialState.WaitingForConsent : executionState });
            var job = Get(id);
            if (stage == "download")
            {
                if (!UpdateRunning(id, current => current with { State = MaterialState.Downloading })) return;
                job = Get(id);
            }
            if (job.State is MaterialState.Canceled or MaterialState.Paused) return;
            MaterialInfo info;
            if (stage == "inspect" && job.AttachmentUrl is null && MaterialLinkVkWall.PostId(MaterialLinkInput.Parse(job.Url)) is { } postId)
            {
                var post = await MaterialLinkVkWall.ReadAsync(postId, token);
                if (post.Videos.Length == 0) info = post.TextMaterial();
                else
                {
                    var expanded = AssignVkAttachments(id, post.Videos);
                    if (expanded is null) return;
                    job = expanded;
                    info = await _inspect(job, token);
                }
            }
            else info = stage == "download" && job.Info is { } available && available.IsFresh() ? available : await _inspect(job, token);
            if (!UpdateRunning(id, current => current with { Info = info, State = stage == "inspect" ? MaterialState.Ready : current.State })) return;
            if (stage == "inspect") return;

            for (var index = 0; index < job.Choices.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var choice = job.Choices[index];
                if (job.Outputs.Any(output => output.Choice == choice && File.Exists(output.Path))) continue;
                var completed = index;
                void Progress(double? part, double? speed, double? eta)
                {
                    lock (_gate)
                    {
                        var current = Find(id);
                        if (current.State != MaterialState.Downloading) return;
                        var fraction = part is double value ? (completed + value) / job.Choices.Length : (double?)null;
                        _data = WithJob(current with { Progress = fraction, Speed = speed, Eta = eta });
                    }
                }
                MaterialOutput output;
                try
                {
                    try { output = await MaterialLinkDownload.SaveAsync(job, info, choice, Progress, token); }
                    catch (MaterialLinkException error) when (error.Code == "StreamExpired")
                    {
                        info = await _inspect(job, token);
                        if (!UpdateRunning(id, current => current with { Info = info })) return;
                        output = await MaterialLinkDownload.SaveAsync(job, info, choice, Progress, token);
                    }
                }
                catch (MaterialLinkException error) when (error.Code is "Source" or "StreamExpired" && info.Provider != MaterialLinkCobalt.Name
                    && choice.Format is null && choice.Kind is MaterialKind.Video or MaterialKind.Audio && MaterialLinkCobalt.Supports(job))
                {
                    var alternate = await MaterialLinkCobalt.InspectAsync(job, token);
                    output = await MaterialLinkDownload.SaveAsync(job, alternate, choice, Progress, token);
                }
                lock (_gate)
                {
                    var current = Find(id);
                    Save(WithJob(current with { Outputs = [.. current.Outputs.Where(existing => existing.Choice != choice), output] }));
                }
            }
            UpdateRunning(id, current => current with { State = MaterialState.Completed, Progress = 1, Speed = null, Eta = null });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            CompleteSafely(id, current => current with { State = MaterialState.Paused, Speed = null, Eta = null });
        }
        catch (AgentConsentDeclinedException)
        {
            CompleteSafely(id, current => current with { State = MaterialState.Paused,
                Problem = new("Consent", stage, "Component terms were declined.") });
        }
        catch (Exception exception)
        {
            var problem = exception is MaterialLinkException material
                ? new MaterialProblem(material.Code, stage, material.Message)
                : new MaterialProblem("Failure", stage, exception.GetType().Name);
            OwnedProcessRegistry.Log("material_link_failed", "MaterialLinks", detail: $"{id:D} {stage} {problem.Code} {exception.GetType().Name}");
            CompleteSafely(id, current => current with { State = MaterialState.Failed, Problem = problem, Speed = null, Eta = null });
        }
        finally
        {
            AgentEnvironmentJobs.UserDecision.Value = null;
            lock (_gate)
            {
                _active.Remove(id);
                scope.Dispose();
                Schedule();
            }
        }
    }

    private bool UpdateRunning(Guid id, Func<MaterialJob, MaterialJob> change)
    {
        lock (_gate)
        {
            var current = Find(id);
            if (!IsRunning(current.State)) return false;
            Save(WithJob(change(current)));
            return true;
        }
    }

    private MaterialJob? AssignVkAttachments(Guid id, Uri[] videos)
    {
        lock (_gate)
        {
            var job = Find(id);
            if (job.State != MaterialState.Inspecting) return null;
            if (_data.Jobs.Length + videos.Length - 1 > QueueLimit)
                throw new MaterialLinkException("QueueFull", "Clear finished entries before adding this post's attachments.");
            var remaining = videos.Skip(1).Select(video => new MaterialJob(Guid.NewGuid(), job.Url, job.Site, MaterialState.Inspecting, job.Folder)
                { AttachmentUrl = video.AbsoluteUri }).ToArray();
            var first = job with { AttachmentUrl = videos[0].AbsoluteUri, AttachmentJobs = remaining.Select(other => other.Id).ToArray() };
            var updated = WithJob(first);
            Save(updated with { Jobs = [.. updated.Jobs, .. remaining] });
            Schedule();
            return first;
        }
    }

    private void CompleteSafely(Guid id, Func<MaterialJob, MaterialJob> change)
    {
        try { UpdateRunning(id, change); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            lock (_gate) _data = WithJob(change(Find(id)));
            OwnedProcessRegistry.Log("material_queue_write_failed", "MaterialLinks", detail: error.GetType().Name);
        }
    }

    private static void Validate(MaterialInfo info, MaterialChoice choice)
    {
        if (!Enum.IsDefined(choice.Kind)) throw new MaterialLinkException("Selection", "Unknown material type.");
        _ = MaterialLinkMetadata.SelectFormat(info, choice);
        if (choice.Kind == MaterialKind.Subtitles || choice.Kind == MaterialKind.Text && info.PostText is null)
            _ = MaterialLinkMetadata.SelectCaption(info, choice);
        if (choice.Kind == MaterialKind.Cover && info.Cover is null) throw new MaterialLinkException("FormatGone", "The source has no cover.");
    }

    private MaterialJob Find(Guid id) => _data.Jobs.FirstOrDefault(job => job.Id == id)
        ?? throw new MaterialLinkException("UnknownJob", "This link is no longer in the queue.");
    private int Limit(string site) => Math.Clamp(_data.Limits.GetValueOrDefault(site, InitialSiteLimit), 1, GlobalLimit);

    private static bool IsRunning(MaterialState state) => state is MaterialState.Downloading or MaterialState.Inspecting
        or MaterialState.Waiting or MaterialState.WaitingForConsent;

    private MaterialQueueData WithJob(MaterialJob job) => _data with { Jobs = _data.Jobs.Select(old => old.Id == job.Id ? job : old).ToArray() };

    private void Save(MaterialQueueData data)
    {
        SafeUpdatePath.RejectLinks(_path);
        RagBookPreparation.AtomicJson(_path, data);
        // The signed stream URLs stay in memory, and a long queue cannot retain unlimited extractor results.
        var jobs = data.Jobs.ToArray();
        int retained = 0;
        for (var index = jobs.Length - 1; index >= 0; index--)
        {
            var job = jobs[index];
            if (job.Info is not { ResolvedMetadata: { } metadata } info) continue;
            if (!info.IsFresh() || retained + metadata.Length > 32 * 1024 * 1024)
                jobs[index] = job with { Info = info with { ResolvedMetadata = null, ResolvedAt = default } };
            else retained += metadata.Length;
        }
        _data = data with { Jobs = jobs };
    }
}
