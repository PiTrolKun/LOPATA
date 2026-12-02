using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameLayoutControl
{
    private sealed record EditState(string ImagePath, ThrowingGameLayout Layout);

    private readonly List<EditState> _undo = [];
    private readonly List<EditState> _redo = [];
    private readonly Button _undoButton = new() { IsEnabled = false };
    private readonly Button _redoButton = new() { IsEnabled = false };
    private ThrowingGameLayout? _sizeDragStart;

    internal event Action? HistoryImageUnavailable;

    private FrameworkElement BuildHistoryHeader()
    {
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        _areaTitle.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_areaTitle);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 6)
        };
        _undoButton.Margin = new Thickness(0, 0, 8, 0);
        foreach (var button in new[] { _undoButton, _redoButton })
        {
            button.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
            button.MinWidth = 0;
            button.MinHeight = 30;
            button.Padding = new Thickness(12, 4, 12, 4);
            actions.Children.Add(button);
        }
        SetId(_undoButton, "Undo");
        SetId(_redoButton, "Redo");
        _undoButton.Click += (_, _) => RestoreEdit(_undo, _redo);
        _redoButton.Click += (_, _) => RestoreEdit(_redo, _undo);
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        return header;
    }

    private void ConfigureHistory()
    {
        _undoButton.Content = Text("Undo");
        _redoButton.Content = Text("Redo");
        NameControl(_undoButton, "UndoAction");
        NameControl(_redoButton, "RedoAction");
    }

    private void AttachSizeHistory()
    {
        _size.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _sizeDragStart = Layout));
        _size.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, e) =>
        {
            FinishLayoutChange(_sizeDragStart, e.Canceled);
            _sizeDragStart = null;
        }));
    }

    private void FinishLayoutChange(ThrowingGameLayout? previous, bool canceled = false)
    {
        if (previous is null || previous == Layout) return;
        if (canceled)
        {
            UpdateLayout(previous);
            UpdateSizeSlider();
        }
        else
        {
            RecordEdit(new(ImagePath, previous));
        }
    }

    private void RecordEdit(EditState previous)
    {
        if (previous == new EditState(ImagePath, Layout)) return;
        _undo.Add(previous);
        _redo.Clear();
        OnHistoryChanged();
    }

    private void RestoreEdit(List<EditState> from, List<EditState> to)
    {
        if (!IsEnabled || _expansionPreview is not null || from.Count == 0) return;
        var selected = from[^1];
        var current = new EditState(ImagePath, Layout);
        if (!string.Equals(selected.ImagePath, ImagePath, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var image = LoadImage(selected.ImagePath);
                ImagePath = selected.ImagePath;
                Layout = selected.Layout;
                SetImage(image);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FileFormatException
                or NotSupportedException or ArgumentException or COMException)
            {
                HistoryImageUnavailable?.Invoke();
                return;
            }
        }
        else
        {
            UpdateLayout(selected.Layout);
        }
        UpdateSizeSlider();
        from.RemoveAt(from.Count - 1);
        to.Add(current);
        OnHistoryChanged();
    }

    internal void RebaseHistoryImage(string before, string after)
    {
        if (Matches(ImagePath)) ImagePath = after;
        ReplacePaths(_undo);
        ReplacePaths(_redo);

        bool Matches(string path) => string.Equals(path, before, StringComparison.OrdinalIgnoreCase);

        void ReplacePaths(List<EditState> entries)
        {
            for (var index = 0; index < entries.Count; index++)
                if (Matches(entries[index].ImagePath)) entries[index] = entries[index] with { ImagePath = after };
        }
    }

    private void OnHistoryChanged()
    {
        _undoButton.IsEnabled = _undo.Count > 0;
        _redoButton.IsEnabled = _redo.Count > 0;
        Changed?.Invoke();
    }
}
