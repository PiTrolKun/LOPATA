using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AIHub.Services.Character3D;

// Engine-neutral host boundary. Neither the saved scene nor the application commands depend on a browser.
internal interface ISceneViewport : IDisposable
{
    FrameworkElement Surface { get; }
    Task StartAsync(Func<string, Stream?> asset, Action<JsonElement> receive, Action failed, CancellationToken token);
    void Send(object message);
}

internal static class SceneViewports
{
    internal const int Protocol = 1;
    internal static readonly string[] Required = ["scene", "select", "transform", "capture", "cancel", "dispose"];
    internal static ISceneViewport Create(string engine = "three") => engine switch
    {
        "three" => new ThreeViewport(),
        _ => throw new NotSupportedException(engine)
    };
}

internal sealed class ThreeViewport : ISceneViewport
{
    private const string Origin = "https://character3d.lopata.invalid/";
    private readonly WebView2 _view = new();
    private bool _disposed;
    public FrameworkElement Surface => _view;
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _view.Dispose();
    }
    public void Send(object message)
    {
        if (!_disposed && _view.CoreWebView2 is { } core && core.Source == Origin)
            core.PostWebMessageAsJson(JsonSerializer.Serialize(message, SceneArchive.Json));
    }
    public async Task StartAsync(Func<string, Stream?> asset, Action<JsonElement> receive, Action failed, CancellationToken token)
    {
        using var audit = ComponentAudit.CaptureOperation();
        await ComponentLicenseGate.EnsureAsync(["viewer.webview2", "nuget.Microsoft.Web.WebView2",
            "character3d-threejs", "character3d-templates"], token);
        await WebView2ComponentAudit.VerifyAsync(token);
        var env = await NetworkWebViewTracking.CreateAsync(null, Path.Combine(AppDataPaths.BaseDirectory, "Character3D", "View"));
        token.ThrowIfCancellationRequested();
        await _view.EnsureCoreWebView2Async(env);
        token.ThrowIfCancellationRequested();
        var core = _view.CoreWebView2;
        var settings = core.Settings;
        settings.AreHostObjectsAllowed = settings.AreDevToolsEnabled = settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreDefaultContextMenusEnabled = settings.IsZoomControlEnabled = settings.IsStatusBarEnabled = false;
        settings.IsPasswordAutosaveEnabled = settings.IsGeneralAutofillEnabled = false;
        _view.AllowExternalDrop = false;
        core.PermissionRequested += (_,a) => a.State = CoreWebView2PermissionState.Deny;
        core.NewWindowRequested += (_,a) => a.Handled = true;
        core.DownloadStarting += (_,a) => a.Cancel = true;
        core.NavigationStarting += (_,a) => a.Cancel = a.Uri != Origin;
        core.FrameNavigationStarting += (_,a) => a.Cancel = true;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_,a) =>
        {
            var url = a.Request.Uri;
            var name = url.StartsWith(Origin, StringComparison.Ordinal) ? url[Origin.Length..] : "blocked";
            Stream? stream = null;
            var mime = "application/octet-stream";
            if (!_disposed && a.Request.Method == "GET")
            {
                if (name is "" or "fit.css" or "editor.css" or "editor.js")
                {
                    mime = name switch { "" => "text/html", "editor.css" or "fit.css" => "text/css", _ => "text/javascript" } + "; charset=utf-8";
                    stream = typeof(ThreeViewport).Assembly.GetManifestResourceStream("AIHub.Character3D." + (name == "" ? "index.html" : name));
                }
                else if (name.StartsWith("asset/", StringComparison.Ordinal) && SceneArchive.ValidAsset(name[6..]))
                {
                    mime = Path.GetExtension(name) switch { ".png" => "image/png", ".jpg" => "image/jpeg", ".webp" => "image/webp", _ => "model/gltf-binary" };
                    try { stream = asset(name[6..]); } catch (IOException) { }
                }
            }
            a.Response = stream == null ? env.CreateWebResourceResponse(Stream.Null, 403, "Blocked", "") :
                env.CreateWebResourceResponse(stream, 200, "OK", "Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nContent-Type: " + mime);
        };
        core.WebMessageReceived += (_,a) =>
        {
            if (_disposed || a.Source != Origin || core.Source != Origin) return;
            try
            {
                var raw = a.WebMessageAsJson;
                if (raw.Length > 96 * 1024 * 1024) throw new InvalidDataException();
                using var doc = JsonDocument.Parse(raw, new() { MaxDepth = 32 });
                receive(doc.RootElement.Clone());
            }
            catch (Exception e) when (e is JsonException or InvalidDataException) { failed(); }
        };
        core.ProcessFailed += (_,a) =>
        {
            if (!_disposed && a.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited
                or CoreWebView2ProcessFailedKind.BrowserProcessExited) failed();
        };
        core.NavigationCompleted += (_,a) => { if (!a.IsSuccess && !_disposed) failed(); };
        core.Navigate(Origin);
    }
}
