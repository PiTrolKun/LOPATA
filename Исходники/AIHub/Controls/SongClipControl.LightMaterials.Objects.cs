using System.Windows;
using AIHub.Services.SongClip;
using W = System.Windows.Controls;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private static readonly string[][] LightCategories =
    [
        ["location", "interior", "world", "building", "character", "crowd", "creature"],
        ["costume", "object", "makeup", "accessory", "vehicle", "prop", "instrument", "weapon"],
        ["light", "palette", "style", "weather", "mood", "composition", "camera", "motion", "custom"]
    ];

    private string ObjectTitle(LightCard card)
    {
        var same = Objects.Where(x => x.Category == card.Category).ToList();
        return MT("QueueTitle", MT("Category." + card.Category), same.IndexOf(card) + 1, same.Count);
    }

    private void SetObjectCount(string category, int count)
    {
        var items = Objects.Where(x => x.Category == category).ToList();
        if (items.Count(x => !x.Empty) > count)
        {
            LightRefresh();
            LightNotice(MT("Filled"));
            return;
        }
        foreach (var extra in items.Where(x => x.Empty).Reverse().Take(Math.Max(0, items.Count - count)))
            Mat.Cards.Remove(extra);
        if (count > items.Count)
        {
            var order = LightCategories.SelectMany(x => x).ToList();
            var next = Objects.FirstOrDefault(x => order.IndexOf(x.Category) > order.IndexOf(category));
            var index = next == null ? Mat.Cards.Count : Mat.Cards.IndexOf(next);
            for (var i = items.Count; i < count; ++i) Mat.Cards.Insert(index++, new() { Category = category });
        }
        LightChanged(); LightRefresh();
    }

    private UIElement ObjectQueue()
    {
        var list = MS(MH(MT("Queue")), LightText(MT("AllObjects", Objects.Count()), 14));
        foreach (var obj in Objects)
        {
            var title = string.IsNullOrWhiteSpace(obj.Name) ? ObjectTitle(obj) : obj.Name;
            var open = LightButton(title, () => { _lightObject = obj; LightRefresh(); }, "Materials.Open." + obj.Id, obj == _lightObject);
            var remove = LightButton("×", () => RemoveCard(obj), "Materials.Remove." + obj.Id);
            remove.ToolTip = MT("Remove");
            list.Children.Add(MG((1, open), (0, remove)));
        }
        if (_lightObject != null)
        {
            list.Children.Add(MB("EditQueue", () => { _lightObject = null; LightRefresh(); }));
            list.Children.Add(MB("NextCard", () =>
            {
                if (_lightObject == null || !_lightObject.Empty) { LightNotice(MT("Filled")); return; }
                var blank = _lightObject;
                Mat.Cards.Remove(blank);
                _lightObject = Objects.FirstOrDefault(x => x.Empty);
                LightChanged(); LightRefresh();
            }));
        }
        return list;
    }

    private UIElement MaterialChecklist()
    {
        UIElement Group(string heading, string[] categories)
        {
            var group = MS(LightText(MT(heading), 16, true));
            foreach (var category in categories)
            {
                var count = Objects.Count(x => x.Category == category);
                var check = MaterialChoice(MT("Category." + category), count > 0, on => SetObjectCount(category, on ? 1 : 0));
                check.Margin = new(3, 1, 3, 1);
                if (check.Content is W.TextBlock label) label.Margin = new(2, 1, 2, 1);
                var decrease = LightButton("−", () => SetObjectCount(category, count - 1), "Materials.Decrease." + category);
                decrease.IsEnabled = count > 0;
                var increase = LightButton("+", () => SetObjectCount(category, count + 1), "Materials.Increase." + category);
                foreach (var button in new[] { decrease, increase })
                {
                    button.Padding = new(6, 2, 6, 2);
                    button.MinWidth = 26;
                    button.MinHeight = 28;
                    button.Margin = new(1);
                }
                var number = LightText(count.ToString(), 15);
                number.VerticalAlignment = VerticalAlignment.Center;
                group.Children.Add(MG((1, check), (0, decrease), (0, number), (0, increase)));
            }
            return group;
        }
        var groups = Panel(MG((1, Group("WorldGroup", LightCategories[0])), (1, Group("StyleGroup", LightCategories[1])),
            (1, Group("CameraGroup", LightCategories[2]))));
        return MG((4, MS(MH(MT("Additional")), LightText(MT("HowMany")), groups, LightText(MT("SkipExtra"), 15))),
            (1.3, Panel(MS(MaterialSongCard(), ObjectQueue()))));
    }

    private UIElement MaterialObjectEditor(LightCard card)
    {
        var target = MaterialInput("Where", card.Target, x => card.Target = x, 2);
        var actions = MW();
        if (People.Any())
        {
            var combo = new W.ComboBox { Width = 190, MinHeight = 32, Margin = new(3), SelectedIndex = 0 };
            combo.Items.Add(MT("AttachTo"));
            var people = People.ToArray();
            foreach (var person in people)
                combo.Items.Add(string.Join(" · ", new[] { CardName(person), string.Join(" + ", person.Parts) }.Where(x => x.Length != 0)));
            combo.SelectedIndex = 0;
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedIndex <= 0) return;
                var text = combo.SelectedItem.ToString()!;
                if (card.Category == "costume") text += " · " + MT("AsClothes");
                target.Text = string.Join(Environment.NewLine, new[] { card.Target, text }.Where(x => x.Length > 0));
                combo.SelectedIndex = 0;
            };
            actions.Children.Add(combo);
        }
        actions.Children.Add(MB("AttachTime", () =>
        {
            var span = MaterialRange(null, null);
            if (span != null) target.Text = string.Join(" · ", new[] { card.Target, VoiceTime(span) }.Where(x => x.Length > 0));
        }));
        var fields = MS(LightText(MT("ObjectName")), MaterialInput("ObjectName", card.Name, x => card.Name = x),
            LightText(MT("Take")), MaterialInput("Take", card.Role, x => card.Role = x, 4), LightText(MT("Where")), target, actions,
            LightText(MT("Keep")), MaterialInput("Keep", card.Keep, x => card.Keep = x, 2));
        return MS(MH(ObjectTitle(card)), LightText(MT("ObjectHint"), 15),
            MG((3, Panel(MS(PhotoEditor(card), MaterialPlayer()))), (4, MS(Panel(fields), LightLayerEditor(card), Panel(EventEditor(card)))), (2.5, Panel(ObjectQueue()))));
    }

    private LightSpan? MaterialRange(double? start, double? end)
    {
        var from = new W.TextBox { Text = start.HasValue ? MaterialTime(start.Value) : "", Margin = new(4), MinHeight = 32 };
        var to = new W.TextBox { Text = end.HasValue ? MaterialTime(end.Value) : "", Margin = new(4), MinHeight = 32 };
        var lines = Mat.Lines(_project.Timings);
        var choices = new W.ComboBox { Margin = new(4), MinHeight = 32, MaxDropDownHeight = 280 };
        choices.Items.Add(MT("LinkLyrics"));
        foreach (var line in lines) choices.Items.Add(MaterialTime(line.Interval.Start) + " · " + line.Text);
        choices.SelectedIndex = 0;
        choices.SelectionChanged += (_, _) =>
        {
            if (choices.SelectedIndex <= 0) return;
            var selected = lines[choices.SelectedIndex - 1];
            from.Text = MaterialTime(selected.Interval.Start);
            to.Text = MaterialTime(selected.Interval.End);
        };
        var error = LightText(MT("TimeHint"), 14);
        var panel = MS(choices, MG((1, MS(LightText(MT("Start")), from)), (1, MS(LightText(MT("End")), to))), error);
        while (MaterialDialog(MT("TimeFragment"), panel))
        {
            if (ParseMaterialTime(from.Text) is { } a && ParseMaterialTime(to.Text) is { } b && a < b && b <= Mat.Duration)
                return new() { Start = a, End = b };
            if (panel.Parent is W.StackPanel holder) holder.Children.Remove(panel);
            error.Text = MT("RangeError") + " " + MT("TimeHint");
        }
        return null;
    }

    private UIElement EventEditor(LightCard card)
    {
        var body = MS(LightText(MT("EventTitle"), 17, true), LightText(MT("EventHint"), 14));
        foreach (var action in card.Events)
        {
            void Move(int delta)
            {
                var old = card.Events.IndexOf(action);
                Mat.MoveEvent(action, card.Events[old + delta]);
                LightChanged(); LightRefresh();
            }
            var up = LightButton("↑", () => Move(-1), "Materials.EventUp." + action.Id);
            var down = LightButton("↓", () => Move(1), "Materials.EventDown." + action.Id);
            up.IsEnabled = action != card.Events.First(); up.ToolTip = MT("Previous");
            down.IsEnabled = action != card.Events.Last(); down.ToolTip = MT("Later");
            var remove = MB("Remove", () => { card.Events.Remove(action); LightChanged(); LightRefresh(); }, suffix: action.Id);
            body.Children.Add(MG((1, LightText((card.Events.IndexOf(action) + 1) + ". " + MT("Event"), 16, true)), (0, MW(up, down, remove))));
            body.Children.Add(MaterialInput("Event", action.Action, x => action.Action = x, 2, action.Id));
            body.Children.Add(LightText(MT("Result"), 15));
            body.Children.Add(MaterialInput("Result", action.Result, x => action.Result = x, 2, action.Id));
            var time = action.Start is { } a && action.End is { } b ? MaterialTime(a) + " – " + MaterialTime(b) : MT("FreeTime");
            body.Children.Add(LightText(MT("When") + " · " + time, 15));
            var timing = MW(MB("AttachTime", () =>
            {
                if (MaterialRange(action.Start, action.End) is not { } target) return;
                action.Start = target.Start; action.End = target.End;
                LightChanged(); LightRefresh();
            }, suffix: action.Id));
            if (action.Start.HasValue)
                timing.Children.Add(MB("ClearTime", () =>
                {
                    action.Start = action.End = null;
                    LightChanged(); LightRefresh();
                }, suffix: action.Id));
            body.Children.Add(timing);
        }
        body.Children.Add(MB("AddEvent", () => { Mat.AddEvent(card); LightChanged(); LightRefresh(); }));
        return body;
    }

    private W.StackPanel RequiredOrder()
    {
        var list = MS(LightText(MT("EventTitle"), 17, true));
        var all = Mat.OrderedEvents();
        foreach (var current in all)
        {
            var index = all.IndexOf(current);
            void Move(int delta)
            {
                Mat.MoveEvent(current, all[index + delta]);
                LightChanged(); LightRefresh();
            }
            var up = LightButton("↑", () => Move(-1), "Materials.OrderUp." + current.Id);
            var down = LightButton("↓", () => Move(1), "Materials.OrderDown." + current.Id);
            up.IsEnabled = index > 0; up.ToolTip = MT("Previous");
            down.IsEnabled = index + 1 < all.Count; down.ToolTip = MT("Later");
            var card = Mat.Cards.First(x => x.Events.Contains(current));
            var when = current.Start is { } a && current.End is { } b ? MaterialTime(a) + " – " + MaterialTime(b) : MT("FreeTime");
            var eventText = string.Join(" · ", new[] { CardName(card), current.Action, current.Result, when }.Where(x => x.Length != 0));
            list.Children.Add(MG((1, LightText((index + 1) + ". " + eventText, 15)), (0, MW(up, down))));
        }
        return list;
    }
}
