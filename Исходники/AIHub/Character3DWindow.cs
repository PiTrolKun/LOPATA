using AIHub.Services;
using AIHub.Services.Character3D;
using System.IO;
using System.Text.Json;
using System.Windows;
using MessageBox = System.Windows.MessageBox;
using W = System.Windows.Controls;

namespace AIHub;

internal sealed partial class Character3DWindow : Window
{
    internal static string Home => Path.Combine(AppDataPaths.BaseDirectory, "Character3D");
    private readonly CancellationTokenSource _life = new();
    private readonly SemaphoreSlim _channel = new(1,1);
    private readonly bool _english = LocalizationService.ForCurrentInterface().CurrentLanguageCode == "en";
    private readonly HashSet<int> _received = [];
    private readonly HashSet<string> _allowed = [];
    private readonly string _draftId = CharacterProject.Key();
    private SceneArchive _store;
    private CharacterProject? _project;
    private ISceneViewport? _viewport;
    private CancellationTokenSource? _work;
    private string? _file;
    private bool _ready, _closed, _starting, _cancelPending;
    private string T(string ru, string en) => _english ? en : ru;
    private bool Dark => TryFindResource("WindowBackgroundBrush") is not System.Windows.Media.SolidColorBrush brush || brush.Color.R < 128;
    private readonly Func<ISceneViewport> _createViewport;
    internal Character3DWindow() : this(() => SceneViewports.Create()) { }
    internal Character3DWindow(Func<ISceneViewport> createViewport)
    {
        _createViewport = createViewport;
        _store = new(Path.Combine(Home, "Drafts", _draftId));
        Title = T("ЛОПАТА  ·  3D-конструктор", "LOPATA  ·  3D Character Studio");
        Width = Math.Min(1580, SystemParameters.WorkArea.Width * .96);
        Height = Math.Min(950, SystemParameters.WorkArea.Height * .96);
        MinWidth = 720; MinHeight = 510;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowState = WindowState.Maximized;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SourceInitialized += (_,_) => WindowTitleBarThemeService.Apply(this, Dark);
        Loaded += async (_,_) => await StartAsync();
        Deactivated += (_,_) => _viewport?.Send(new { type = "blur" });
        Closing += (_,args) =>
        {
            if (_starting || _work != null)
            {
                args.Cancel = true;
                if (MessageBox.Show(this, T("Остановить текущую задачу?", "Stop the current task?"), Title,
                    MessageBoxButton.YesNo) == MessageBoxResult.Yes) CancelFrame();
            }
        };
        Closed += (_,_) => { _closed = true; _life.Cancel(); _viewport?.Dispose(); };
    }
    private void CancelFrame()
    {
        if (_starting) _cancelPending = true;
        _work?.Cancel();
    }
    private void Failure(string? reason = null)
    {
        if (_closed) return;
        var retry = new W.Button { Content = T("Повторить запуск", "Restart viewport"), Padding = new Thickness(16,8,16,8) };
        retry.Click += async (_,_) => await StartAsync();
        var box = new W.StackPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        box.Children.Add(new W.TextBlock { Text = reason ?? T("Связь с холстом потеряна. Сохранённые правки доступны при повторном запуске.",
            "The viewport stopped. Restart to recover your edits."), TextWrapping = TextWrapping.Wrap, MaxWidth = 520, Margin = new Thickness(12),
            Foreground = Dark ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.Black });
        box.Children.Add(retry);
        Content = box;
    }
    private async Task StartAsync()
    {
        _viewport?.Dispose();
        _candidate = null;
        _ready = false;
        _received.Clear();
        var view = _viewport = _createViewport();
        Content = view.Surface;
        try
        {
            await view.StartAsync(key => _candidate is { } loading
                ? loading.Keys.Contains(key) ? File.OpenRead(loading.Store.PathFor(key)) : null
                : _allowed.Contains(key) ? File.OpenRead(_store.PathFor(key)) : null,
                m => Receive(view, m), () => { if (view == _viewport) Failure(); }, _life.Token);
            await Task.Delay(TimeSpan.FromSeconds(35), _life.Token);
            if (!_ready && view == _viewport) Failure();
        }
        catch (Exception ex) { if (!_closed && view == _viewport) Failure(ex.Message); }
    }

    private async void Receive(ISceneViewport source, JsonElement message)
    {
        if (_closed || source != _viewport) return;
        int id = 0;
        try
        {
            if (message.GetProperty("v").GetInt32() != SceneViewports.Protocol) throw new InvalidDataException("version");
            id = message.GetProperty("id").GetInt32();
            if (id < 1 || !_received.Add(id)) return;
            var op = message.GetProperty("op").GetString()!;
            var data = message.GetProperty("data");
            if (op == "cancel") { CancelFrame(); source.Send(new { id, ok = true }); return; }
            if (op is "render" or "drawing" or "hybrid" or "stylized")
            {
                if (_work != null || _starting || _switching || _candidate != null || !_ready || _project == null)
                    throw new InvalidOperationException("stale");
                _cancelPending = false;
                _starting = true;
                try
                {
                    var frame = await RunFrameAsync(op, _project, data);
                    if (!_closed && source == _viewport) source.Send(new { id, ok = true, result = frame });
                }
                finally { _starting = false; _cancelPending = false; }
                return;
            }
            await _channel.WaitAsync(_life.Token);
            try
            {
                if (source != _viewport || _closed) return;
                var result = await CallAsync(op, data);
                if (!_closed && source == _viewport)
                {
                    try { source.Send(new { id, ok = true, result }); }
                    catch
                    {
                        if (op == "open") _candidate = null;
                        throw;
                    }
                }
            }
            finally { _channel.Release(); }
        }
        catch (Exception ex)
        {
            if (_closed || source != _viewport) return;
            var error = ex switch
            {
                OperationCanceledException => T("Остановлено", "Stopped"),
                InvalidOperationException { Message: "stale" } => T("Версия изменилась. Повторите правку.", "Revision changed. Retry this edit."),
                InvalidDataException or JsonException or KeyNotFoundException or NullReferenceException or FormatException =>
                    T("Не удалось проверить данные. Исходная версия сохранена.", "Could not verify the data. Original version retained."),
                _ => ex.Message
            };
            source.Send(new { id, ok = false, error });
        }
    }

    private object Commit(CharacterProject project)
    {
        _store.Checkpoint(project);
        _project = project;
        return project.Presentation();
    }
    private async Task<object?> CallAsync(string op, JsonElement d)
    {
        if (op == "hello")
        {
            var features = d.GetProperty("features").EnumerateArray().Select(e => e.GetString()).ToArray();
            if (_ready || SceneViewports.Required.Except(features).Any()) throw new InvalidDataException("features");
            _ready = true;
            return new { english = _english, dark = Dark, version = ApplicationBuildVersion.Value, project = _project?.Presentation(), recent = Recent() };
        }
        if (!_ready) throw new InvalidDataException("hello");
        if (op == "finishOpen") return FinishOpen(d.GetProperty("accept").GetBoolean());
        if (_candidate is { } incoming)
        {
            if (op == "scene") return incoming.Project.Revisions[d.GetProperty("revision").GetString()!].Scene;
            if (op != "artist") throw new InvalidOperationException("stale");
        }
        if ((_starting || _work != null) && op is "open" or "new") throw new InvalidOperationException("stale");
        switch (op)
        {
            case "new":
            case "open":
                _switching = true;
                try { return op == "open" ? await OpenAsync(d) : await CreateDraftAsync(d); }
                finally { _switching = false; }
            case "recent": return Recent();
            case "import": return await ImportAsync(d.GetProperty("kind").GetString()!);
        }
        var p = _project ?? throw new InvalidDataException("project");
        switch (op)
        {
            case "sync": return p.Presentation();
            case "scene": return p.Revisions[d.GetProperty("revision").GetString()!].Scene;
            case "change":
                var next = p.Apply(d.GetProperty("sequence").GetInt64(), d.GetProperty("operation").GetString()!,
                    d.GetProperty("value").GetString()!, d.TryGetProperty("scene",out var scene) ? scene : null);
                if (SceneArchive.Resources(next).Any(k => !_allowed.Contains(k))) throw new InvalidDataException("asset");
                return Commit(next);
            case "artist": return (Owner as MainWindow)?.SceneComponents().ArtistPresent(Services.VisualScenario.VisualComponents.Realism) == true;
            case "save": return await SaveAsync(p, d.GetProperty("copy").GetBoolean());
            case "export": return await ExportAsync(p, d);

            case "reference":
                var source = p.Results.First(r => r.Asset == d.GetProperty("asset").GetString() &&
                    r.Revision == d.GetProperty("revision").GetString() &&
                    (!d.TryGetProperty("branch", out var fromBranch) || r.Branch == fromBranch.GetString()));
                return await Character3DTransfer.OpenReferenceAsync(this, _store, p, source, d.GetProperty("target").GetString()!);
            case "wardrobe":
                var result = Character3DTransfer.WardrobeSelection(p, d.GetProperty("asset").GetString()!,
                    d.GetProperty("revision").GetString()!, d.GetProperty("branch").GetString()!);
                return Character3DTransfer.OpenWardrobe(this, _store.PathFor(result.Asset), p.Name, p.Id, result.Revision);
            default: throw new InvalidDataException("command");
        }
    }
}
