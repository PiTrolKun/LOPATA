using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using AIHub.Services.SongClip;
using W = System.Windows.Controls;
using M = System.Windows.Media;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private LightProMaterials Mat => Light.Materials;
    private LightProMaterials? _materialOwner;
    private bool _materialImport;
    private LightCard? _lightPerson, _lightObject;
    private IEnumerable<LightCard> People => Mat.Cards.Where(x => x.Category == "performer");
    private IEnumerable<LightCard> Objects => Mat.Cards.Where(x => x.Category != "performer");
    private string MT(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, _l("SongClip.Light.Materials." + key), args);
    private W.TextBlock MH(string text) => LightText(text, 21, true);
    private W.TextBlock MaterialHint(string text)
    {
        var hint = LightText(text, 15);
        hint.SetResourceReference(W.TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return hint;
    }

    private W.Border MaterialBadge(string text, M.Color tint, double size = 14)
    {
        var caption = LightText(text, size, true);
        caption.Foreground = M.Brushes.White;
        caption.TextAlignment = TextAlignment.Center;
        caption.Margin = new(7, 3, 7, 3);
        return new W.Border
        {
            Child = caption, Background = new M.SolidColorBrush(tint), Margin = new(4), CornerRadius = new(5),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = System.Windows.HorizontalAlignment.Left
        };
    }
    private W.Button MB(string key, Action action, bool primary = false, string suffix = "") =>
        LightButton(MT(key), action, "Materials." + key + suffix, primary);
    private static W.StackPanel MS(params UIElement[] children)
    {
        var stack = new W.StackPanel();
        foreach (var child in children) stack.Children.Add(child);
        return stack;
    }
    private static W.WrapPanel MW(params UIElement[] children)
    {
        var wrap = new W.WrapPanel();
        foreach (var child in children) wrap.Children.Add(child);
        return wrap;
    }
    private static W.Grid MG(params (double Width, UIElement Child)[] items)
    {
        var grid = new W.Grid();
        foreach (var item in items)
        {
            grid.ColumnDefinitions.Add(new() { Width = item.Width > 0 ? new(item.Width, GridUnitType.Star) : GridLength.Auto });
            W.Grid.SetColumn(item.Child, grid.Children.Count);
            grid.Children.Add(item.Child);
        }
        return grid;
    }
    private static W.ScrollViewer ScrollMaterial(UIElement page) => new()
    {
        Content = page, HorizontalScrollBarVisibility = W.ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = W.ScrollBarVisibility.Auto, Padding = new(0, 3, 5, 6)
    };
    private W.TextBox MaterialInput(string key, string value, Action<string> write, int lines = 1, string suffix = "")
    {
        var field = new W.TextBox { Text = value, MinHeight = 34, Padding = new(6), Margin = new(3),
            TextWrapping = TextWrapping.Wrap, AcceptsReturn = lines > 1, MinLines = lines, MaxLines = Math.Max(2, lines + 2),
            VerticalScrollBarVisibility = W.ScrollBarVisibility.Auto };
        AutomationProperties.SetAutomationId(field, "SongClip.Light.Materials." + key + suffix);
        AutomationProperties.SetName(field, MT(key));
        LiterarySpellChecking.Enable(field, _l("VideoPrep.SpellingLanguage"));
        field.TextChanged += (_, _) => { write(field.Text); LightChanged(); };
        return field;
    }
    private W.CheckBox MaterialChoice(string text, bool initial, Action<bool> change)
    {
        var check = new W.CheckBox { Content = LightText(text, 15), IsChecked = initial, Margin = new(4), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(check, text);
        check.Click += (_, _) => change(check.IsChecked == true);
        return check;
    }
    private bool MaterialDialog(string title, UIElement body, string ok = "Ok")
    {
        var owner = Window.GetWindow(this);
        var dialog = LightDialog(owner, title, Math.Clamp(owner.ActualWidth * .78, 340, 540));
        dialog.ResizeMode = ResizeMode.CanResize;
        dialog.MaxHeight = Math.Max(320, owner.ActualHeight * .88);
        dialog.SetResourceReference(Window.BackgroundProperty, "PanelBrush");
        var confirm = MB(ok, () => dialog.DialogResult = true, true);
        confirm.IsDefault = true;
        var cancel = MB("Cancel", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        var buttons = MW(cancel, confirm);
        buttons.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        dialog.Content = ScrollMaterial(Panel(MS(MH(title), body, buttons)));
        try { return dialog.ShowDialog() == true; }
        finally { LiterarySpellChecking.ReleaseTree(body); }
    }

    private void EnsureMaterialOwner()
    {
        if (_materialOwner != Mat)
        {
            _materialOwner = Mat;
            _lightPerson = _lightObject = null;
            ResetVoiceEditor();
            ResetLightAudio();
        }
    }

    private UIElement LightMaterialPage(int step)
    {
        EnsureMaterialOwner();
        return ScrollMaterial(step switch
        {
            1 => MaterialSongPage(),
            2 => MaterialVoicesPage(),
            3 => _lightPerson is null ? MaterialCastPage() : MaterialPersonEditor(_lightPerson),
            4 => _lightObject is null ? MaterialChecklist() : MaterialObjectEditor(_lightObject),
            _ => MaterialReviewPage()
        });
    }

    private bool LightMaterialBack(int step)
    {
        if (_materialImport) { LightNotice(MT("Busy")); return true; }
        if (step == 3 && _lightPerson != null)
        {
            LightProRevisit.Cancel(Mat, _lightPerson);
            _lightPerson = null;
            LightSaveLater();
            LightRefresh();
            return true;
        }
        if (step == 4 && _lightObject != null)
        {
            _lightObject = Objects.TakeWhile(x => x != _lightObject).LastOrDefault();
            LightRefresh();
            return true;
        }
        return false;
    }

    private void LightAddMissingMaterial()
    {
        if (_materialImport || _lightWorking || Light.Step is < 6 or > 8) return;
        Light.MaterialReturnStep = Light.Step;
        _lightPerson = _lightObject = null;
        LightGo(3);
    }

    private async Task<bool> LightMaterialNextAsync(int step)
    {
        if (step == 1 && string.IsNullOrEmpty(_project.Song))
        {
            await ChooseLightSongAsync(false);
            // Let the author check the title, song data and timing before leaving step one.
            return false;
        }
        bool advance = AdvanceMaterials(step);
        if (!Checkpoint()) return false;
        return advance;
    }

    private string LightMaterialNextTitle(int step) => step switch
    {
        1 => MT(string.IsNullOrEmpty(_project.Song) ? "Local" : "Upcoming"),
        2 => MT("NextCast"),
        3 when _lightPerson == null => MT("NextObjects"),
        3 => _lightPerson.SelectedParts.Length == 0 ? MT("SaveCard") : MT("Bind", string.Join(" + ", _lightPerson.SelectedParts)),
        4 when _lightObject == null && Objects.Any(x => x.Empty) => MT("StartQueue"),
        4 when _lightObject != null && Objects.Any(x => x != _lightObject && x.Empty) => MT("NextObject"),
        4 => MT("NextReview"),
        _ => MT("Confirmed")
    };

    private bool AdvanceMaterials(int step)
    {
        bool Warn(string key) { LightNotice(MT(key)); return false; }
        if (_materialImport) return Warn("Busy");
        if (string.IsNullOrEmpty(_project.Song)) return Warn("NeedSong");
        if (step == 1 && string.IsNullOrWhiteSpace(_project.Name)) return Warn("NeedName");
        if (step == 2)
        {
            if (!(Mat.Duration > 0)) return Warn("NeedTime");
            if (!Mat.Instrumental && string.IsNullOrWhiteSpace(_project.Lyrics))
            {
                var lines = Mat.Lines(_project.Timings);
                if (lines.Count == 0) return Warn("NeedText");
                _project.Lyrics = _lyrics.Text = string.Join(Environment.NewLine, lines.Select(x => x.Text));
                LightChanged();
            }
        }
        if (step == 3 && _lightPerson != null)
        {
            if (_lightPerson.ProposedParts is { } saved && _lightPerson.Parts.ToHashSet().SetEquals(saved))
                _lightPerson.ProposedParts = null;
            if (_lightPerson.ProposedParts is { } ids)
            {
                var previous = People.Where(x => x != _lightPerson && x.Parts.Intersect(ids).Any()).ToArray();
                if (previous.Length > 0 && !MaterialDialog(MT("MoveVoice", string.Join(" + ", ids)),
                    MS(LightText(string.Join(Environment.NewLine, previous.Select(x =>
                        string.Join(" + ", x.Parts.Intersect(ids)) + " · " + MT("Already", CardName(x))))), LightText(MT("MoveWarning")))))
                    return false;
                Mat.Bind(_lightPerson, ids);
                LightChanged();
            }
            if (!FinishCard(_lightPerson)) return false;
            _lightPerson = null; LightRefresh(); return false;
        }
        if (step == 3 && People.FirstOrDefault(c => c.ProposedParts != null) is { } pending)
        {
            _lightPerson = pending; LightRefresh(); return false;
        }
        if (step == 4)
        {
            if (_lightObject != null && !FinishCard(_lightObject)) return false;
            // A return from a creative question must not reopen every completed card.
            _lightObject = Objects.FirstOrDefault(x => x.Empty);
            if (_lightObject != null) { LightRefresh(); return false; }
        }
        if (step is 3 or 4)
        {
            foreach (var card in (step == 3 ? People : Objects))
                if (!FinishCard(card))
                {
                    if (step == 3) _lightPerson = card; else _lightObject = card;
                    LightRefresh(); return false;
                }
            UpdateLightReferences();
        }
        return true;
    }

    private UIElement MaterialReviewPage()
    {
        var entries = new W.WrapPanel();
        foreach (var card in Mat.Cards)
        {
            var title = CardName(card);
            var view = MS(MaterialPhoto(card.Files.FirstOrDefault(), 78), LightText(title, 14));
            view.Width = 108;
            entries.Children.Add(view);
        }
        string Show(IEnumerable<string> lines)
        {
            var text = string.Join(Environment.NewLine, lines);
            return text.Length == 0 ? MT("NoInfo") : text;
        }
        W.Grid Row(int step, string key, string text) => MG((1, LightText(MT(key), 16, true)), (2, LightText(text)),
            (0, MB("Edit", () => LightGo(step), suffix: step.ToString(CultureInfo.InvariantCulture))));
        var concerns = new List<string>();
        var unknown = Mat.Spans.Count(x => !x.Confirmed);
        var missing = Mat.Parts.Where(p => !Mat.Spans.Any(x => x.Parts.Contains(p.Id))).Select(p => p.Id).ToArray();
        if (!Mat.Instrumental)
        {
            if (unknown > 0) concerns.Add(MT("UncertainParts", unknown));
            if (missing.Length > 0) concerns.Add(MT("NoLines", string.Join(", ", missing)));
            if (Mat.Spans.Count == 0) concerns.Add(MT("NoVoices"));
            else if (!Mat.SinglePerformer && Mat.Spans.Sum(x => x.End - x.Start) < Mat.Duration - .01) concerns.Add(MT("UnknownVoice"));
        }
        foreach (var card in Mat.Cards.Where(c => c.Files.Length > 0 && string.IsNullOrWhiteSpace(c.Description)))
            concerns.Add(CardName(card) + " · " + MT("NoDetails"));
        var summary = MS(MH(MT("ReviewPlot")), LightText(string.IsNullOrWhiteSpace(Light.MaterialSummary) ? MT("Unavailable") : Light.MaterialSummary, 17));
        if (concerns.Count > 0) summary.Children.Add(Panel(MS(LightText(MT("Uncertain"), 16, true), LightText(Show(concerns)))));
        summary.Children.Add(Panel(MS(
            Row(2, "SongVoices", Mat.Instrumental ? MT("Instrumental") : Show(Mat.Parts.Select(p => p.Id + " · " + p.Name))),
            Row(3, "Who'sOn", Show(People.Select(p => CardName(p) + " · " + string.Join(" + ", p.Parts)))),
            Row(4, "WorldObjects", Show(Objects.Select(c => CardName(c) + " · " + c.Target))))));
        if (Mat.Cards.Any(x => x.Events.Count > 0)) summary.Children.Add(Panel(RequiredOrder()));
        summary.Children.Add(MH(MT("Correction")));
        summary.Children.Add(LightText(MT("ReviewHint"), 14));
        summary.Children.Add(MaterialInput("Correction", Mat.Correction, x => Mat.Correction = x, 3));
        return MG((5, summary), (2, Panel(MS(MaterialSongCard(), MH(MT("Collected")), entries, MB("AddMaterial", () => LightGo(4))))));
    }
}
