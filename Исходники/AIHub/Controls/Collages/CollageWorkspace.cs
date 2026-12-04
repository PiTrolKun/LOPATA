using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.Collages;
using AIHub.Services.ProfessionalImages;
using Button = System.Windows.Controls.Button;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.Collages;

internal sealed class CollageWorkspace : UserControl, IDisposable
{
    private readonly Func<string, string> _localize;
    private readonly Func<string?> _author;
    private readonly CollageDocument _document = new();
    private readonly ImageUtilityProcessor _processor = new();
    private readonly CancellationTokenSource _lifetime = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
    private readonly CollageSurface _surface;
    private readonly StackPanel _files = new();
    private readonly WrapPanel _transforms = new();
    private readonly TextBlock _status = MusicWishUi.Text(""), _dimensions = MusicWishUi.Text("");
    private readonly Button _free, _card, _save, _exportSize, _editText, _removeItem, _flipHorizontal, _flipVertical;
    private readonly Slider _angle;
    private readonly TextBlock _angleValue;
    private int? _freeExportLongEdge;
    private bool _busy, _disposed;

    internal CollageWorkspace(Func<string, string> localize, Func<string?> author)
    {
        _localize = localize;
        _author = author;
        AutomationProperties.SetAutomationId(this, "Collage.Page");
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative) });
        _surface = new CollageSurface(_document);
        AutomationProperties.SetName(_surface, T("Canvas"));
        _surface.SelectionChanged += Refresh;
        _surface.DeleteRequested += RemoveElement;
        _surface.EditTextRequested += EditText;

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(278), MinWidth = 210 });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        root.ColumnDefinitions.Add(new ColumnDefinition());

        var sidebar = new DockPanel();
        var heading = MusicWishUi.Text(T("Title"), true);
        DockPanel.SetDock(heading, Dock.Top); sidebar.Children.Add(heading);
        var modes = new WrapPanel { Margin = new Thickness(0, 4, 0, 8) };
        _free = Action("Free", () => ChangeMode(false));
        _card = Action("Card", () => ChangeMode(true));
        modes.Children.Add(_free); modes.Children.Add(_card);
        DockPanel.SetDock(modes, Dock.Top); sidebar.Children.Add(modes);
        var add = Action("AddFiles", () => _ = RunAsync(ImportAsync));
        DockPanel.SetDock(add, Dock.Top); sidebar.Children.Add(add);
        var files = new ScrollViewer { Content = _files, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 6, 0, 0) };
        AutomationProperties.SetAutomationId(files, "Collage.Files");
        sidebar.Children.Add(files);
        root.Children.Add(sidebar);

        var work = new DockPanel();
        Grid.SetColumn(work, 2); root.Children.Add(work);
        var actions = new DockPanel();
        _save = Action("Save", () => _ = RunAsync(ExportAsync));
        _save.SetResourceReference(StyleProperty, "SettingsPrimaryActionStyle");
        DockPanel.SetDock(_save, Dock.Right); actions.Children.Add(_save);
        _dimensions.VerticalAlignment = VerticalAlignment.Center;
        _dimensions.Margin = new Thickness(8, 0, 12, 0);
        DockPanel.SetDock(_dimensions, Dock.Right); actions.Children.Add(_dimensions);
        AutomationProperties.SetAutomationId(_dimensions, "Collage.Dimensions");
        _exportSize = Action("ExportSizeButton", EditExportSize);
        DockPanel.SetDock(_exportSize, Dock.Right); actions.Children.Add(_exportSize);
        actions.Children.Add(_transforms);
        DockPanel.SetDock(actions, Dock.Top); work.Children.Add(actions);

        _transforms.Children.Add(Action("AddText", AddText));
        _editText = Action("EditText", EditText);
        _transforms.Children.Add(_editText);
        _flipHorizontal = Action("FlipHorizontal", () => Flip(horizontal: true));
        _flipVertical = Action("FlipVertical", () => Flip(horizontal: false));
        _transforms.Children.Add(_flipHorizontal); _transforms.Children.Add(_flipVertical);
        _removeItem = Action("RemoveElement", RemoveElement);
        _transforms.Children.Add(_removeItem);
        var rotation = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 0, 0) };
        var angleLabel = MusicWishUi.Text(T("Angle"));
        angleLabel.VerticalAlignment = VerticalAlignment.Center;
        _angle = new Slider { Minimum = -180, Maximum = 180, SmallChange = 1, LargeChange = 15,
            TickFrequency = 1, IsSnapToTickEnabled = true, Width = 104, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(_angle, "Collage.Angle");
        AutomationProperties.SetName(_angle, T("Angle"));
        _angleValue = MusicWishUi.Text(""); _angleValue.Width = 38; _angleValue.VerticalAlignment = VerticalAlignment.Center;
        _angle.ValueChanged += (_, _) =>
        {
            if (_surface.Selected is not { } item) return;
            item.Angle = _angle.Value;
            _angleValue.Text = item.Angle.ToString("0", CultureInfo.CurrentCulture) + "°";
            _surface.InvalidateVisual();
        };
        rotation.Children.Add(angleLabel); rotation.Children.Add(_angle); rotation.Children.Add(_angleValue);
        _transforms.Children.Add(rotation);

        _status.Margin = new Thickness(0, 3, 0, 0);
        AutomationProperties.SetAutomationId(_status, "Collage.Status");
        DockPanel.SetDock(_status, Dock.Bottom); work.Children.Add(_status);
        work.Children.Add(_surface);
        Content = root;
        RenderFiles();
        Refresh();
    }

    private string T(string key) => _localize("Collage." + key);
    private int? ExportLongEdge => _document.CardMode ? null : _freeExportLongEdge;

    private Button Action(string key, Action action, string? content = null, string? id = null)
    {
        var button = MusicWishUi.Button(content ?? T(key), id ?? "Collage." + key, action);
        AutomationProperties.SetName(button, T(key));
        if (content is not null) button.ToolTip = T(key);
        return button;
    }

    private void ChangeMode(bool card)
    {
        if (_document.CardMode == card) return;
        _document.CardMode = card;
        _status.Text = "";
        RenderFiles();
        _surface.Select(null);
    }

    private void Refresh()
    {
        _free.SetResourceReference(StyleProperty, _document.CardMode ? "SettingsActionButtonStyle" : "SettingsPrimaryActionStyle");
        _card.SetResourceReference(StyleProperty, _document.CardMode ? "SettingsPrimaryActionStyle" : "SettingsActionButtonStyle");
        AutomationProperties.SetHelpText(_surface, T(_document.CardMode ? "CardHelp" : "FreeHelp"));
        _surface.ToolTip = T(_document.CardMode ? "CardHelp" : "FreeHelp");
        _transforms.Visibility = _document.CardMode ? Visibility.Collapsed : Visibility.Visible;
        _exportSize.Visibility = _transforms.Visibility;
        var item = _surface.Selected;
        _removeItem.IsEnabled = _angle.IsEnabled = item is not null;
        _editText.IsEnabled = item is { Image: null };
        _flipHorizontal.IsEnabled = _flipVertical.IsEnabled = item?.Image is not null;
        _angle.Value = item?.Angle ?? 0;
        _angleValue.Text = item is null ? "" : item.Angle.ToString("0", CultureInfo.CurrentCulture) + "°";
        var size = CollageDocument.ExportSize(_document.Bounds.Size, ExportLongEdge);
        _dimensions.Text = string.Format(CultureInfo.CurrentCulture, T("Dimensions"), size.Width, size.Height);
        _save.IsEnabled = _document.HasArtwork;
        _surface.InvalidateVisual();
    }

    private void RenderFiles()
    {
        _files.Children.Clear();
        for (var index = 0; index < _document.Images.Count; index++)
        {
            var source = _document.Images[index];
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var remove = Action("RemoveFile", () => DeleteFile(source), "×", "Collage.File.Remove." + index);
            DockPanel.SetDock(remove, Dock.Right); row.Children.Add(remove);
            if (!_document.CardMode)
            {
                var place = Action("PlaceFile", () => _surface.Select(_document.Place(source)), "→", "Collage.File.Place." + index);
                DockPanel.SetDock(place, Dock.Right); row.Children.Add(place);
            }
            var thumbnail = new Image { Source = source.Pixels, Width = 42, Height = 38, Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 2, 6, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(thumbnail, Dock.Left); row.Children.Add(thumbnail);
            var content = new StackPanel();
            var name = Path.GetFileName(source.Path);
            var label = MusicWishUi.Text(name);
            label.TextWrapping = TextWrapping.NoWrap;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.ToolTip = name;
            content.Children.Add(label);
            if (_document.CardMode)
            {
                var caption = new ExampleTextInput(T("Caption"), T("Caption"), "Collage.File.Caption." + index);
                caption.Input.Text = source.Caption;
                caption.Input.TextChanged += (_, _) => { source.Caption = caption.Input.Text; _surface.InvalidateVisual(); };
                content.Children.Add(caption);
            }
            row.Children.Add(content);
            _files.Children.Add(row);
        }
        if (_document.Images.Count == 0) _files.Children.Add(MusicWishUi.Text(T("NoFiles")));
    }

    private void DeleteFile(CollageImage image)
    {
        _document.Images.Remove(image);
        RenderFiles();
        Refresh();
    }

    private void AddText()
    {
        if (EditTextDrawing("") is { } text) _surface.Select(_document.AddText(text));
    }

    private void EditText()
    {
        if (_surface.Selected is not { Image: null } item || EditTextDrawing(item.Text) is not { } text) return;
        item.Text = text;
        _surface.InvalidateVisual();
    }

    private string? EditTextDrawing(string initial)
    {
        var dialog = new Window { Owner = Window.GetWindow(this) };
        MusicWishUi.PrepareWindow(dialog, T("Text"), "Collage.TextDialog", 480);
        dialog.Height = 300; dialog.MinHeight = 250;
        var input = new TextBox { Text = initial, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetAutomationId(input, "Collage.Text");
        AutomationProperties.SetName(input, T("Text"));
        var panel = new DockPanel { Margin = new Thickness(12) };
        var footer = MusicWishUi.Footer(_localize, () => { if (!string.IsNullOrWhiteSpace(input.Text)) dialog.DialogResult = true; },
            () => dialog.DialogResult = false);
        DockPanel.SetDock(footer, Dock.Bottom); panel.Children.Add(footer); panel.Children.Add(input);
        dialog.Content = panel;
        dialog.Loaded += (_, _) => input.Focus();
        return dialog.ShowDialog() == true ? input.Text.Trim() : null;
    }

    private void Flip(bool horizontal)
    {
        if (_surface.Selected is not { Image: not null } image) return;
        if (horizontal) image.FlipHorizontal = !image.FlipHorizontal;
        else image.FlipVertical = !image.FlipVertical;
        _surface.InvalidateVisual();
    }

    private void RemoveElement()
    {
        if (_surface.Selected is not { } item) return;
        _document.Elements.Remove(item);
        _surface.Select(null);
    }

    private async Task ImportAsync(CancellationToken token)
    {
        var filter = await ProfessionalImageImport.FilterAsync(T("ImageFiles"), _processor, token);
        token.ThrowIfCancellationRequested();
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter + "|" + T("AllFiles") + "|*.*", Multiselect = true, CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var failures = new List<string>();
        foreach (var path in dialog.FileNames)
        {
            token.ThrowIfCancellationRequested();
            _status.Text = string.Format(T("Importing"), Path.GetFileName(path));
            try
            {
                var source = await Task.Run(() => CollageFiles.OpenAsync(path, _processor, token), token);
                token.ThrowIfCancellationRequested();
                _document.Images.Add(source);
            }
            catch (Exception error) when (Expected(error))
            {
                ComponentAuditFailures.Report(error);
                failures.Add(Path.GetFileName(path));
            }
        }
        RenderFiles();
        _status.Text = failures.Count == 0 ? "" : string.Format(T("ImportFailed"), string.Join(", ", failures));
    }

    private async Task ExportAsync(CancellationToken token)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "PNG (*.png)|*.png|JPEG (*.jpg, *.jpeg)|*.jpg;*.jpeg|WebP (*.webp)|*.webp",
            DefaultExt = ".png", AddExtension = true, FilterIndex = 1, OverwritePrompt = true, FileName = T("DefaultFile") };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var destination = Path.GetFullPath(dialog.FileName);
        var sources = _document.FreeImages.Concat(_document.CardImages).Concat(_document.Elements.Select(item => item.Image).OfType<CollageImage>());
        if (sources.Any(source => string.Equals(source.Path, destination, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Collage.ProtectSource");
        _status.Text = T("Saving");
        var image = CollageDrawing.Render(_document, ExportLongEdge);
        var facts = new OutputProvenance { Scenario = _document.CardMode ? "collage/character-card" : "collage/free",
            Author = ImageGenerationMetadata.Author(_author()), CreatedUtc = _document.CreatedUtc };
        await CollageFiles.WriteAsync(image, destination, facts, _processor, token);
        _status.Text = string.Format(T("Saved"), Path.GetFileName(destination));
    }

    private void EditExportSize()
    {
        var dialog = new CollageExportSizeWindow(_localize, _document.FreeBounds.Size, _freeExportLongEdge)
        {
            Owner = Window.GetWindow(this)
        };
        if (dialog.ShowDialog() != true) return;
        _freeExportLongEdge = dialog.LongEdge;
        Refresh();
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_busy || _disposed) return;
        _busy = true;
        ((Grid)Content).IsEnabled = false;
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException) { _status.Text = ""; }
        catch (Exception error) when (Expected(error))
        {
            ComponentAuditFailures.Report(error);
            var message = _localize(error.Message);
            _status.Text = message == error.Message ? T("FileError") : message;
        }
        finally
        {
            _busy = false;
            ((Grid)Content).IsEnabled = true;
            Refresh();
        }
    }

    private static bool Expected(Exception error) => error is IOException or UnauthorizedAccessException or ImageUtilityException
        or NotSupportedException or ArgumentException or InvalidOperationException;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
