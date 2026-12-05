using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Orientation = System.Windows.Controls.Orientation;

namespace AIHub.Controls;

internal sealed class MusicCircleDirections : Grid
{
    private readonly TextBlock _top = Caption(), _bottom = Caption();
    private readonly StackPanel _left = Columns(), _right = Columns();
    private readonly Viewbox _leftView, _rightView;
    private readonly TranslateTransform _leftShift = new(), _rightShift = new();
    private (string Left, string Right, string Top, string Bottom)? _labels;

    internal MusicCircleDirections(ModelBubbleControl bubble)
    {
        ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        ColumnDefinitions.Add(new());
        ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new());
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        _leftView = Side(_left);
        _rightView = Side(_right);
        Add(_top, 0, 1); Add(_leftView, 1, 0); Add(bubble, 1, 1); Add(_rightView, 1, 2); Add(_bottom, 2, 1);
        _leftView.Margin = new(0, 0, -5, 0);
        _rightView.Margin = new(-5, 0, 0, 0);
        _leftView.RenderTransform = _leftShift;
        _rightView.RenderTransform = _rightShift;
        LayoutUpdated += (_, _) => FitSideLabels(Math.Min(bubble.ActualWidth, bubble.ActualHeight));

        void Add(UIElement element, int row, int column)
        {
            SetRow(element, row); SetColumn(element, column); Children.Add(element);
        }
    }

    internal double AvailableCircleSize => Math.Min(ColumnDefinitions[1].ActualWidth, RowDefinitions[1].ActualHeight);

    private void FitSideLabels(double circleSize)
    {
        // The visible rim is inset by the bubble control's focus allowance.
        _leftView.MaxHeight = _rightView.MaxHeight = Math.Max(0, circleSize - 24);
        var gap = Math.Max(0, (ColumnDefinitions[1].ActualWidth - circleSize) / 2);
        _leftShift.X = gap;
        _rightShift.X = -gap;
    }

    private static Viewbox Side(StackPanel panel) => new()
    {
        Child = panel, StretchDirection = StretchDirection.DownOnly,
        VerticalAlignment = VerticalAlignment.Center
    };

    internal void Update(string left, string right, string top, string bottom)
    {
        var labels = (left, right, top, bottom);
        if (_labels == labels) return;
        _labels = labels;
        Fill(_left, left); Fill(_right, right);
        _top.Text = top; _bottom.Text = bottom;
    }

    private static void Fill(StackPanel panel, string value)
    {
        panel.Children.Clear();
        foreach (var column in value.Split('|'))
        {
            var label = Caption();
            label.Text = string.Join("\n", column.Select(letter => letter.ToString()));
            label.LineHeight = 11;
            label.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            panel.Children.Add(label);
        }
    }

    private static StackPanel Columns() => new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private static TextBlock Caption()
    {
        var text = MusicAudioUi.Text(11);
        text.TextAlignment = TextAlignment.Center;
        text.TextWrapping = TextWrapping.Wrap;
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return text;
    }
}
