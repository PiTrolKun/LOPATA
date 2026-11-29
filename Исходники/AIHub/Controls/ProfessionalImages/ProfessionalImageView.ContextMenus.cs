using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Binding = System.Windows.Data.Binding;
using Button = System.Windows.Controls.Button;
using ContextMenu = System.Windows.Controls.ContextMenu;
using ListBox = System.Windows.Controls.ListBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using MenuItem = System.Windows.Controls.MenuItem;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private void ConfigureCanvasContextMenus()
    {
        AutomationProperties.SetAutomationId(_workSurface, "ProfessionalImage.CanvasWorkSurface");
        AttachCommandMenu(_workSurface, "Canvas", null,
            _pin, _appearance, _clear, _saveObject, _preview, _acceptPart, _acceptFull,
            _branch, _viewAccepted, _openLibrary, _import);
        AttachListCommandMenu(_pins, "Pins", _unpin);
    }

    private static void AttachListCommandMenu(ListBox list, string key, params Button[] buttons)
    {
        list.AddHandler(PreviewMouseRightButtonDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (RowAt(e.OriginalSource) is { } row) SelectContextRow(row);
        }), handledEventsToo: true);
        AttachCommandMenu(list, key, e =>
        {
            if (e.CursorLeft == -1 && e.CursorTop == -1) return list.SelectedItem is not null;
            if (RowAt(e.OriginalSource) is not { } row) return false;
            SelectContextRow(row);
            return row.IsSelected;
        }, buttons);

        ListBoxItem? RowAt(object source) => source is DependencyObject element
            ? ItemsControl.ContainerFromElement(list, element) as ListBoxItem
            : null;

        void SelectContextRow(ListBoxItem row)
        {
            if (row.IsSelected) return;
            list.UnselectAll();
            row.IsSelected = true;
        }
    }

    private static void AttachCommandMenu(FrameworkElement target, string key,
        Func<ContextMenuEventArgs, bool>? selectContext, params Button[] buttons)
    {
        var menu = new ContextMenu { Template = FlatListTemplates.Menu };
        menu.SetResourceReference(ContextMenu.BackgroundProperty, "PanelBrush");
        menu.SetResourceReference(ContextMenu.ForegroundProperty, "TextPrimaryBrush");
        var id = "ProfessionalImage." + key + ".Menu";
        AutomationProperties.SetAutomationId(menu, id);
        foreach (var button in buttons)
        {
            var item = new MenuItem { Header = AutomationProperties.GetName(button), Template = FlatListTemplates.Item };
            var buttonId = AutomationProperties.GetAutomationId(button);
            AutomationProperties.SetAutomationId(item, id + buttonId["ProfessionalImage".Length..]);
            item.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled)) { Source = button });
            item.Click += (_, _) =>
            {
                if (button.IsEnabled) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            menu.Items.Add(item);
        }
        target.ContextMenu = menu;
        target.ContextMenuOpening += (_, e) =>
        {
            if (selectContext?.Invoke(e) == false || !buttons.Any(button => button.IsEnabled))
                e.Handled = true;
        };
    }
}
