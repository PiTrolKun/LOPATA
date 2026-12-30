using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.SongClip;
using ComboBox = System.Windows.Controls.ComboBox;
using Image = System.Windows.Controls.Image;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

internal sealed class SongClipCastWindow : Window
{
    internal const string Prefix = "SongClip.Cast.";
    internal SongClipReference? Result { get; private set; }
    internal bool OpenSaved { get; private set; }

    internal SongClipCastWindow(Window? owner, Func<string, string> localize, SongClipReference[] pictures,
        SongClipCast.Question question, Func<int, string> path, Func<int, string> hash, bool fork, bool canOpen)
    {
        Owner = owner;
        ShowInTaskbar = false;
        string L(string key) => localize(Prefix + key);
        string Part(string part) => localize("SongClip.DirRef.GroupPart." + part);
        var index = question.Index;
        var item = pictures[index];
        var card = item.Direction!;
        string Name(int i) => $"{i + 1} · " + (string.IsNullOrWhiteSpace(pictures[i].Direction!.Name)
            ? pictures[i].Description.Split('\n')[0] : pictures[i].Direction!.Name);
        MusicWishUi.PrepareWindow(this, L("Title"), Prefix + "Window", 780);
        Height = Math.Min(830, SystemParameters.WorkArea.Height * .92);
        var root = new DockPanel { Margin = new(18, 12, 18, 12) };
        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var actions = new WrapPanel();
        if (fork) footer.Children.Add(MusicWishUi.Text(L("Copy"), true));
        var warning = MusicWishUi.Text("");
        AutomationProperties.SetLiveSetting(warning, AutomationLiveSetting.Polite);
        footer.Children.Add(warning);
        footer.Children.Add(actions);
        var body = new StackPanel();
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body });
        Content = root;
        body.Children.Add(MusicWishUi.Text(string.Format(L(question.Reason), Name(index), card.CountInFrame), true));
        body.Children.Add(MusicWishUi.Text(item.Description));
        if (SongClipDirectionReference.Active(item) is { } reading)
            body.Children.Add(MusicWishUi.Text(reading.Visible));
        var grid = new Grid { Margin = new(0, 6, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var image = new Image { Height = 170, Stretch = System.Windows.Media.Stretch.Uniform };
        SongClipDirectionReferenceWindow.TryPreview(image, path(index));
        AutomationProperties.SetName(image, Name(index));
        grid.Children.Add(image);
        body.Children.Add(grid);

        void Accept(SongClipReference value)
        {
            Result = value;
            DialogResult = true;
        }
        Button Action(string key, Action click)
        {
            var button = MusicWishUi.Button(L(key), Prefix + key, () =>
            {
                try { click(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    warning.Text = L("Verify");
                }
            });
            button.Padding = new Thickness(12, 8, 12, 8);
            return button;
        }
        var portraits = question.Portraits;
        var detach = portraits.Any(i => pictures[i].Direction!.EntityId == card.EntityId);
        if (portraits.Length > 0)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var preview = new Image { Height = 170, Stretch = System.Windows.Media.Stretch.Uniform };
            Grid.SetColumn(preview, 1);
            grid.Children.Add(preview);
            var peer = Choice("Portrait", portraits.Select(Name));
            int Selected() => portraits[peer.SelectedIndex];
            peer.SelectionChanged += (_, _) =>
            {
                if (peer.SelectedIndex < 0) return;
                preview.Source = null;
                SongClipDirectionReferenceWindow.TryPreview(preview, path(Selected()));
                AutomationProperties.SetName(preview, Name(Selected()));
            };
            peer.SelectedIndex = Math.Max(0, Array.FindIndex(portraits,
                i => pictures[i].Direction!.EntityId == card.CastReview?.PortraitEntity));
            if (question.Reason == "Name")
            {
                body.Children.Add(Action("Same", () =>
                {
                    var identity = pictures[Selected()].Direction!.EntityId;
                    var linked = item with { Direction = card with { EntityId = identity, Reading = null } };
                    Accept(SongClipCast.Confirm(linked, hash(index)));
                }));
            }
            else
            {
                body.Children.Add(MusicWishUi.Text(L("Explain")));
                var positions = SongClipDirectionTraits.GroupParts.Skip(1).ToArray();
                var linked = Choice("Other", positions.Select(Part));
                var selected = Choice("Selected", positions.Select(Part));
                body.Children.Add(MusicWishUi.Text(L("NewName")));
                var name = new TextBox { MinHeight = 32, Margin = new(0, 2, 0, 4) };
                AutomationProperties.SetName(name, L("NewName"));
                AutomationProperties.SetAutomationId(name, Prefix + "NewName");
                body.Children.Add(name);
                var keep = MusicWishUi.Check(L("KeepRole"), false, _ => { });
                AutomationProperties.SetAutomationId(keep, Prefix + "KeepRole");
                body.Children.Add(keep);
                var apply = Action("Link", () =>
                {
                    var target = Selected();
                    Accept(SongClipCast.Link(item, pictures[target], positions[linked.SelectedIndex],
                        positions[selected.SelectedIndex], name.Text, keep.IsChecked == true, hash(index), hash(target)));
                });
                apply.IsEnabled = false;
                void Update(object sender, SelectionChangedEventArgs args) =>
                    apply.IsEnabled = linked.SelectedIndex >= 0 && selected.SelectedIndex >= 0 &&
                        linked.SelectedIndex != selected.SelectedIndex;
                linked.SelectionChanged += Update;
                selected.SelectionChanged += Update;
                if (card.CastReview?.PortraitPart is { } known)
                {
                    name.Text = card.Name;
                    keep.IsChecked = card.Role != "none" || card.CanSing;
                    selected.SelectedIndex = Array.IndexOf(positions, card.GroupPart);
                    linked.SelectedIndex = Array.IndexOf(positions, known);
                }
                body.Children.Add(apply);
            }
        }
        var alternatives = new WrapPanel { Margin = new(0, 8, 0, 4) };
        body.Children.Add(alternatives);
        if (card.Layout == "single" && question.Reason is "Count" or "Several")
            alternatives.Children.Add(Action("Whole", () => Accept(SongClipCast.Separate(item, hash(index), true, detach))));
        alternatives.Children.Add(Action(question.Reason == "Count" && card.Layout != "group"
            ? "One" : "Separate", () => Accept(SongClipCast.Separate(item, hash(index), false, detach))));
        if (canOpen)
            actions.Children.Add(Action("OpenSaved", () => { OpenSaved = true; DialogResult = true; }));
        var cancel = Action("Cancel", () => DialogResult = false);
        cancel.IsCancel = true;
        actions.Children.Add(cancel);

        ComboBox Choice(string key, IEnumerable<string> values)
        {
            body.Children.Add(MusicWishUi.Text(L(key)));
            var box = new ComboBox { MinHeight = 32, Margin = new(0, 2, 0, 6), ItemsSource = values.ToArray() };
            AutomationProperties.SetName(box, L(key));
            AutomationProperties.SetAutomationId(box, Prefix + key);
            body.Children.Add(box);
            return box;
        }
    }
}
