using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using AIHub.Services;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;

namespace AIHub.Controls;

public sealed partial class ImageGenerationControl
{
    private sealed record IdeogramAttachment(string Session, string Path, string Name, BitmapSource Preview);
    private readonly List<IdeogramAttachment> _ideogramReferences = [];

    private void AddIdeogramReferenceControls(WrapPanel toolbar, bool enabled)
    {
        var count = _ideogramReferences.Count;
        toolbar.Children.Add(Icon("Ideogram.Attach", $"📎 {count}/{IdeogramReferences.Limit}",
            PickIdeogramReferencesAsync, "Attach", enabled && count < IdeogramReferences.Limit));
        foreach (var item in _ideogramReferences)
        {
            var remove = Icon("Ideogram.Detach", "×", () =>
            {
                _ideogramReferences.Remove(item);
                Render();
                return Task.CompletedTask;
            }, "Detach." + _ideogramReferences.IndexOf(item), enabled);
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new Image { Source = item.Preview, Width = 36, Height = 36 });
            content.Children.Add(new TextBlock { Text = "×", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) });
            remove.Content = content;
            remove.ToolTip = L("Ideogram.Detach") + " · " + item.Name;
            AutomationProperties.SetName(remove, (string)remove.ToolTip);
            toolbar.Children.Add(remove);
        }
    }

    private Task PickIdeogramReferencesAsync()
    {
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Title = L("Ideogram.Attach"), Filter = _l("ImageAnalysis.Workspace.DialogFilter"),
            Multiselect = _ideogramReferences.Count + 1 < IdeogramReferences.Limit, CheckFileExists = true
        };
        return picker.ShowDialog(Window.GetWindow(this)) == true ? AddIdeogramReferencesAsync(picker.FileNames) : Task.CompletedTask;
    }

    internal async Task AddIdeogramReferencesAsync(IReadOnlyList<string> paths)
    {
        if (_busy || HasPendingGeneration() || !IdeogramSession.Supports(_modelId)
            || _sessionDirectory is not { } session || paths.Count == 0) return;
        if (paths.Count > IdeogramReferences.Limit - _ideogramReferences.Count)
        {
            Status(L("Ideogram.ReferenceLimit"));
            return;
        }
        _busy = true;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _cancel = cancel;
        Status(L("Ideogram.Copying")); Render();
        try
        {
            var language = _languageCode;
            var added = await Task.Run(async () =>
            {
                IdeogramReferences.Validate(paths);
                var copies = new List<IdeogramAttachment>();
                foreach (var path in paths)
                {
                    cancel.Token.ThrowIfCancellationRequested();
                    var saved = await ImageReferenceStore.CreateAsync(session, "", language,
                        new(path, ImageReferenceScope.Whole), cancel.Token);
                    copies.Add(new(session, saved.ImagePath, Path.GetFileName(path), ReadImage(saved.ImagePath, 96)));
                }
                return copies;
            }, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (_sessionDirectory == session && IdeogramSession.Supports(_modelId)) _ideogramReferences.AddRange(added);
            Status("");
        }
        catch (OperationCanceledException) { Status(L("Canceled")); }
        catch (Exception error) when (error.Message.StartsWith("Generation.", StringComparison.Ordinal)) { Error(error); }
        catch (Exception error) when (error is IOException or NotSupportedException or UnauthorizedAccessException
            or InvalidOperationException or FileFormatException or ArgumentException or InvalidDataException)
        { Status(L("Ideogram.ReferenceUnreadable")); }
        finally { _busy = false; _cancel = null; Render(); }
    }
}
