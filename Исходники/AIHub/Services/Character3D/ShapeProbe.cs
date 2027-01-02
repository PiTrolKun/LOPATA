using System.IO;
using System.Text.Json;
using System.Windows;

namespace AIHub.Services.Character3D;

internal static class ShapeProbe
{
    public const string Fixture = """{"template":"female","waist":-0.45,"tummy":1.8,"widthTolerance":0.001,"depthDelta":0.01,"shortenL":0.5,"minDrop":0.001}""";
    internal readonly record struct Measurements(double WaistBefore, double WaistAfter, double DepthBefore, double DepthAfter,
        int ClothVertices, double ClothDrop);

    public static Task VerifyAsync(string folder, CancellationToken token, Action<Measurements>? observed = null) =>
        VerifyViewportAsync(Fixture, token, (fixture, data) =>
        {
            double Size(string phase, string name)
            {
                var value = data.GetProperty(phase).GetProperty(name).GetDouble();
                return value is > 0 and < 10 ? value : throw new InvalidDataException("measurement");
            }
            var fabric = data.GetProperty("fabric");
            var measured = new Measurements(Size("a","waist"), Size("b","waist"), Size("a","depth"), Size("b","depth"),
                fabric.GetProperty("count").GetInt32(), -fabric.GetProperty("deltaZ").GetDouble());
            observed?.Invoke(measured);
            if (!fabric.GetProperty("cancelled").GetBoolean() || !fabric.GetProperty("stale").GetBoolean() ||
                !fabric.GetProperty("restored").GetBoolean() || measured.ClothVertices < 1000 ||
                measured.ClothDrop < fixture.GetProperty("minDrop").GetDouble() || measured.ClothDrop > .05)
                throw new InvalidDataException("fabric");
            if (!data.GetProperty("ok").GetBoolean() ||
                Math.Abs(measured.WaistAfter - measured.WaistBefore) > fixture.GetProperty("widthTolerance").GetDouble() ||
                measured.DepthAfter - measured.DepthBefore < fixture.GetProperty("depthDelta").GetDouble())
                throw new InvalidDataException("shape");
            var original = data.GetProperty("before");
            var changed = data.GetProperty("after");
            var cloth = changed.GetProperty("objects")[0].GetProperty("clothes").GetProperty("fabric");
            if (cloth.GetProperty("shortenL").GetDouble() != fixture.GetProperty("shortenL").GetDouble() ||
                cloth.GetProperty("save").GetProperty("chunks").GetArrayLength() == 0)
                throw new InvalidDataException("cloth");
            if (original.GetProperty("objects")[0].GetProperty("params").GetProperty("waist").GetDouble() != -.45 ||
                changed.GetProperty("objects")[0].GetProperty("params").GetProperty("tummy").GetDouble() != 1.8)
                throw new InvalidDataException("parameters");
            VerifyBranches(folder, original, changed);
        });

    internal static async Task VerifyViewportAsync(string json, CancellationToken token, Action<JsonElement, JsonElement> verify)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher ?? throw new InvalidOperationException("WPF");
        await dispatcher.InvokeAsync(() => RunAsync(json, token, verify), System.Windows.Threading.DispatcherPriority.Normal, token).Task.Unwrap();
    }

    private static async Task RunAsync(string json, CancellationToken token, Action<JsonElement, JsonElement> verify)
    {
        using var viewport = SceneViewports.Create();
        var window = new Window { Content = viewport.Surface, ShowActivated = false, ShowInTaskbar = false, Width = 840,
            Height = 620, Left = -16000, Top = -16000, WindowStyle = WindowStyle.None };
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fixture = JsonSerializer.Deserialize<JsonElement>(json);
        void Handle(JsonElement message)
        {
            if (done.Task.IsCompleted || token.IsCancellationRequested) return;
            try
            {
                if (message.GetProperty("v").GetInt32() != SceneViewports.Protocol) throw new InvalidDataException("protocol");
                if (message.GetProperty("op").GetString() == "hello")
                {
                    viewport.Send(new { id = message.GetProperty("id").GetInt32(), ok = true,
                        result = new { probe = fixture } });
                    return;
                }
                var data = message.GetProperty("data");
                if (message.GetProperty("op").GetString() != "probe") throw new InvalidDataException("shape");
                verify(fixture, data);
                done.TrySetResult();
            }
            catch (Exception ex) { done.TrySetException(ex); }
        }
        try
        {
            window.Show();
            await viewport.StartAsync(_ => null, Handle, () => done.TrySetException(new IOException("viewport")), token);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(60), token);
        }
        finally { window.Close(); }
    }

    internal static void VerifyBranches(string folder, JsonElement original, JsonElement changed)
    {
        var p = CharacterProject.Create("Проба 3D", "A", original);
        var first = p.Branch;
        var q = p.Apply(0,"fork","B").Apply(1,"edit","Depth",changed);
        var store = new SceneArchive(folder);
        var path = Path.Combine(folder,"Проверка 3D.lopata3d");
        store.Checkpoint(q);
        store.Save(q,path);
        var active = store.Open(path);
        if (!JsonElement.DeepEquals(active.Tip.Scene, changed) || store.Recover().Tip.Id != active.Tip.Id ||
            !JsonElement.DeepEquals(active.Apply(2,"switch",first).Tip.Scene, original))
            throw new InvalidDataException("branch");
        var third = active.Apply(2,"jump",p.Tip.Id).Apply(3,"edit","C",original);
        if (third.Branches.Count != 3 || third.Branches[active.Branch].Head != q.Tip.Id)
            throw new InvalidDataException("fork");
    }
}
