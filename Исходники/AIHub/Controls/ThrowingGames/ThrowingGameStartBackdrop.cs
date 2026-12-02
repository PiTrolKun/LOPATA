using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AIHub.Services.ThrowingGames;
using Brushes = System.Windows.Media.Brushes;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;
using Cursors = System.Windows.Input.Cursors;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameStartBackdrop : Canvas
{
    internal const double StageWidth = 960;
    internal const double StageHeight = 640;
    private const double HandleSize = 14;
    private readonly Image _image = new() { Stretch = Stretch.Fill };
    private readonly List<(Thumb Handle, int X, int Y)> _handles = [];
    private bool _locked;
    private Rect _imageRect;
    private Rect _dragOrigin;
    private Point _mouseOrigin;
    internal event Action<ThrowingGameStartFrame>? FrameChanged;

    internal ThrowingGameStartBackdrop(ImageSource? image, bool editing)
    {
        Width = StageWidth;
        Height = StageHeight;
        ClipToBounds = true;
        Background = Brushes.Black;
        _image.Source = image;
        Children.Add(_image);
        if (!editing || image is null) return;

        var move = CreateDragHandle(0, 0, Cursors.SizeAll);
        move.Width = StageWidth;
        move.Height = StageHeight;
        move.Background = Brushes.Transparent;
        Children.Add(move);
        foreach (var (x, y, cursor) in new (int, int, System.Windows.Input.Cursor)[]
        {
            (-1, -1, Cursors.SizeNWSE), (1, -1, Cursors.SizeNESW),
            (-1, 1, Cursors.SizeNESW), (1, 1, Cursors.SizeNWSE),
            (-1, 0, Cursors.SizeWE), (1, 0, Cursors.SizeWE),
            (0, -1, Cursors.SizeNS), (0, 1, Cursors.SizeNS)
        })
        {
            var handle = CreateDragHandle(x, y, cursor);
            handle.Width = handle.Height = HandleSize;
            handle.Background = Brushes.White;
            handle.BorderBrush = Brushes.DodgerBlue;
            handle.BorderThickness = new Thickness(2);
            _handles.Add((handle, x, y));
            Children.Add(handle);
        }
    }

    internal void Update(ThrowingGameStartSettings settings)
    {
        _locked = settings.LockProportions;
        var frame = settings.Frame;
        SetImageRect(frame is null ? DefaultRect() : new Rect(
            frame.X * StageWidth, frame.Y * StageHeight, frame.Width * StageWidth, frame.Height * StageHeight));
    }

    private Rect DefaultRect()
    {
        if (_image.Source is not { Width: > 0, Height: > 0 } source) return new Rect(0, 0, StageWidth, StageHeight);
        var scale = Math.Min(StageWidth / source.Width, StageHeight / source.Height);
        var width = source.Width * scale;
        var height = source.Height * scale;
        return new Rect((StageWidth - width) / 2, (StageHeight - height) / 2, width, height);
    }

    private Thumb CreateDragHandle(int x, int y, System.Windows.Input.Cursor cursor)
    {
        var handle = new Thumb { Cursor = cursor, Focusable = false };
        handle.SetResourceReference(StyleProperty, "ThrowingGameStartDrag");
        handle.DragStarted += (_, _) =>
        {
            _dragOrigin = _imageRect;
            _mouseOrigin = Mouse.GetPosition(this);
        };
        handle.DragDelta += (_, _) =>
        {
            var delta = Mouse.GetPosition(this) - _mouseOrigin;
            SetImageRect(DragImage(_dragOrigin, delta, x, y));
        };
        handle.DragCompleted += (_, e) =>
        {
            if (e.Canceled) SetImageRect(_dragOrigin);
            if (_imageRect == _dragOrigin) return;
            var rect = _imageRect;
            FrameChanged?.Invoke(new(rect.X / StageWidth, rect.Y / StageHeight,
                rect.Width / StageWidth, rect.Height / StageHeight));
        };
        return handle;
    }

    private Rect DragImage(Rect original, Vector delta, int x, int y)
    {
        const double minimumSize = 18;
        var width = original.Width;
        var height = original.Height;
        if (_locked && x != 0 && y != 0)
        {
            var edge = new Vector(x * width, y * height);
            var scale = 1 + (edge * delta) / edge.LengthSquared;
            var minScale = Math.Min(1, Math.Max(minimumSize / width, minimumSize / height));
            var maxScale = Math.Min(8 * StageWidth / width, 8 * StageHeight / height);
            scale = Math.Clamp(scale, minScale, maxScale);
            width *= scale;
            height *= scale;
        }
        else
        {
            if (x != 0) width = Math.Clamp(width + x * delta.X, minimumSize, 8 * StageWidth);
            if (y != 0) height = Math.Clamp(height + y * delta.Y, minimumSize, 8 * StageHeight);
        }

        var moving = x == 0 && y == 0;
        var left = x < 0 ? original.Right - width : original.Left;
        var top = y < 0 ? original.Bottom - height : original.Top;
        if (moving)
        {
            left += delta.X;
            top += delta.Y;
        }
        var visibleWidth = Math.Min(minimumSize, width / 2);
        var visibleHeight = Math.Min(minimumSize, height / 2);
        return new Rect(Math.Clamp(left, visibleWidth - width, StageWidth - visibleWidth),
            Math.Clamp(top, visibleHeight - height, StageHeight - visibleHeight), width, height);
    }

    private void SetImageRect(Rect rect)
    {
        _imageRect = rect;
        SetLeft(_image, rect.X);
        SetTop(_image, rect.Y);
        _image.Width = rect.Width;
        _image.Height = rect.Height;
        foreach (var (handle, x, y) in _handles)
        {
            handle.Visibility = _locked && (x == 0 || y == 0) ? Visibility.Collapsed : Visibility.Visible;
            var centerX = rect.Left + (x + 1) * rect.Width / 2;
            var centerY = rect.Top + (y + 1) * rect.Height / 2;
            SetLeft(handle, Math.Clamp(centerX - HandleSize / 2, 0, StageWidth - HandleSize));
            SetTop(handle, Math.Clamp(centerY - HandleSize / 2, 0, StageHeight - HandleSize));
        }
    }
}
