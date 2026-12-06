using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DataObject = System.Windows.DataObject;
using Control = System.Windows.Controls.Control;
using DragDrop = System.Windows.DragDrop;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;
using Point = System.Windows.Point;

namespace AIHub.Controls.VideoEditor;

internal sealed class VideoEditorToolGroups : WrapPanel
{
    private Expander? _target;
    internal VideoEditorToolGroups()
    {
        AllowDrop = true;
        Background = System.Windows.Media.Brushes.Transparent;
        DragOver += (_, e) => { if (DraggedGroup(e) is null) return; ShowTarget(GroupAt(e.GetPosition(this))); e.Effects = DragDropEffects.Move; e.Handled = true; };
        DragLeave += (_, _) => ShowTarget(null);
        Drop += (_, e) =>
        {
            if (DraggedGroup(e) is not { } group) return;
            var point = e.GetPosition(this);
            var target = GroupAt(point);
            Reorder(group, target, target is not null && point.X >= target.TranslatePoint(new(target.ActualWidth / 2, 0), this).X);
            ShowTarget(null);
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        };
    }

    internal Expander Add(string key, string title, string hint, IEnumerable<UIElement> controls)
    {
        var body = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var control in controls) body.Children.Add(control);
        var group = new Expander { Header = title, Content = body, IsExpanded = true, VerticalAlignment = VerticalAlignment.Top };
        group.SetResourceReference(StyleProperty, "VideoEditor.ToolGroup");
        AutomationProperties.SetAutomationId(group, "VideoEditor." + key);
        Children.Add(group);
        group.Loaded += (_, _) =>
        {
            group.ApplyTemplate();
            if (group.Template.FindName("HeaderSite", group) is not ToggleButton header || header.Tag is true) return;
            header.Tag = true;
            header.ToolTip = hint;
            Point? start = null;
            header.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(this);
            header.PreviewMouseLeftButtonUp += (_, _) => start = null;
            header.PreviewMouseMove += (_, e) =>
            {
                if (start is not { } origin || e.LeftButton != MouseButtonState.Pressed) return;
                var motion = e.GetPosition(this) - origin;
                if (Math.Abs(motion.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(motion.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                start = null;
                header.ReleaseMouseCapture();
                DragDrop.DoDragDrop(header, new DataObject(typeof(Expander), group), DragDropEffects.Move);
                ShowTarget(null);
            };
        };
        return group;
    }

    internal void Reorder(Expander group, Expander? target, bool after)
    {
        var from = Children.IndexOf(group);
        if (from < 0 || target == group) return;
        var to = target is null ? Children.Count : Children.IndexOf(target) + (after ? 1 : 0);
        if (from < to) to--;
        if (from == to) return;
        Children.RemoveAt(from);
        Children.Insert(Math.Clamp(to, 0, Children.Count), group);
    }

    private Expander? DraggedGroup(DragEventArgs e) =>
        e.Data.GetDataPresent(typeof(Expander)) && e.Data.GetData(typeof(Expander)) is Expander group &&
        Children.Contains(group) ? group : null;

    private Expander? GroupAt(Point position) => Children.OfType<Expander>().FirstOrDefault(group =>
        new Rect(group.TranslatePoint(new(), this), group.RenderSize).Contains(position));

    private void ShowTarget(Expander? target)
    {
        if (target == _target) return;
        _target?.ClearValue(Control.BorderBrushProperty);
        _target = target;
        _target?.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
    }
}
