using AIHub.Services.Character3D;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class Character3DViewportTests
{
    private sealed class Probe : ISceneViewport
    {
        public FrameworkElement Surface { get; } = new System.Windows.Controls.Border();
        internal Action<JsonElement> Deliver = null!;
        internal bool Disposed;
        internal readonly List<JsonElement> Replies = [];
        public Task StartAsync(Func<string,Stream?> asset,Action<JsonElement> receive,Action failed,CancellationToken token)
        {
            Deliver=receive;
            return Task.CompletedTask;
        }
        public void Send(object message) => Replies.Add(JsonSerializer.SerializeToElement(message,SceneArchive.Json));
        public void Dispose() => Disposed=true;
        internal void Post(int id,string op,object data,int v=1) =>
            Deliver(JsonSerializer.SerializeToElement(new {v,id,op,data}));
        internal JsonElement Result()
        {
            var reply=Replies.Last();
            Assert.IsTrue(reply.GetProperty("ok").GetBoolean(),reply.GetRawText());
            return reply.GetProperty("result");
        }
    }

    [STATestMethod]
    public void SameHostRejectsIncompatibleProtocolHandlesUpdatesAndIgnoresLateMessages()
    {
        var adapter=new Probe();
        var dir=Directory.CreateTempSubdirectory("Lopata3D-");
        var window=new Character3DWindow(()=>adapter);
        try
        {
            typeof(Character3DWindow).GetField("_store",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!
                .SetValue(window,new SceneArchive(dir.FullName));
            window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert.AreSame(adapter.Surface,window.Content);
            adapter.Post(1,"hello",new {features=SceneViewports.Required},99);
            Assert.IsFalse(adapter.Replies.Last().GetProperty("ok").GetBoolean());
            adapter.Post(2,"hello",new {features=new[]{"scene"}});
            Assert.IsFalse(adapter.Replies.Last().GetProperty("ok").GetBoolean());
            adapter.Post(3,"hello",new {features=SceneViewports.Required});
            Assert.IsTrue(adapter.Result().TryGetProperty("version",out _));
            var scene=JsonSerializer.Deserialize<JsonElement>(Character3DProjectTests.Scene);
            adapter.Post(4,"new",new {name="Box",scene});
            var first=adapter.Result();
            adapter.Post(5,"change",new {sequence=0,operation="edit",value="Test",scene});
            var second=adapter.Result();
            Assert.AreEqual(first.GetProperty("id").GetString(),second.GetProperty("id").GetString());
            Assert.AreNotEqual(first.GetProperty("revision").GetString(),second.GetProperty("revision").GetString());
            var reopened=new SceneArchive(dir.FullName).Recover();
            Assert.AreEqual("RH metres +Z up -Y forward",reopened.Coordinates);
            Assert.AreEqual("a",reopened.Tip.Scene.GetProperty("objects")[0].GetProperty("id").GetString());
            Assert.AreEqual("[0,-4,1]",reopened.Tip.Scene.GetProperty("camera").GetProperty("position").GetRawText());
            adapter.Post(6,"cancel",new {});
            var count=adapter.Replies.Count;
            adapter.Post(6,"sync",new {});
            Assert.AreEqual(count,adapter.Replies.Count);
            window.Close();
            Assert.IsTrue(adapter.Disposed);
            adapter.Post(7,"sync",new {});
            Assert.AreEqual(count,adapter.Replies.Count);
        }
        finally
        {
            if(!adapter.Disposed)window.Close();
            dir.Delete(true);
        }
    }
}
