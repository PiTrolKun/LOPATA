using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.Character3D;
using AIHub.Services.CharacterCards;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;

namespace AIHub.Controls;

public sealed partial class ImageGenerationControl
{
    private sealed record IdeogramAttachment(string Session, string Path, string Name, BitmapSource Preview, CardShapeOrigin? Shape = null);
    private readonly List<IdeogramAttachment> _ideogramReferences = [];
    internal Action? ShapePoseRequested { get; set; }
    internal bool CanTakeShapePose => IsChat && IdeogramSession.Supports(_modelId) && CanChangeModel &&
        _sessionDirectory is not null && _ideogramReferences.Count < IdeogramReferences.Limit &&
        !_ideogramReferences.Any(i => i.Shape is not null);

    internal ShapeDestination PlanShapePose(string title)
    {
        var issue = !IsVisible || !IsChat || !IdeogramSession.Supports(_modelId) || _sessionDirectory is null
            ? "Character3D.SimpleUnavailable" : !CanChangeModel ? "Character3D.Busy"
            : _ideogramReferences.Any(i => i.Shape is not null) ? "Character3D.SimpleExistingPose" : null;
        return new(title, _ideogramReferences.Select(i => i.Name).ToArray(), IdeogramReferences.Limit, issue, _sessionDirectory);
    }

    internal async Task<bool> AttachShapePoseAsync(string path, string title, CardShapeOrigin origin, ShapeDestination accepted)
    {
        if (!CanTakeShapePose || !PlanShapePose(title).SameTarget(accepted)) return false;
        await AddIdeogramReferencesAsync([path], origin);
        return _sessionDirectory == accepted.ProjectId && _ideogramReferences.Count == accepted.Index &&
            _ideogramReferences[^1].Shape == origin;
    }

    private string PoseInstruction(int index) => string.Format(_l("Character3D.PoseInstruction"), index + 1);
    private string WithShapePose(string prompt)
    {
        if (!IdeogramSession.Supports(_modelId)) return prompt;
        var index = _ideogramReferences.FindIndex(i => i.Shape is not null);
        return index < 0 ? prompt : ImageReferenceStore.Append(prompt, PoseInstruction(index));
    }

    private void AddIdeogramReferenceControls(WrapPanel toolbar, bool enabled)
    {
        var count = _ideogramReferences.Count;
        toolbar.Children.Add(Icon("Ideogram.Attach", $"📎 {count}/{IdeogramReferences.Limit}",
            PickIdeogramReferencesAsync, "Attach", enabled && count < IdeogramReferences.Limit));
        if (ShapePoseRequested is { } pick)
        {
            var pose = Button("Ideogram.Attach", () => { pick(); return Task.CompletedTask; }, "TakeShapePose", enabled && CanTakeShapePose);
            pose.Content = _l("Character3D.TakePose");
            AutomationProperties.SetName(pose, (string)pose.Content);
            if (_ideogramReferences.Any(i => i.Shape is not null)) pose.ToolTip = _l("Character3D.SimpleExistingPose");
            else if (count >= IdeogramReferences.Limit) pose.ToolTip = L("Ideogram.ReferenceLimit");
            ToolTipService.SetShowOnDisabled(pose, true);
            toolbar.Children.Add(pose);
        }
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
            if (item.Shape is not null) content.Children.Add(new TextBlock
                { Text = "3D", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) });
            content.Children.Add(new TextBlock { Text = "×", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 0, 0) });
            remove.Content = content;
            remove.ToolTip = L("Ideogram.Detach") + " · " + item.Name;
            if (item.Shape is not null) remove.ToolTip += "\n" + PoseInstruction(_ideogramReferences.IndexOf(item));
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

    internal async Task AddIdeogramReferencesAsync(IReadOnlyList<string> paths, CardShapeOrigin? shape = null)
    {
        if (_busy || HasPendingGeneration() || !IdeogramSession.Supports(_modelId)
            || _sessionDirectory is not { } session || paths.Count == 0) return;
        if (shape is not null && (!shape.IsValid || paths.Count != 1 || !CanTakeShapePose)) return;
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
            var poseName = shape is null ? null : "3D · " + _l("Character3D.Pose") + " · " + shape.VersionId[..6];
            var added = await Task.Run(async () =>
            {
                IdeogramReferences.Validate(paths);
                var copies = new List<IdeogramAttachment>();
                foreach (var path in paths)
                {
                    cancel.Token.ThrowIfCancellationRequested();
                    var saved = await ImageReferenceStore.CreateAsync(session, "", language,
                        new(path, ImageReferenceScope.Whole), cancel.Token);
                    if (shape is not null)
                    {
                        if (!string.Equals(saved.Sha256, shape.ImageSha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Generation.ReferenceChanged");
                        var receipt = Path.Combine(Path.GetDirectoryName(saved.ImagePath)!, "source-3d.json");
                        await using var output = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                        await System.Text.Json.JsonSerializer.SerializeAsync(output, shape, cancellationToken: cancel.Token);
                    }
                    copies.Add(new(session, saved.ImagePath, poseName ?? Path.GetFileName(path), ReadImage(saved.ImagePath, 96), shape));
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
