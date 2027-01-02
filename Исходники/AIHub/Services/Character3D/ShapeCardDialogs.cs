using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Services.CharacterCards;
using ComboBox = System.Windows.Controls.ComboBox;
using Image = System.Windows.Controls.Image;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Services.Character3D;

internal static class ShapeCardDialogs
{
    internal static Window Dialog(Window owner, string title, string id)
    {
        var dialog = new Window { Owner = owner, Icon = owner.Icon, ShowInTaskbar = false };
        MusicWishUi.PrepareWindow(dialog, title, "Character3D." + id, 690);
        dialog.MaxHeight = SystemParameters.WorkArea.Height;
        dialog.MaxWidth = SystemParameters.WorkArea.Width;
        dialog.SourceInitialized += (_, _) => WindowTitleBarThemeService.Apply(dialog,
            owner.TryFindResource("WindowBackgroundBrush") is System.Windows.Media.SolidColorBrush brush && brush.Color.R < 128);
        return dialog;
    }

    private static void Caption(System.Windows.Controls.Panel panel, FrameworkElement control, string name, string id)
    {
        AutomationProperties.SetAutomationId(control, "Character3D." + id);
        AutomationProperties.SetName(control, name);
        panel.Children.Add(MusicWishUi.Text(name));
        panel.Children.Add(control);
    }

    internal static void Mount(Window dialog, StackPanel content, Func<string, string> l, string action, Action confirm)
    {
        var panel = new DockPanel { Margin = new(18) };
        var row = MusicWishUi.Footer(l, confirm, () => dialog.DialogResult = false);
        var accept = (System.Windows.Controls.Button)row.Children[0];
        accept.Content = action;
        accept.SetResourceReference(System.Windows.Controls.Button.StyleProperty, "SettingsPrimaryActionStyle");
        AutomationProperties.SetAutomationId(accept, "Character3D.Confirm");
        ((System.Windows.Controls.Button)row.Children[1]).IsCancel = true;
        row.Margin = new(0, 10, 0, 0);
        DockPanel.SetDock(row, Dock.Bottom);
        panel.Children.Add(row);
        panel.Children.Add(new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Content = panel;
    }

    internal static Character3DReference? Pick(Window owner, Func<string, string> l, bool outfit = false)
    {
        var dialog = Dialog(owner, l(outfit ? "Character3D.UseLookSample" : "Cards.Library"), "PickCard");
        var content = new StackPanel();
        var store = new CardStore(CardLocations.DefaultRoot());
        var projects = new ComboBox { DisplayMemberPath = nameof(CardProject.Name) };
        var looks = new ComboBox { DisplayMemberPath = nameof(CardLook.Title) };
        var hint = MusicWishUi.Text("");
        var picture = new Image { MaxHeight = 340, Margin = new(0, 10, 0, 10) };
        Character3DReference? selected = null;
        void Refresh()
        {
            selected = null;
            picture.Source = null;
            if (projects.SelectedItem is not CardProject project || looks.SelectedItem is not CardLook look) return;
            try
            {
                var item = Character3DTransfer.CopyLook(store, project.Id, look.Id);
                picture.Source = CardImages.Preview(item.Png, 640);
                selected = outfit ? item with { Name = project.Name + " · " + look.Title } : item;
                hint.Text = l(outfit ? "Character3D.SampleHint" : "Character3D.CopyHint");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                hint.Text = l("Cards.ArchiveInvalid");
            }
        }
        void Reload()
        {
            selected = null;
            picture.Source = null;
            projects.ItemsSource = null;
            try
            {
                projects.ItemsSource = store.List();
                if (projects.Items.Count > 0) projects.SelectedIndex = 0;
                else hint.Text = l("Cards.Empty");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                hint.Text = l("Cards.ArchiveInvalid");
            }
        }
        projects.SelectionChanged += (_, _) =>
        {
            looks.ItemsSource = (projects.SelectedItem as CardProject)?.Looks;
            if (looks.Items.Count > 0) looks.SelectedIndex = 0;
        };
        looks.SelectionChanged += (_, _) => Refresh();
        content.Children.Add(MusicWishUi.Button(l("Cards.Browse"), "Character3D.Browse", () =>
        {
            var picker = new Microsoft.Win32.OpenFolderDialog { Title = l("Cards.Browse"), InitialDirectory = store.Root };
            if (picker.ShowDialog(dialog) != true) return;
            store = new CardStore(picker.FolderName);
            Reload();
        }));
        Caption(content, projects, l("Cards.Library"), "CardProject");
        Caption(content, looks, l("Character3D.Look"), "Look");
        content.Children.Add(picture);
        content.Children.Add(hint);
        Mount(dialog, content, l, l(outfit ? "Character3D.UseSelectedLook" : "Character3D.UseCard"), () =>
        {
            if (selected is not null) dialog.DialogResult = true;
        });
        Reload();
        return dialog.ShowDialog() == true ? selected : null;
    }

    internal static bool AcceptReference(Window owner, Func<string, string> l, byte[] png,
        CardShapeOrigin origin, string target, ShapeDestination plan)
    {
        var dialog = Dialog(owner, l(target switch
        {
            "professional" => "ProfessionalImage.Title", "song_clip" => "SongClip.Title",
            "editor" => "Character3D.EditCopy", "simple" => "Generation.Title", "assets" => "Animation.Title",
            "lightpro" => "LightPro.Title", _ => "Shorts.Title"
        }), "Transfer");
        var content = new StackPanel();
        void Line(string text, bool strong = false) => content.Children.Add(MusicWishUi.Text(text, strong));
        if (plan.Issue is { } issue) Line(l(issue), true);
        else if (!plan.Fits) Line(string.Format(l("Character3D.Slots"), plan.Index, plan.Limit), true);
        else if (target is "editor" or "assets" or "simple")
            Line(l(target == "editor" ? "Character3D.EditDraft" :
                target == "assets" ? "Character3D.AssetDraft" : "Character3D.SimpleDraft"), true);
        else Line(target == "professional" ? string.Format(l("Character3D.ReferenceLabel"), plan.Title)
            : l(target == "shorts" ? "Character3D.ShortDraft" : "Character3D.ClipDraft"), true);
        Line(string.Format(l("Character3D.Link"), origin.ProjectId, origin.VersionId));
        content.Children.Add(new Image { MaxHeight = 250, Source = CardImages.Preview(png, 640) });
        for (var i = 0; i < plan.Inputs.Length; i++) Line($"{i + 1}. {plan.Inputs[i]}");
        if (plan.Fits && target == "simple") Line(string.Format(l("Character3D.PoseInstruction"), plan.Index));
        else if (plan.Fits && target is not ("editor" or "assets"))
            Line(string.Format(l("Character3D.Slot"), plan.Index, plan.Limit));
        if (plan.Fits) Mount(dialog, content, l, l("Character3D.Transfer"), () => dialog.DialogResult = true);
        else
        {
            var close = MusicWishUi.Button(l("Common.Close"), "Character3D.Close", dialog.Close);
            close.IsCancel = true;
            content.Children.Add(close);
            content.Margin = new(18);
            dialog.Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        }
        return dialog.ShowDialog() == true && plan.Fits;
    }

    internal static CardProject? Confirm(Window owner, Func<string, string> l, string name, byte[] png,
        CardShapeOrigin link, CardProject? existing, string folder)
    {
        var dialog = Dialog(owner, l("Cards.Wardrobe"), "Wardrobe");
        var content = new StackPanel();
        content.Children.Add(MusicWishUi.Text(l(existing is null ? "Character3D.ConfirmNew" : "Character3D.ConfirmExisting"), true));
        content.Children.Add(MusicWishUi.Text(string.Format(l("Character3D.Link"), link.ProjectId, link.VersionId)));
        content.Children.Add(new Image { MaxHeight = 218, Source = CardImages.Preview(png, 640) });
        var input = new TextBox { Text = existing?.Name ?? name, MaxLength = 100 };
        var age = new TextBox { MaxLength = 3 };
        var sex = new ComboBox { ItemsSource = new[] { l("Character3D.Unspecified"), l("Cards.Female"), l("Cards.Male") }, SelectedIndex = 0 };
        if (existing is null)
        {
            Caption(content, input, l("Characters.Name"), "Name");
            Caption(content, age, l("Cards.Age"), "Age");
            Caption(content, sex, l("Cards.Gender"), "Gender");
        }
        else content.Children.Add(MusicWishUi.Text(existing.Name, true));
        content.Children.Add(MusicWishUi.Text(folder));
        var hint = MusicWishUi.Text(l("Character3D.Basis"));
        content.Children.Add(hint);
        CardProject? result = existing;
        Mount(dialog, content, l, l("Character3D.OpenWardrobe"), () =>
        {
            if (existing is null)
            {
                if (string.IsNullOrWhiteSpace(input.Text)) { hint.Text = l("Cards.NameHint"); input.Focus(); return; }
                if (!int.TryParse(age.Text, out var years) || years is < 1 or > 999)
                { hint.Text = l("Cards.AgeRequired"); age.Focus(); return; }
                result = new CardProject
                {
                    Name = input.Text.Trim(), Age = years, Beige = true,
                    Gender = sex.SelectedIndex switch { 1 => CardGender.Female, 2 => CardGender.Male, _ => CardGender.Unspecified },
                    ShapeOrigin = link
                };
            }
            dialog.DialogResult = true;
        });
        return dialog.ShowDialog() == true ? result : null;
    }
}
