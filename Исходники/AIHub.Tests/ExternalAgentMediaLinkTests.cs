using System.IO;
using System.Text.Json;
using AIHub.Services.ExternalAgents;
using AIHub.Services.MaterialLinks;

namespace AIHub.Tests;

[TestClass]
public sealed class ExternalAgentMediaLinkTests
{
    [TestMethod]
    public async Task PublicLinkActionsUseOneJobAndSaveTheRequestedMaterial()
    {
        var root = Directory.CreateTempSubdirectory("lopata-public-link-");
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new MaterialLinkQueue(Path.Combine(root.FullName, "queue.json"), lifetime.Token, async (_, token) =>
        {
            await release.Task.WaitAsync(token);
            return new("Test track", "Metadata only", 2, null, [], [], [], []) { ResolvedAt = DateTimeOffset.UtcNow };
        });
        JsonElement Call(string action, object data) => JsonSerializer.SerializeToElement(MaterialLinkAgent.Handle(queue,
            new("media_link_" + action, "material_links", "", Arguments: JsonSerializer.SerializeToElement(data))), AgentProtocol.Json);

        try
        {
            var id = Call("inspect", new { links = "https://example.org/sample" }).GetProperty("jobs")[0]
                .GetProperty("jobId").GetGuid();
            Assert.AreEqual("paused", Call("control", new { jobId = id, action = "pause" }).GetProperty("state").GetString());
            await ResumeAsync();
            Assert.AreEqual("canceled", Call("control", new { jobId = id, action = "cancel" }).GetProperty("state").GetString());
            await ResumeAsync();
            release.SetResult();
            var ready = await StateAsync("ready");
            Assert.IsTrue(ready.GetProperty("materials").GetProperty("metadata").GetBoolean());
            Call("start", new { jobId = id, materials = new[] { new { kind = "metadata" } }, folder = root.FullName });
            var done = await StateAsync("completed");
            Assert.AreEqual(id, done.GetProperty("jobId").GetGuid());
            var output = done.GetProperty("outputs").EnumerateArray().Single();
            Assert.AreEqual("metadata", output.GetProperty("kind").GetString());
            var file = new FileInfo(output.GetProperty("path").GetString()!);
            Assert.AreEqual(output.GetProperty("bytes").GetInt64(), file.Length);
            StringAssert.Contains(File.ReadAllText(file.FullName), "Test track");
            Assert.AreEqual(1, queue.Snapshot().Jobs.Length);

            async Task ResumeAsync()
            {
                while (true)
                {
                    lifetime.Token.ThrowIfCancellationRequested();
                    try { Call("control", new { jobId = id, action = "resume" }); return; }
                    catch (MaterialLinkException ex) when (ex.Code == "NotReady") { await Task.Delay(20, lifetime.Token); }
                }
            }

            async Task<JsonElement> StateAsync(string target)
            {
                while (true)
                {
                    var job = Call("status", new { jobId = id });
                    var state = job.GetProperty("state").GetString();
                    if (state == target) return job;
                    if (state == "failed") Assert.Fail(job.GetProperty("problem").ToString());
                    await Task.Delay(20, lifetime.Token);
                }
            }
        }
        finally
        {
            await lifetime.CancelAsync();
            root.Delete(true);
        }
    }
}
