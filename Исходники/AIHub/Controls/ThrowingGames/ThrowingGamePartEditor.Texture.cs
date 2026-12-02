using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamePartEditor
{
    private readonly Func<string, string>? _resolveTexture;
    private readonly Dictionary<string, string> _textureImports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BitmapSource> _textureImages = new(StringComparer.Ordinal);
    private readonly ComboBox _textureMode = new();
    private readonly TextBlock _textureStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 3, 0, 0) };
    private Button _removeTexture = null!;
    private bool _updatingTexture;

    internal IReadOnlyDictionary<string, string> TextureImports => _textureImports;
    internal BitmapSource? PreviewTexture(string name) => GetTextureImage(name);

    internal void MarkTexturesSaved()
    {
        AcknowledgeSavedTextureResults();
        _textureImports.Clear();
    }

    private FrameworkElement MakeTexturePanel()
    {
        var panel = new StackPanel { Margin = new(0, 8, 0, 0) };
        panel.Children.Add(Note("Texture", heading: true));
        _removeTexture = Command("RemoveTexture", RemoveTexture);
        panel.Children.Add(Buttons(Command("LoadTexture", ChooseTexture), _removeTexture));
        var wrapped = new ComboBoxItem();
        var perFace = new ComboBoxItem();
        Translate("TextureWrap", text => wrapped.Content = text);
        Translate("TexturePerFace", text => perFace.Content = text);
        _textureMode.Items.Add(wrapped);
        _textureMode.Items.Add(perFace);
        _textureMode.Margin = new(0, 3, 0, 0);
        Identify(_textureMode, "TextureMode", "TextureMode");
        _textureMode.SelectionChanged += (_, _) => ChangeTextureMode();
        panel.Children.Add(_textureMode);
        _textureStatus.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetAutomationId(_textureStatus, Prefix + "TextureStatus");
        AutomationProperties.SetLiveSetting(_textureStatus, AutomationLiveSetting.Polite);
        panel.Children.Add(_textureStatus);
        panel.Children.Add(MakeTextureGenerationPanel());
        return panel;
    }

    private void ChooseTexture()
    {
        var dialog = new OpenFileDialog
        {
            Title = T("LoadTexture"), Filter = _localize("ThrowingGames.RoundTarget.ImageFilter"),
            CheckFileExists = true, RestoreDirectory = true
        };
        var owner = Window.GetWindow(this);
        if ((owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true) TryLoadTexture(dialog.FileName);
    }

    internal bool TryLoadTexture(string path)
    {
        if (SelectedPrimitive is not { } primitive) return false;
        try
        {
            var name = ThrowingGameProjects.InspectPartTexture(path);
            CacheTexture(name, ThrowingGamePerspectiveRaster.ReadImage(path, 768));
            _textureImports[name] = path;
            if (!SetPrimitive(primitive with { TextureFile = name })) Changed?.Invoke();
            UpdateTexturePanel();
            UpdateView();
            _view.RefreshTextures();
            return true;
        }
        catch (Exception error) when (IsTextureError(error))
        {
            Trace.TraceWarning("Throwing game part texture import: {0}.", error.GetType().Name);
            _textureStatus.Text = T("TextureFailed");
            return false;
        }
    }

    private void RemoveTexture()
    {
        if (SelectedPrimitive is { } primitive
            && SetPrimitive(primitive with { TextureFile = null, TexturePerFace = false }))
        {
            UpdateTexturePanel();
            UpdateView();
        }
    }

    private void ChangeTextureMode()
    {
        if (_updatingTexture || SelectedPrimitive is not { TextureFile: not null } primitive || !HasFlatFaces(primitive)) return;
        if (SetPrimitive(primitive with { TexturePerFace = _textureMode.SelectedIndex == 1 })) UpdateView();
    }

    private void UpdateTexturePanel()
    {
        var primitive = SelectedPrimitive;
        var name = primitive?.TextureFile;
        _removeTexture.IsEnabled = name is not null;
        _updatingTexture = true;
        _textureMode.Visibility = primitive is { TextureFile: not null } && HasFlatFaces(primitive)
            ? Visibility.Visible : Visibility.Collapsed;
        _textureMode.SelectedIndex = primitive?.TexturePerFace == true ? 1 : 0;
        _updatingTexture = false;
        _textureStatus.Text = name is null ? T("TextureNone")
            : GetTextureImage(name) is null ? T("TextureFailed") : T("TextureApplied");
        UpdateGenerationPanel();
    }

    private BitmapSource? GetTextureImage(string name)
    {
        if (_textureImages.TryGetValue(name, out var cached)) return cached;
        try
        {
            var path = _textureImports.GetValueOrDefault(name) ?? _resolveTexture?.Invoke(name);
            return path is null ? null : CacheTexture(name, ThrowingGamePerspectiveRaster.ReadImage(path, 768));
        }
        catch (Exception error) when (IsTextureError(error))
        {
            Trace.TraceWarning("Throwing game part texture preview: {0}.", error.GetType().Name);
            return null;
        }
    }

    private BitmapSource CacheTexture(string name, BitmapSource image)
    {
        if (_textureImages.Count >= 24) _textureImages.Clear();
        return _textureImages[name] = image;
    }

    private static bool HasFlatFaces(ThrowingGamePartPrimitive primitive) =>
        primitive.Shape is ThrowingGamePartShape.Box or ThrowingGamePartShape.Wedge;

    private static bool IsTextureError(Exception error) => error is IOException or InvalidDataException
        or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException or FormatException;
}
