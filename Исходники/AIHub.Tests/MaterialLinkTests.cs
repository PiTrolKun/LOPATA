using System.Text.Json;
using System.IO;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Controls.MaterialLinks;
using AIHub.Services.MaterialLinks;

namespace AIHub.Tests;

[TestClass]
public sealed class MaterialLinkTests
{
    [TestMethod]
    [DataRow("https://vk.com/video-1_2", "VK Видео")]
    [DataRow("https://vkvideo.ru/video-1_2", "VK Видео")]
    [DataRow("https://vk.ru/wall-1_2", "ВКонтакте")]
    [DataRow("https://vk.com/community?w=wall-1_2", "ВКонтакте")]
    [DataRow("https://youtu.be/example", "YouTube")]
    [DataRow("https://m.youtube.com/watch?v=example", "YouTube")]
    [DataRow("https://www.bilibili.com/video/example", "Bilibili")]
    public void AlternateDomainsUseTheSameSiteLimit(string link, string site) =>
        Assert.AreEqual(site, MaterialLinkInput.Site(MaterialLinkInput.Parse(link)));

    [TestMethod]
    [DataRow("file:///C:/Windows/win.ini")]
    [DataRow("https://localhost/a")]
    [DataRow("http://127.0.0.1/a")]
    [DataRow("https://user:password@www.youtube.com/a")]
    [DataRow("https://www.youtube.com:81/a")]
    public void LinkInputRejectsLocalAndCredentialUrls(string link) =>
        Assert.ThrowsExactly<MaterialLinkException>(() => MaterialLinkInput.Parse(link));

    [TestMethod]
    public void MaximumUsesHighestResolutionAndExplicitSelectionDoesNotFallBack()
    {
        using var document = JsonDocument.Parse("""
            {
              "title": "Test",
              "formats": [
                {"format_id": "high", "ext": "mp4", "vcodec": "av1", "acodec": "none", "height": 1080, "fps": 60},
                {"format_id": "low", "ext": "mp4", "vcodec": "avc", "acodec": "aac", "height": 360, "abr": 129},
                {"format_id": "audio", "ext": "m4a", "vcodec": "none", "acodec": "aac", "abr": 120},
                {"format_id": "encrypted", "ext": "mp4", "has_drm": true, "vcodec": "av1", "height": 2160}
              ],
              "subtitles": {"ru": [{"ext": "vtt", "name": "Русский"}]},
              "automatic_captions": {"ru": [{"ext": "vtt", "name": "Русский"}]}
            }
            """);
        var info = MaterialLinkMetadata.Parse(document.RootElement);
        Assert.AreEqual("high", MaterialLinkMetadata.SelectFormat(info, new(MaterialKind.Video))!.Id);
        Assert.AreEqual("low", MaterialLinkMetadata.SelectFormat(info, new(MaterialKind.Video, "low"))!.Id);
        Assert.AreEqual("audio", MaterialLinkMetadata.SelectFormat(info, new(MaterialKind.Audio))!.Id);
        Assert.IsTrue(MaterialLinkMetadata.SelectCaption(info, new(MaterialKind.Text, Language: "ru", Automatic: true)).Automatic);
        var error = Assert.ThrowsExactly<MaterialLinkException>(() => MaterialLinkMetadata.SelectFormat(info, new(MaterialKind.Video, "encrypted")));
        Assert.AreEqual("FormatGone", error.Code);
    }

    [TestMethod]
    public void CaptionTextKeepsSpokenTextAndDropsCueMarkup()
    {
        var result = MaterialLinkDownload.CaptionText("WEBVTT\r\n\r\n00:01.100 --> 00:01.900\r\n<i>Привет</i> &amp; hello\r\n\r\nNOTE metadata\r\nIgnore this\r\n");
        Assert.AreEqual("Привет & hello", result);
    }

    [TestMethod]
    public void VkPostUsesAttachmentsFromTheRequestedPost()
    {
        const string page = """
            <meta property="og:title" content="Открытая запись">
            <div id="post-123_42">
              <div class="PostContentContainer__root" data-exec='{"PostContentContainer/init":{"item":{"text":"Текст записи","attachments":[{"type":"video","video":{"id":2,"owner_id":-1}},{"type":"clip","clip":{"id":4,"owner_id":3}}]}}}'></div>
              <a data-video="-1_2" href="/video-1_2?list=public123&amp;unrelated=value">Видео</a>
              <a data-video="-9_7" href="https://example.com/video-9_7">Сторонняя ссылка</a>
            </div>
            <div id="post-123_43"><a data-video="-1_8" href="/video-1_8">Соседняя запись</a></div>
            """;
        var post = MaterialLinkVkWall.Parse(page, "-123_42");
        CollectionAssert.AreEqual(new[] { "https://vk.ru/video-1_2?list=public123", "https://vk.ru/clip3_4" },
            post.Videos.Select(url => url.AbsoluteUri).ToArray());
        Assert.AreEqual("Текст записи", post.TextMaterial().PostText);
    }

    [TestMethod]
    public void HiddenVkPostReturnsTheAccessErrorBeforeLookingForMedia()
    {
        const string page = """
            <meta property="og:type" content="video"><meta property="og:url" content="https://vk.ru/video-1_2">
            <div class="message_page_body">Пользователь предпочёл скрыть эту страницу.</div>
            """;
        var error = Assert.ThrowsExactly<MaterialLinkException>(() => MaterialLinkVkWall.Parse(page, "-123_42"));
        Assert.AreEqual("PostHidden", error.Code);
    }

    [TestMethod]
    public Task EmptyQueueUsesTheWindowTheme() => ScenarioNavigationTests.Sta(() =>
    {
        using var lifetime = new CancellationTokenSource();
        var owner = new Window();
        owner.Resources["PanelBrush"] = new SolidColorBrush(Colors.MidnightBlue);
        new System.Windows.Interop.WindowInteropHelper(owner).EnsureHandle();
        var queue = new MaterialLinkQueue(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "queue.json"),
            lifetime.Token, (_, _) => throw new InvalidOperationException("No links in this test."));
        var window = new MaterialLinksWindow(owner, key => key, queue, _ => Task.CompletedTask);
        try
        {
            var list = ScenarioNavigationTests.LogicalDescendants(window).OfType<System.Windows.Controls.ListBox>()
                .Single(box => AutomationProperties.GetAutomationId(box) == "MaterialLinks.Queue");
            list.ApplyTemplate();
            var frame = (Border)list.Template.FindName("ListFrame", list);
            Assert.AreEqual(Colors.MidnightBlue, ((SolidColorBrush)frame.Background).Color);
            owner.Resources["PanelBrush"] = new SolidColorBrush(Colors.WhiteSmoke);
            Assert.AreEqual(Colors.WhiteSmoke, ((SolidColorBrush)frame.Background).Color);
        }
        finally { window.Close(); owner.Close(); }
    });

    [TestMethod]
    public async Task SiteLimitDoesNotBlockAnotherSiteAndPausedJobsPersist()
    {
        var directory = Directory.CreateTempSubdirectory("lopata-media-queue-");
        var path = Path.Combine(directory.FullName, "queue.json");
        using var lifetime = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var started = Channel.CreateUnbounded<Guid>();
        var queue = new MaterialLinkQueue(path, lifetime.Token, Inspect);
        try
        {
            queue.UpdateSettings(directory.FullName, "VK Видео", 1);
            var jobs = queue.Inspect(["https://vkvideo.ru/video-1_1", "https://vk.com/video-1_2", "https://youtu.be/example"]);
            var first = await started.Reader.ReadAsync(timeout.Token);
            var other = await started.Reader.ReadAsync(timeout.Token);
            CollectionAssert.AreEquivalent(new[] { jobs[0].Id, jobs[2].Id }, new[] { first, other });
            Assert.IsFalse(started.Reader.TryRead(out _));
            queue.Stop(jobs[0].Id, true);
            Assert.AreEqual(jobs[1].Id, await started.Reader.ReadAsync(timeout.Token));
            queue.Stop(jobs[1].Id, true);
            queue.Stop(jobs[2].Id, true);
            var restored = new MaterialLinkQueue(path, new CancellationToken(canceled: true), Inspect);
            Assert.AreEqual(1, restored.SiteLimit("VK Видео"));
            Assert.IsTrue(restored.Snapshot().Jobs.All(job => job.State == MaterialState.Paused));
        }
        finally
        {
            await lifetime.CancelAsync();
            if (File.Exists(path)) File.Delete(path);
            Directory.Delete(directory.FullName);
        }

        async Task<MaterialInfo> Inspect(MaterialJob job, CancellationToken token)
        {
            await started.Writer.WriteAsync(job.Id, token);
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("The verification job should be canceled.");
        }
    }
}
