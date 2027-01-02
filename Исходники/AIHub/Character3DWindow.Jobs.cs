using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.Character3D;
using AIHub.Services.CharacterCards;
using AIHub.Services.VisualScenario;

namespace AIHub;

public partial class MainWindow
{
    internal VisualComponents SceneComponents() => new(_storageSettings, _appSettings.ModelDownloads.MaximumParallelConnections,
        new DelegateModelUsageGuard(IsManagedModelActive));

    private Task ResumeSceneJobAsync(BackgroundOperationState state, CancellationToken token)
    {
        var job = state.Input.Deserialize<SceneJob>() ?? throw new InvalidDataException("job");
        var window = OwnedWindows.OfType<Character3DWindow>().FirstOrDefault(w => w.HasDraft(job.Draft));
        if (window == null)
        {
            window = new Character3DWindow { Owner = this, Resources = Resources, FontFamily = FontFamily, Icon = Icon };
            window.LoadDraft(job);
            window.Show();
        }
        return window.ResumeAsync(job, state, token);
    }
}

internal sealed record SceneJob(string Id, string Kind, string Draft, string Project, string Branch, string Revision, int Seed)
{
    public string? RetryOf { get; init; }
}

internal sealed partial class Character3DWindow
{
    internal const string JobKind = "character_3d.frame";
    internal bool HasDraft(string id) => Path.GetFileName(Path.GetDirectoryName(_store.Recovery)) == id;
    internal void LoadDraft(SceneJob job)
    {
        if (!Guid.TryParseExact(job.Draft,"N",out _)) throw new InvalidDataException("draft");
        _store = new(Path.Combine(Drafts, job.Draft));
        _project = _store.Recover();
        _allowed.UnionWith(SceneArchive.Resources(_project));
    }
    private static string JobFolder(SceneJob job) => Guid.TryParseExact(job.Id,"N",out _) ?
        Path.Combine(Home, "Jobs", job.Id) : throw new InvalidDataException("job");

    private async Task<object> RunFrameAsync(string op, CharacterProject p, JsonElement d)
    {
        if (d.GetProperty("revision").GetString() != p.Tip.Id) throw new InvalidOperationException("stale");
        var job = new SceneJob(CharacterProject.Key(),op,Path.GetFileName(Path.GetDirectoryName(_store.Recovery))!,
            p.Id,p.Branch,p.Tip.Id,SceneRetry.NewSeed(p.Results,p.Tip.Id));
        var folder = JobFolder(job);
        Directory.CreateDirectory(folder);
        if (op != "render")
        {
            var prompt = d.GetProperty("prompt").GetString()!;
            if (prompt.Length is < 4 or > 4000) throw new InvalidDataException("prompt");
            await File.WriteAllTextAsync(Path.Combine(folder,"prompt.txt"),prompt);
            if (d.TryGetProperty("retry", out var retry))
            {
                SceneRetry.CopyInputs(_store, p.Results, p.Branch, p.Tip.Id, op, retry.GetString(), folder);
                job = job with { RetryOf = retry.GetString() };
            }
            else if(op=="drawing")
            {
                WritePng(Path.Combine(folder,"portrait.png"),Png(d.GetProperty("portrait")),p,"portrait");
                WritePng(Path.Combine(folder,"contour.png"),Png(d.GetProperty("contour")),p,"contour");
            }
            else
            {
                var source=p.Results.First(r=>r.Role=="render" && r.Revision==p.Tip.Id && r.Asset==d.GetProperty("asset").GetString());
                File.Copy(_store.PathFor(source.Asset),Path.Combine(folder,"source.png"));
                if(op=="hybrid")WritePng(Path.Combine(folder,"mask.png"),Png(d.GetProperty("mask")),p,"mask");
                else if (d.TryGetProperty("contour", out var contour))
                {
                    WritePng(Path.Combine(folder,"contour.png"),Png(contour),p,"contour");
                    if (d.TryGetProperty("angles", out var angles))
                        WritePng(Path.Combine(folder,"angles.png"),Png(angles),p,"angles");
                    if (d.TryGetProperty("appearance", out var appearance))
                        CardEngine.CopyAppearance(_store, p.Tip.Scene, appearance.GetString(), folder);
                    else if (d.TryGetProperty("portrait", out var portrait))
                        WritePng(Path.Combine(folder,"portrait.png"),Png(portrait),p,"portrait");
                }
            }
        }
        else await File.WriteAllTextAsync(Path.Combine(folder,"render.json"),d.GetProperty("frame").GetRawText());
        if (op == "stylized") ScenePoseJob.Stage(folder, p, d);
        if (_cancelPending) throw new OperationCanceledException();
        return await ExecuteAsync(job, null, _life.Token);
    }

    internal async Task ResumeAsync(SceneJob job, BackgroundOperationState state, CancellationToken token)
    {
        await _channel.WaitAsync(token);
        try { var snapshot = await ExecuteAsync(job,state,token); _viewport?.Send(new { type = "restored", result = snapshot }); }
        finally { _channel.Release(); }
    }

    private async Task<object> ExecuteAsync(SceneJob job, BackgroundOperationState? state, CancellationToken token)
    {
        var p = _project!;
        if (!HasDraft(job.Draft) || p.Id != job.Project || !p.Branches.TryGetValue(job.Branch, out var owner) ||
            !p.History(owner).Any(v => v.Id == job.Revision) || job.Kind is not ("render" or "drawing" or "hybrid" or "stylized")) throw new InvalidDataException("job");
        if (p.Results.Any(r => r.Snapshot?.Job == job.Id)) return p.Presentation();
        var folder = JobFolder(job);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token,_life.Token);
        _work = lifetime;
        var drawing = job.Kind != "render";
        var title = drawing ? T("3D · Рисунок по форме","3D · Draw from shape") : T("3D · Кадр Blender","3D · Blender render");
        void Report(string stage) => _viewport?.Send(new { type = "progress", stage });
        try
        {
            var key = await ApplicationBackgroundOperations.RunAsync(JobKind, title, p.Name, job, async ct =>
            {
                await ApplicationBackgroundOperations.RetireModelsAsync();
                var path = Path.Combine(folder,"render.png");
                if (drawing)
                {
                    var components = ((MainWindow)Owner).SceneComponents();
                    if (!components.ArtistPresent(VisualComponents.Realism))
                        throw new InvalidOperationException(T("Для отрисовки нужен установленный Realism Engine.", "Drawing requires Realism Engine."));
                    var engine = new CardEngine(components) { Standalone = true, ForceCpu = VisualAdvisor.RequiresCpuRecovery(state?.Detail) };
                    var refs = new CardDressReferences(Path.Combine(folder,"portrait.png"),Path.Combine(folder,"contour.png"),CardStyleSource.Sample);
                    var prefix = "";
                    void PoseStage(string stage)
                    {
                        prefix = stage switch
                        {
                            "analyze" => T("Gemma разбирает позу на эскизе…", "Gemma is reading the pose sketch…"),
                            "views" => T("Gemma сверяет ракурсы…", "Gemma is comparing the views…"),
                            "gemma" => T("Поза уточнена · Рисуем", "Pose clarified · Drawing"),
                            "unavailable" => T("Рисуем без Gemma · Модель недоступна", "Drawing without Gemma · Model unavailable"),
                            "geometry" => T("Рисуем по ракурсу из 3D", "Drawing with the 3D camera view"),
                            _ => T("Рисуем по эскизу без уточнений", "Drawing from the sketch alone")
                        };
                        Report(prefix);
                        prefix += " · ";
                    }
                    var progress = new Progress<int>(v => Report(prefix + v + "%"));
                    path = job.Kind=="drawing" ?
                        await engine.DressAsync(refs, await File.ReadAllTextAsync(Path.Combine(folder,"prompt.txt"),ct),
                            Path.Combine(folder,"session"), job.Seed,progress,ct) :
                        await engine.DrawFrameAsync(folder,job.Seed,job.Kind=="hybrid",progress,ct,PoseStage);
                }
                else if (!File.Exists(path))
                {
                    try
                    {
                        var frame = await File.ReadAllTextAsync(Path.Combine(folder,"render.json"),ct);
                        await Character3DRenderer.RenderAsync(frame,path,ct,new Progress<string>(Report));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    { throw new InvalidOperationException(Character3DRenderer.DescribeError(ex,_english),ex); }
                }
                else await Character3DRenderer.VerifyExistingAsync(await File.ReadAllTextAsync(Path.Combine(folder,"render.json"),ct),path,ct);
                ct.ThrowIfCancellationRequested();
                return _store.Add(await File.ReadAllBytesAsync(path,ct),".png");
            }, lifetime.Token, state, historyProjectName:p.Name);
            if (_project == null || _project.Id != job.Project || !HasDraft(job.Draft))
                throw new InvalidOperationException("stale");
            _allowed.Add(key);
            var inputs = new Dictionary<string,string>();
            foreach (var role in new[] {"portrait","contour","source","mask","angles"})
            {
                var image = Path.Combine(folder,role+".png");
                if (!File.Exists(image)) continue;
                var asset = _store.Add(await File.ReadAllBytesAsync(image),".png");
                inputs[role]=asset;
                _allowed.Add(asset);
            }
            if (job.Kind == "stylized" && CardEngine.AppearanceFile(folder) is { } original)
            {
                var asset = _store.Add(await File.ReadAllBytesAsync(original), Path.GetExtension(original));
                inputs["appearance"] = asset;
                _allowed.Add(asset);
            }
            // Read the submitted order and actual prompt. Never export private paths from the session.
            FrameSnapshot snapshot;
            if (drawing)
            {
                var request = ImageGenerationSessionStore.Load(Path.Combine(folder, "session")).Turns.Single().Request;
                var order = request.ReferenceImages.Select(path => Path.GetFileNameWithoutExtension(path)!).ToArray();
                if (!order.All(inputs.ContainsKey) || request.Seeds.Single() != job.Seed) throw new InvalidDataException("inputs");
                snapshot = new(job.Id, job.RetryOf, request.Width, request.Height, order, request.EngineSetId,
                    request.Metadata?.ArtistRevision, request.Prompt, null);
            }
            else
            {
                var proof = JsonSerializer.Deserialize<JsonElement>(PngTextMetadata.Read(_store.PathFor(key))["LOPATA_RENDER"]);
                snapshot = new(job.Id, null, proof.GetProperty("width").GetInt32(), proof.GetProperty("height").GetInt32(),
                    [], null, proof.GetProperty("version").GetString(), null, proof);
            }
            var item = new SceneResult(job.Branch,job.Revision,job.Kind,key,DateTimeOffset.UtcNow)
            {
                Snapshot=snapshot,
                Inputs=inputs, Prompt=drawing ? await File.ReadAllTextAsync(Path.Combine(folder,"prompt.txt")) : null,
                PoseAdvice = job.Kind == "stylized" ? ScenePoseJob.Completed(folder)?.Advice : null,
                Seed=drawing ? job.Seed : null, Renderer=drawing ? VisualComponents.Realism : "Blender 4.5.18 CPU",
                Samples=snapshot.Blender?.GetProperty("samples").GetInt32()
            };
            p = _project!;
            var results = p.Results.Any(r => r.Asset == key && r.Revision == job.Revision && r.Branch == job.Branch) ?
                p.Results : [.. p.Results,item];
            return Commit(p with { Results = results });
        }
        finally { _work = null; }
    }
}
