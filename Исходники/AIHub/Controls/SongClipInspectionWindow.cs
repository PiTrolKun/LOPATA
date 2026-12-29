using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AIHub.Services;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;
using RichTextBox = System.Windows.Controls.RichTextBox;
using SaveFileDialog = Microsoft.Win32.SaveFileDialog;
using ScrollBar = System.Windows.Controls.Primitives.ScrollBar;
using ScrollEventHandler = System.Windows.Controls.Primitives.ScrollEventHandler;
using Part = AIHub.Services.SongClip.SongClipInspectionDocument.Part;

namespace AIHub.Controls;

// Modeless and deliberately isolated from all project and generation commands.
internal sealed class SongClipInspectionWindow : Window
{
    private readonly RichTextBox _reader = new()
    {
        IsReadOnly = true, IsUndoEnabled = false, IsDocumentEnabled = false, AllowDrop = false,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly TextBlock _frames = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 5, 0, 8) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 5, 0, 2) };
    private readonly Button _previous, _current, _next, _export;
    private readonly SongClipStore _store;
    private readonly Dictionary<int, Paragraph> _headings = [];
    private SongClipInspectionDocument _document;
    private int _shown, _live, _cursor;
    private bool _manual, _review;
    internal bool Script { get; }

    internal SongClipInspectionWindow(Window owner, SongClipInspectionDocument document, bool script, SongClipStore store)
    {
        Owner = owner;
        ShowInTaskbar = false;
        _store = store;
        _document = document;
        Script = script;
        var id = "SongClip.Inspect." + (script ? "Script" : "Story");
        MusicWishUi.PrepareWindow(this, L(script ? "Script" : "Story"), id, Math.Clamp(owner.ActualWidth * .30, 350, 750));
        MinWidth = 340;
        Height = Math.Clamp(owner.ActualHeight * .74, 360, 1100);
        if (PresentationSource.FromVisual(owner)?.CompositionTarget is { } target)
        {
            var origin = target.TransformFromDevice.Transform(owner.PointToScreen(new(0, 0)));
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = origin.X + owner.ActualWidth - Width - 12;
            Top = origin.Y + Math.Max(0, (owner.ActualHeight - Height) * .44);
        }
        var body = new DockPanel { Margin = new(12) };
        Content = body;
        var heading = MusicWishUi.Text($"{L("ReadOnly")}  ·  {document.Mode}", true);
        heading.TextWrapping = TextWrapping.Wrap;
        Add(heading, Dock.Top);
        var name = new TextBlock { Text = document.Title, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = document.Title };
        name.SetResourceReference(ForegroundProperty, "TextSecondaryBrush");
        Add(name, Dock.Top);
        AutomationProperties.SetAutomationId(_frames, id + ".Frames");
        Add(_frames, Dock.Top);
        var commands = new WrapPanel { Margin = new(0, 4, 0, 0) };
        _previous = Command("Previous", () => Jump(_cursor - 1), "‹");
        _current = Command("Live", () => { _manual = false; Jump(_live, false); });
        _next = Command("Next", () => Jump(_cursor + 1), "›");
        if (!script) _previous.Visibility = _current.Visibility = _next.Visibility = Visibility.Collapsed;
        _export = Command("Export", ChooseExport);
        Add(commands, Dock.Bottom);
        AutomationProperties.SetAutomationId(_status, id + ".Status");
        Add(_status, Dock.Bottom);
        _reader.SetResourceReference(FontSizeProperty, "UiBodyFontSize");
        _reader.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        _reader.SetResourceReference(BackgroundProperty, "InputBrush");
        _reader.SetResourceReference(BorderBrushProperty, "LineBrush");
        AutomationProperties.SetName(_reader, Title);
        AutomationProperties.SetAutomationId(_reader, id + ".Text");
        _reader.PreviewMouseWheel += (_, _) => _manual = true;
        _reader.PreviewTouchMove += (_, _) => _manual = true;
        _reader.PreviewMouseLeftButtonDown += (_, _) => _manual = true;
        _reader.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.PageDown or Key.PageUp or Key.Up or Key.Down or Key.Home or Key.End) _manual = true;
        };
        _reader.AddHandler(ScrollBar.ScrollEvent, new ScrollEventHandler((_, _) => _manual = true), true);
        body.Children.Add(_reader);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Loaded += (_, _) => Present(_document);

        void Add(UIElement element, Dock side)
        {
            DockPanel.SetDock(element, side);
            body.Children.Add(element);
        }
        Button Command(string key, Action action, string? symbol = null)
        {
            var button = MusicWishUi.Button(symbol ?? L(key), id + "." + key, action);
            button.Padding = new(8, 5, 8, 5);
            button.MinWidth = 30;
            button.ToolTip = L(key);
            AutomationProperties.SetName(button, L(key));
            commands.Children.Add(button);
            return button;
        }
    }

    private string L(string key) => _document.L(key);

    internal void Present(SongClipInspectionDocument document)
    {
        if (_document.AttemptId != document.AttemptId || _document.ProjectId != document.ProjectId) return;
        _document = document;
        _status.Text = document.Status;
        var offset = _reader.VerticalOffset;
        var body = new FlowDocument { PagePadding = new(8) };
        _headings.Clear();
        Paragraph Write(string text, bool heading = false)
        {
            var line = new Paragraph(new Run(text)) { Margin = new(0, heading ? 9 : 0, 0, 5) };
            if (heading) line.FontWeight = FontWeights.SemiBold;
            body.Blocks.Add(line);
            return line;
        }
        void WriteItem(SongClipInspectionDocument.Paragraph item)
        {
            if (item.Title.Length > 0) Write(item.Title, true);
            Write(item.Text);
        }
        if (Script)
        {
            if (document.Style.Length > 0) WriteItem(new(L("Style"), document.Style));
            if (document.Scenes.Length == 0) Write(L("Waiting"));
            foreach (var scene in document.Scenes)
            {
                var heading = Write(scene.Title, true);
                heading.FontSize = 17;
                heading.Padding = new(5);
                heading.BorderThickness = new(3, 0, 0, 0);
                _headings[scene.Index] = heading;
                foreach (var item in scene.Sections) WriteItem(item);
            }
        }
        else WriteItem(document.Story);
        _reader.Document = body;
        if (_manual || !Script)
        {
            _reader.ScrollToVerticalOffset(offset);
            Highlight();
        }
        else Jump(_shown, false);
        UpdateButtons();
    }

    internal void SetFrames(int shown, int live, bool review)
    {
        if ((_shown, _live, _review) == (shown, live, review)) return;
        var selectionChanged = review && (!_review || _shown != shown) || !review && _review;
        (_shown, _live, _review) = (shown, live, review);
        _frames.Text = $"{L("OnScreen")} · {shown}      {L("Rendering")} · {live}";
        if (Script && (selectionChanged || !_manual)) Jump(shown, false);
        Highlight();
        UpdateButtons();
    }

    private void Highlight()
    {
        foreach (var (index, line) in _headings)
        {
            if (index == _shown) line.SetResourceReference(Block.BackgroundProperty, "StepBadgeBrush");
            else line.ClearValue(Block.BackgroundProperty);
            if (index == _cursor) line.SetResourceReference(Block.BorderBrushProperty, "AccentBrush");
            else line.ClearValue(Block.BorderBrushProperty);
        }
    }

    private void UpdateButtons()
    {
        _previous.IsEnabled = _headings.ContainsKey(_cursor - 1);
        _current.IsEnabled = _headings.ContainsKey(_live);
        _next.IsEnabled = _headings.ContainsKey(_cursor + 1);
    }

    private void Jump(int index, bool manual = true)
    {
        if (!_headings.TryGetValue(index, out var line))
        {
            if (_cursor == 0 && _headings.Count > 0) _cursor = _headings.Keys.First();
            Highlight();
            return;
        }
        _manual = manual;
        _cursor = index;
        Highlight();
        UpdateButtons();
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsVisible || _cursor != index || _headings.GetValueOrDefault(index) != line) return;
            var bounds = line.ContentStart.GetCharacterRect(LogicalDirection.Forward);
            if (!bounds.IsEmpty) _reader.ScrollToVerticalOffset(Math.Max(0, _reader.VerticalOffset + bounds.Top - 12));
        }, DispatcherPriority.Loaded);
    }

    private void ChooseExport()
    {
        var menu = new ContextMenu { PlacementTarget = _export, Placement = PlacementMode.Bottom };
        Add("This", Script ? Part.Script : Part.Story);
        Add("Both", Part.Both);
        menu.IsOpen = true;
        void Add(string key, Part part)
        {
            var item = new MenuItem { Header = L(key) };
            AutomationProperties.SetAutomationId(item, "SongClip.Inspect.Export." + key);
            item.Click += async (_, _) => await ExportAsync(part);
            menu.Items.Add(item);
        }
    }

    private async Task ExportAsync(Part part)
    {
        var selected = _document;
        var picker = new SaveFileDialog { Filter = "Markdown|*.md", DefaultExt = ".md", AddExtension = true,
            FileName = "LOPATA-" + part + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".md" };
        try
        {
            if (picker.ShowDialog(this) != true) return;
            _export.IsEnabled = false;
            await selected.SaveAsync(_store, part, picker.FileName, ApplicationBackgroundOperations.ExitToken);
            _status.Text = _document.Status + " · " + L("Saved");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _status.Text = L("Failed") + " · " + error.Message; }
        finally { _export.IsEnabled = true; }
    }
}
