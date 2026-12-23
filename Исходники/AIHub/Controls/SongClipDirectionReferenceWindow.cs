using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using Image = System.Windows.Controls.Image;
using Panel = System.Windows.Controls.Panel;

namespace AIHub.Controls;

internal sealed partial class SongClipDirectionReferenceWindow : Window
{
    internal const string Prefix = "SongClip.DirRef.";
    private readonly Func<string, string> _l;
    private readonly SongClipReference _source;
    private readonly SongClipDirectionCard _initial;
    private readonly TextBox _description, _name, _age, _views, _subjects, _count, _appear, _rules, _notes;
    private readonly ComboBox _kind, _layout, _strict, _role, _gender, _identity;
    private readonly CheckBox _sing, _speak, _play, _dance, _copies, _lead;
    private readonly StackPanel _participants = new();
    private readonly TextBlock _summary = MusicWishUi.Text("");
    private readonly TextBlock _problem = MusicWishUi.Text("");
    private readonly Expander _advanced;
    private TextBox? _invalidField;
    private readonly Button _save;
    internal bool Analyze { get; private set; }
    internal SongClipReference Saved { get; private set; }

    internal SongClipDirectionReferenceWindow(Window? owner, Func<string, string> localize, string path,
        SongClipReference source, SongClipReference[] others, bool editing)
    {
        if (owner is not null) Owner = owner;
        _l = localize;
        _source = Saved = source;
        _initial = source.Direction ?? new() { Role = "leadVocal", CanSing = true };
        MusicWishUi.PrepareWindow(this, L("Title"), Prefix + "Window", 780);
        Height = Math.Min(820, SystemParameters.WorkArea.Height * .92);
        var page = new DockPanel { Margin = new(18, 12, 18, 14) };
        var footer = new StackPanel();
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        _save = MusicWishUi.Button(editing ? L("Save") : _l("SongClip.ReferenceAdd"), Prefix + "Save", Save);
        var cancel = MusicWishUi.Button(_l("SongClip.ReferenceCancel"), Prefix + "Cancel", () => DialogResult = false);
        cancel.IsCancel = true;
        foreach (var b in new[] { _save, cancel })
        {
            b.Padding = new Thickness(14, 8, 14, 8);
            b.MinWidth = 110;
            actions.Children.Add(b);
        }
        AutomationProperties.SetAutomationId(_problem, Prefix + "Problem");
        AutomationProperties.SetLiveSetting(_problem, AutomationLiveSetting.Polite);
        footer.Children.Add(_problem);
        footer.Children.Add(actions);
        DockPanel.SetDock(footer, Dock.Bottom); page.Children.Add(footer);
        var body = new StackPanel();
        var header = new DockPanel { Margin = new(0, 0, 0, 6) };
        var preview = new Image { Width = 146, Height = 115, Stretch = Stretch.Uniform, Margin = new(0, 0, 16, 0) };
        TryPreview(preview, path);
        DockPanel.SetDock(preview, Dock.Left); header.Children.Add(preview);
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(MusicWishUi.Text(Path.GetFileName(path), true));
        info.Children.Add(_summary);
        header.Children.Add(info);
        body.Children.Add(header);

        _kind = Choice("Category", SongClipDirectionReference.Categories, _initial.Category);
        if (editing && source.Kind.Length == 0)
        {
            _kind.Items.Insert(0, new ComboBoxItem { Tag = "", Content = _l("SongClip.ReferenceUnspecified") });
            _kind.SelectedIndex = 0;
        }
        _layout = Choice("Layout", SongClipDirectionReference.Layouts, _initial.Layout);
        _strict = Choice("Fidelity", SongClipDirectionReference.Fidelities, _initial.Fidelity);
        body.Children.Add(Row("Category", _kind));
        body.Children.Add(Row("Layout", _layout));
        body.Children.Add(Row("Fidelity", _strict));
        body.Children.Add(MusicWishUi.Text(L("FidelityHint")));
        _description = Field("Description", source.Description, 76);
        body.Children.Add(MusicWishUi.Text(_l("SongClip.ReferenceRoleQuestion")));
        body.Children.Add(_description);

        var advanced = new StackPanel();
        _identity = Choice("Identity", [], "");
        _identity.Items.Add(new ComboBoxItem { Tag = "", Content = L("Independent") });
        foreach (var group in others.Where(x => x.File != source.File && x.Direction is not null)
                     .GroupBy(x => x.Direction!.EntityId))
        {
            var first = group.First();
            _identity.Items.Add(new ComboBoxItem { Tag = group.Key, Content = string.IsNullOrWhiteSpace(first.Direction!.Name)
                ? first.Description.Split('\n')[0] : first.Direction.Name });
        }
        _identity.SelectedIndex = Math.Max(0, _identity.Items.Cast<ComboBoxItem>().ToList()
            .FindIndex(item => (string)item.Tag == _initial.EntityId));
        if (_identity.Items.Count > 1) advanced.Children.Add(Row("Identity", _identity));
        _name = Field("Name", _initial.Name);
        _views = Field("Views", _initial.Views?.ToString() ?? "");
        _subjects = Field("Subjects", _initial.Subjects?.ToString() ?? "");
        _count = Field("Count", _initial.CountInFrame);
        _appear = Field("Appear", _initial.Appearances, 58);
        _rules = Field("Rules", _initial.Rules, 68);
        _notes = Field("Notes", _initial.Notes, 82);
        _age = Field("Age", _initial.Age);
        _role = Choice("Role", SongClipDirectionReference.Roles, _initial.Role);
        _gender = Choice("Gender", SongClipDirectionReference.Genders, _initial.Gender);
        advanced.Children.Add(Row("Name", _name));
        advanced.Children.Add(MusicWishUi.Text(L("OnImage"), true));
        advanced.Children.Add(Row("Views", _views));
        advanced.Children.Add(Row("Subjects", _subjects));
        AddGroupPart(advanced);
        advanced.Children.Add(MusicWishUi.Text(L("Example")));
        advanced.Children.Add(MusicWishUi.Text(L("InClip"), true));
        advanced.Children.Add(Row("Count", _count));
        advanced.Children.Add(MusicWishUi.Text(L("CountHint")));
        _participants.Children.Add(Row("Role", _role));
        _participants.Children.Add(Row("Gender", _gender));
        _participants.Children.Add(Row("Age", _age));
        var options = new WrapPanel { Margin = new(0, 5, 0, 5) };
        _lead = Check("Lead", _initial.Lead, options);
        _sing = Check("Sing", _initial.CanSing, options);
        _speak = Check("Speak", _initial.CanSpeak, options);
        _play = Check("Play", _initial.CanPlay, options);
        _dance = Check("Dance", _initial.CanDance, options);
        _copies = Check("Copies", _initial.CanDuplicate, options);
        _participants.Children.Add(options);
        advanced.Children.Add(_participants);
        advanced.Children.Add(Row("Appear", _appear));
        advanced.Children.Add(Row("Rules", _rules));
        advanced.Children.Add(MusicWishUi.Text(L("RulesHint")));
        AddTraits(advanced);
        _advanced = new Expander { Header = L("Advanced"), Content = advanced, Margin = new(0, 10, 0, 6) };
        _advanced.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(_advanced, Prefix + "Advanced");
        body.Children.Add(_advanced);
        if (SongClipDirectionReference.Active(source) is { } known)
        {
            body.Children.Add(MusicWishUi.Text(L("AI"), true));
            foreach (var (key, value) in new[] { ("Visible", known.Visible), ("Details", known.Details), ("Possible", known.Possible), ("Unknown", known.Unknown) })
                if (!string.IsNullOrWhiteSpace(value)) body.Children.Add(MusicWishUi.Text(L(key) + " · " + value));
        }
        body.Children.Add(MusicWishUi.Text(L("Notes")));
        body.Children.Add(_notes);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body };
        page.Children.Add(scroll);
        Content = page;
        _description.TextChanged += (_, _) => Refresh();
        _layout.SelectionChanged += (_, _) => { _subjects.Clear(); _views.Clear(); Refresh(); };
        _role.SelectionChanged += (_, _) => {
            var role = Code(_role);
            _sing.IsChecked = SongClipDirectionReference.Vocal(role);
            if (role == "instrument") _play.IsChecked = true;
            if (role == "dance") _dance.IsChecked = true;
            Refresh();
        };
        _kind.SelectionChanged += (_, _) => {
            var type = Code(_kind);
            _lead.IsChecked = type == "lead";
            _copies.IsChecked = _speak.IsChecked = _play.IsChecked = _dance.IsChecked = false;
            Select(_role, type == "performer" ? "leadVocal" : "none");
            if (type == "crowd") Select(_layout, "group");
            Refresh();
        };
        _strict.SelectionChanged += (_, _) => Refresh();
        _sing.Click += (_, _) => Refresh();
        _views.TextChanged += (_, _) => Refresh();
        _subjects.TextChanged += (_, _) => Refresh();
        _identity.SelectionChanged += (_, _) => {
            var peer = others.FirstOrDefault(x => x.Direction?.EntityId == Code(_identity))?.Direction;
            if (peer is null) return;
            Select(_kind, peer.Category); Select(_gender, peer.Gender); Select(_role, peer.Role);
            _name.Text = peer.Name; _age.Text = peer.Age; _sing.IsChecked = peer.CanSing;
            _speak.IsChecked = peer.CanSpeak; _play.IsChecked = peer.CanPlay; _dance.IsChecked = peer.CanDance;
            _lead.IsChecked = peer.Lead; _copies.IsChecked = peer.CanDuplicate;
            Refresh();
        };
        Loaded += (_, _) => LiterarySpellChecking.Enable(_description, _l("VideoPrep.SpellingLanguage"));
        Closed += (_, _) => LiterarySpellChecking.ReleaseTree(body);
        Refresh();
    }

    private string L(string key) => _l(Prefix + key);

    private ComboBox Choice(string key, IEnumerable<string> values, string value)
    {
        var box = new ComboBox { MinHeight = 32, Margin = new(2) };
        Identify(box, key);
        foreach (var code in values)
            box.Items.Add(new ComboBoxItem { Tag = code, Content = L((key.StartsWith("Trait.") ? "Fidelity" : key) + "." + code) });
        Select(box, value);
        return box;
    }

    private static void Select(ComboBox box, string value) =>
        box.SelectedItem = box.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == value);
    private static string Code(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private TextBox Field(string key, string value, int height = 32)
    {
        var box = new TextBox { MinHeight = height, Text = value, Margin = new(2), MaxHeight = height == 32 ? 50 : 210,
            AcceptsReturn = height > 32, TextWrapping = height > 32 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = height > 32 ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled };
        Identify(box, key);
        return box;
    }

    private CheckBox Check(string key, bool value, Panel panel)
    {
        var box = MusicWishUi.Check(L(key), value, _ => { });
        box.Margin = new(0, 0, 16, 0);
        Identify(box, key); panel.Children.Add(box); return box;
    }

    private void Identify(FrameworkElement element, string key)
    {
        AutomationProperties.SetAutomationId(element, Prefix + key);
        AutomationProperties.SetName(element, L(key));
    }

    private DockPanel Row(string key, FrameworkElement control)
    {
        var row = new DockPanel();
        var label = MusicWishUi.Text(L(key));
        label.Width = 205;
        label.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        row.Children.Add(control);
        return row;
    }

    internal static void TryPreview(Image image, string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 370;
            bitmap.StreamSource = input;
            bitmap.EndInit();
            bitmap.Freeze();
            image.Source = bitmap;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException
            or FileFormatException or ArgumentException or System.Runtime.InteropServices.COMException) { }
    }
}
