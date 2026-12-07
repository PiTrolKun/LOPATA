using System.Drawing;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace AIHub.Services.VideoEditor;

internal sealed record VideoWebGlPage(string ScriptResource, IReadOnlyDictionary<string, string> Files,
    IReadOnlyDictionary<string, string> Resources, string? RuntimeScript = null);

internal static class VideoWebGlRenderer
{
    private const string Origin = "https://lopata-video-render.invalid";
    private const string HtmlStart = """
        <!doctype html>
        <meta charset="utf-8">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; connect-src 'self'; img-src 'self' blob: data:; base-uri 'none'">
        <canvas></canvas>
        """;

    internal static Task<JsonElement> RunAsync(VideoWebGlPage page, string output, object input, int width, int height,
        int frames, TimeSpan timeout, string errorKey, Action<double> progress, CancellationToken token)
    {
        var result = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            _ = dispatcher.InvokeAsync(async () =>
            {
                try { result.TrySetResult(await RenderAsync(page, output, input, width, height, frames, timeout, errorKey, progress, token)); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { result.TrySetCanceled(token); }
                catch (Exception error) { result.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        }) { IsBackground = true, Name = "LOPATA Video WebGL" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    private static async Task<JsonElement> RenderAsync(VideoWebGlPage page, string output, object input, int width, int height,
        int frames, TimeSpan timeout, string errorKey, Action<double> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var owner = new HwndSource(new HwndSourceParameters("LOPATA video render")
        {
            Width = 1, Height = 1, WindowStyle = unchecked((int)0x80000000)
        });
        var environment = await AIHub.Services.NetworkWebViewTracking.CreateAsync(null, Path.Combine(VideoProjectStore.Root, "RenderBrowser"));
        token.ThrowIfCancellationRequested();
        var controller = await environment.CreateCoreWebView2ControllerAsync(owner.Handle);
        var responses = new List<FileStream>();
        try
        {
            controller.Bounds = new Rectangle(0, 0, width, height);
            controller.IsVisible = true;
            var web = controller.CoreWebView2;
            web.Settings.AreHostObjectsAllowed = false;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.AreDefaultContextMenusEnabled = false;
            web.NewWindowRequested += (_, eventArgs) => eventArgs.Handled = true;
            web.DownloadStarting += (_, eventArgs) => eventArgs.Cancel = true;
            web.PermissionRequested += (_, eventArgs) => eventArgs.State = CoreWebView2PermissionState.Deny;
            web.NavigationStarting += (_, eventArgs) => eventArgs.Cancel = eventArgs.Uri != Origin + "/";
            web.FrameNavigationStarting += (_, eventArgs) => eventArgs.Cancel = true;

            var assembly = typeof(VideoWebGlRenderer).Assembly;
            using var script = assembly.GetManifestResourceStream(page.ScriptResource)!;
            using var buffer = new MemoryStream();
            await script.CopyToAsync(buffer, token);
            var javascript = buffer.ToArray();
            var html = HtmlStart + (page.RuntimeScript is { } runtimeScript ? "<script src=\"" + runtimeScript + "\"></script>" : "")
                + "<script src=\"/render.js\"></script>";
            web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            web.WebResourceRequested += (_, args) =>
            {
                var uri = args.Request.Uri;
                var route = uri.StartsWith(Origin + "/", StringComparison.Ordinal) ? uri[Origin.Length..] : "";
                if (args.Request.Method != "GET")
                    args.Response = environment.CreateWebResourceResponse(Stream.Null, 405, "Method Not Allowed", "");
                else if (route == "/")
                    args.Response = Success(new MemoryStream(Encoding.UTF8.GetBytes(html), writable: false), "text/html; charset=utf-8");
                else if (route == "/render.js")
                    args.Response = Success(new MemoryStream(javascript, writable: false), "text/javascript");
                else if (page.Resources.TryGetValue(route, out var resource))
                    args.Response = Success(assembly.GetManifestResourceStream(resource)!, MimeType(route));
                else if (page.Files.TryGetValue(route, out var file))
                {
                    try
                    {
                        var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                        responses.Add(stream);
                        args.Response = Success(stream, MimeType(file));
                    }
                    catch (IOException) { args.Response = environment.CreateWebResourceResponse(Stream.Null, 404, "Not Found", ""); }
                }
                else args.Response = environment.CreateWebResourceResponse(Stream.Null, 403, "Forbidden", "");
            };
            CoreWebView2WebResourceResponse Success(Stream stream, string contentType) =>
                environment.CreateWebResourceResponse(stream, 200, "OK", "X-Content-Type-Options: nosniff\r\nCache-Control: no-store\r\nContent-Type: " + contentType);

            var finished = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            var nextFrame = 0;
            web.ProcessFailed += (_, args) => finished.TrySetException(new IOException(errorKey + ": " + args.ProcessFailedKind));
            web.NavigationCompleted += (_, args) =>
            {
                if (!args.IsSuccess) finished.TrySetException(new IOException(errorKey + ": " + args.WebErrorStatus));
            };
            web.WebMessageReceived += (sender, args) =>
            {
                if (args.Source != Origin + "/" || finished.Task.IsCompleted || token.IsCancellationRequested) return;
                try
                {
                    using var document = JsonDocument.Parse(args.WebMessageAsJson);
                    var message = document.RootElement;
                    if (message.TryGetProperty("error", out var error))
                        throw new IOException(errorKey + ": " + error.GetString());
                    if (message.TryGetProperty("ready", out _))
                        web.PostWebMessageAsJson(JsonSerializer.Serialize(input));
                    else if (message.TryGetProperty("index", out var index) && index.GetInt32() == nextFrame && nextFrame < frames)
                    {
                        var data = message.GetProperty("data").GetString();
                        if (data is null || data.Length > (long)width * height * 6 + 65536)
                            throw new IOException(errorKey);
                        File.WriteAllBytes(Path.Combine(output, $"frame-{nextFrame:D3}.png"), Convert.FromBase64String(data));
                        web.PostWebMessageAsJson(JsonSerializer.Serialize(nextFrame));
                        progress(++nextFrame / (double)frames);
                    }
                    else if (message.TryGetProperty("result", out var result) && nextFrame == frames)
                        finished.TrySetResult(result.Clone());
                    else throw new IOException(errorKey);
                }
                catch (Exception error) { finished.TrySetException(error); }
            };
            web.Navigate(Origin + "/");
            try { return await finished.Task.WaitAsync(timeout, token); }
            catch (TimeoutException error) { throw new IOException(errorKey + ": timeout", error); }
        }
        finally
        {
            try { controller.Close(); }
            finally { foreach (var response in responses) response.Dispose(); }
        }
    }

    private static string MimeType(string path) => Path.GetExtension(path) switch
    {
        ".js" => "text/javascript", ".wasm" => "application/wasm", ".png" => "image/png",
        ".glsl" => "text/plain; charset=utf-8", _ => "application/octet-stream"
    };
}
