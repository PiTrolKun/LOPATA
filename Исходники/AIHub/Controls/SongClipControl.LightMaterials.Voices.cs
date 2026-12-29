using System.IO;
using System.Windows;
using System.Windows.Automation;
using AIHub.Services;
using AIHub.Services.SongClip;
using W = System.Windows.Controls;
using M = System.Windows.Media;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private LightSpan[] _voiceRanges = [];
    private readonly Stack<LightSpan[]> _voiceUndo = [];
    private readonly List<string[]> _voiceRecent = [];

    private void ResetVoiceEditor()
    {
        _voiceRanges = [];
        _voiceUndo.Clear();
        _voiceRecent.Clear();
    }

    private string VoiceLabel(LightSpan span) => span.Parts.Length == 0 ? MT("Silence") : string.Join(" + ", span.Parts);
    private static M.Color VoiceTint(string part) => part switch
    {
        _ when part.Contains('+') || part.Contains('→') => M.Color.FromRgb(29, 100, 103),
        _ when part.StartsWith('Ж') => M.Color.FromRgb(105, 61, 142),
        _ when part.StartsWith('М') => M.Color.FromRgb(34, 84, 146),
        _ => M.Color.FromRgb(72, 81, 107)
    };
    private string VoiceTime(LightSpan span) => MaterialTime(span.Start) + " – " + MaterialTime(span.End);
    private string VoiceReview() => string.Join(Environment.NewLine, Mat.Spans.Select(x =>
        VoiceTime(x) + " · " + VoiceLabel(x) + " · " + string.Join(", ", People.Where(c => c.Parts.Intersect(x.Parts).Any()).Select(CardName))));

    private void EditSongWords()
    {
        var lyrics = new W.TextBox { Text = _project.Lyrics, Height = 145, Padding = new(6) };
        var timing = new W.TextBox { Text = _project.Timings, Height = 145, Padding = new(6) };
        Multiline(lyrics, "Light.Materials.Lyrics");
        Multiline(timing, "Light.Materials.Timing");
        LiterarySpellChecking.Enable(lyrics, _l("VideoPrep.SpellingLanguage"));
        LiterarySpellChecking.Enable(timing, _l("VideoPrep.SpellingLanguage"));
        void Read(W.TextBox box)
        {
            var picker = new Microsoft.Win32.OpenFileDialog { Title = MT(box == lyrics ? "ImportText" : "ImportLrc"),
                Filter = MT("FileText") + "|*.txt;*.lrc", CheckFileExists = true };
            try
            {
                if (picker.ShowDialog(Window.GetWindow(box)) == true) box.Text = File.ReadAllText(picker.FileName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { System.Windows.MessageBox.Show(Window.GetWindow(box), e.Message); }
        }
        var editor = MS(MG((1, LightText(MT("Lyrics"))), (0, MB("ImportText", () => Read(lyrics)))), lyrics,
            MG((1, LightText(MT("Timing"))), (0, MB("ImportLrc", () => Read(timing)))), timing);
        if (!MaterialDialog(MT("EditText"), editor, "Save")) return;
        ApplySongWords(lyrics.Text, timing.Text);
    }

    private void ApplySongWords(string lyrics, string timing)
    {
        if (_project.Lyrics == lyrics && _project.Timings == timing) return;
        if (Mat.Spans.Count > 0)
        {
            if (!MaterialDialog(MT("TimingChanged"), MS(LightText(MT(Mat.SinglePerformer ? "SoloTiming" : "TimingHint")), LightText(VoiceReview(), 14)))) return;
            if (!Mat.SinglePerformer) Mat.Spans = Mat.Spans.Select(x => x with { Confirmed = false }).ToList();
        }
        bool changedTiming = _project.Timings != timing;
        if (changedTiming) Mat.CueEnds.Clear();
        _project.Lyrics = _lyrics.Text = lyrics;
        _project.Timings = _timings.Text = timing;
        ResetVoiceEditor();
        if (Mat.SinglePerformer)
        {
            if (changedTiming) Mat.AssignSinglePerformerLines(timing, replaceTiming: true);
        }
        else Mat.Lines(timing, suggest: true);
        LightChanged(); LightRefresh(); Checkpoint();
    }

    private async Task RecognizeLightSongAsync()
    {
        if (_materialImport) return;
        _materialImport = true;
        var project = _project;
        var original = project.Lyrics;
        try
        {
            LightNotice(MT("Recognizing"));
            var parts = new List<string>();
            for (double offset = 0; offset < Mat.Duration; offset += 360)
                parts.Add(await MusicSourceLyrics.RecognizeAsync(SongFile, ApplicationBackgroundOperations.ExitToken, offset, Mat.Duration));
            if (project != _project || project.LightPro?.Step != 2 || original != project.Lyrics || !IsLoaded) return;
            var text = new W.TextBox { Text = string.Join(Environment.NewLine, parts).Trim(), Height = 245 };
            Multiline(text, "Light.Materials.Recognized");
            LiterarySpellChecking.Enable(text, _l("VideoPrep.SpellingLanguage"));
            if (MaterialDialog(MT("Recognize"), MS(LightText(MT("Recognized")), text), "Save"))
                ApplySongWords(text.Text, project.Timings);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { LightNotice(_l(error.Message)); }
        finally { _materialImport = false; }
    }

    private void MarkVoice(string[]? ids)
    {
        if (_voiceRanges.Length == 0) { LightNotice(MT("SelectTime")); return; }
        _voiceUndo.Push(Mat.Spans.ToArray());
        Mat.Assign(_voiceRanges, ids);
        if (!Mat.SinglePerformer && ids is { Length: > 0 })
        {
            _voiceRecent.RemoveAll(x => x.SequenceEqual(ids));
            _voiceRecent.Insert(0, ids);
        }
        LightChanged(); LightRefresh();
    }

    private void ChooseVoices(string? newPart = null)
    {
        if (_voiceRanges.Length == 0) { LightNotice(MT("SelectTime")); return; }
        if (Mat.Parts.Count == 0) { LightNotice(MT("SelectPart")); return; }
        var marked = Mat.Spans.Where(x => _voiceRanges.Any(x.Overlaps)).SelectMany(x => x.Parts).ToHashSet();
        if (newPart != null) marked = [newPart];
        var choices = MS(LightText(MT("PickVoices")));
        foreach (var part in Mat.Parts)
            choices.Children.Add(MaterialChoice(part.Id + "   " + part.Name, marked.Contains(part.Id),
                active => { if (active) marked.Add(part.Id); else marked.Remove(part.Id); }));
        if (MaterialDialog(MT("Assign"), choices, "Apply") && marked.Count > 0)
            MarkVoice(Mat.Parts.Select(x => x.Id).Where(marked.Contains).ToArray());
    }

    private UIElement SongPartsPanel()
    {
        var sidebar = MS(MaterialSongCard(68), MH(MT("Parts")));
        var voices = MS();
        foreach (var part in Mat.Parts)
        {
            var spans = Mat.Spans.Where(x => x.Parts.Contains(part.Id)).ToArray();
            var listen = MB("Listen", () => _materialListen?.Invoke(spans, true), suffix: part.Id);
            listen.IsEnabled = spans.Length > 0;
            var remove = LightButton("×", () =>
            {
                if (!MaterialDialog(MT("RemoveVoice", part.Id),
                    LightText(string.Join(Environment.NewLine, spans.Select(VoiceTime))))) return;
                Mat.RemovePart(part.Id);
                ResetVoiceEditor();
                LightChanged(); LightRefresh();
            }, "Materials.RemoveVoice." + part.Id);
            remove.ToolTip = MT("Remove");
            if (Mat.SinglePerformer) remove.Visibility = Visibility.Collapsed;
            voices.Children.Add(MG((0, MaterialBadge(part.Id, VoiceTint(part.Id))), (1, MaterialInput("VoiceName", part.Name, x => part.Name = x, suffix: part.Id)),
                (0, remove)));
            voices.Children.Add(listen);
        }
        if (Mat.Parts.Count > 1)
        {
            var scroll = ScrollMaterial(voices);
            scroll.MaxHeight = 196;
            sidebar.Children.Add(scroll);
        }
        else sidebar.Children.Add(voices);
        sidebar.Children.Add(VoiceControls());
        return sidebar;
    }

    private UIElement MaterialVoicesPage()
    {
        var instrumental = MaterialChoice(MT("Instrumental"), Mat.Instrumental, value =>
        {
            if (value && Mat.Parts.Count > 0 && !MaterialDialog(MT("ClearVocals"), LightText(VoiceReview())))
            { LightRefresh(); return; }
            Mat.Instrumental = value;
            if (value)
            {
                foreach (var part in Mat.Parts.ToArray()) Mat.RemovePart(part.Id);
                Mat.Spans.Clear();
                ResetVoiceEditor();
            }
            LightChanged(); LightRefresh();
        });
        instrumental.IsEnabled = !Mat.SinglePerformer;
        if (Mat.Instrumental)
            return MS(MH(MT("Instrumental")), Panel(MS(MaterialSongCard(), MaterialPlayer(), instrumental, LightText(MT("NoVocalsHint")))));
        var lines = Mat.Lines(_project.Timings);
        var list = new W.ListBox { SelectionMode = W.SelectionMode.Extended,
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch, MaxHeight = 320, MinHeight = 138 };
        list.SetResourceReference(StyleProperty, "SettingsListBoxStyle");
        AutomationProperties.SetAutomationId(list, "SongClip.Light.Materials.Lines");
        W.ScrollViewer.SetHorizontalScrollBarVisibility(list, W.ScrollBarVisibility.Disabled);
        W.Grid Row(string start, string text, string voices, string status) =>
            MG((1.1, LightText(start, 14)), (3.4, LightText(text, 15)),
                (1.45, status.Length > 0 && voices.Length > 0 ? MaterialBadge(voices, VoiceTint(voices)) : LightText(voices, 14, true)),
                (1.3, LightText(status, 14)));
        foreach (var line in lines)
        {
            var linked = Mat.Spans.Where(line.Interval.Overlaps).ToList();
            var confirmed = linked.Count > 0 && linked.All(x => x.Confirmed)
                && linked.Sum(x => Math.Min(line.Interval.End, x.End) - Math.Max(line.Interval.Start, x.Start)) >= line.Interval.End - line.Interval.Start - .001;
            var voices = string.Join(" → ", linked.Select(VoiceLabel));
            var item = new W.ListBoxItem
            {
                Tag = line.Interval, HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
                Content = Row(MaterialTime(line.Interval.Start), line.Text, voices, linked.Count == 0 ? "—" : MT(confirmed ? "Verified" : "Suggestion")),
                ToolTip = string.Join(Environment.NewLine, linked.Select(x => VoiceTime(x) + " · " + VoiceLabel(x)))
            };
            AutomationProperties.SetName(item, line.Text + " " + voices);
            list.Items.Add(item);
            if (_voiceRanges.Any(x => line.Interval.Start == x.Start && line.Interval.End == x.End)) item.IsSelected = true;
        }
        if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);
        var count = LightText("", 14);
        var from = new W.TextBox { Width = 90, Margin = new(2), ToolTip = MT("TimeHint") };
        var to = new W.TextBox { Width = 90, Margin = new(2), ToolTip = MT("TimeHint") };
        AutomationProperties.SetName(from, MT("Start")); AutomationProperties.SetName(to, MT("End"));
        bool updating = false;
        void SetRange(LightSpan[] ranges)
        {
            _voiceRanges = ranges;
            from.Text = ranges.Length == 0 ? "" : MaterialTime(ranges[0].Start);
            to.Text = ranges.Length == 0 ? "" : MaterialTime(ranges[^1].End);
            count.Text = MT("Ranges", ranges.Length, ranges.Sum(x => x.End - x.Start));
            _materialListen?.Invoke(ranges, false);
        }
        list.SelectionChanged += (_, _) =>
        {
            if (!updating) SetRange(list.SelectedItems.Cast<W.ListBoxItem>().Select(x => (LightSpan)x.Tag).OrderBy(x => x.Start).ToArray());
        };
        void SetInterval(LightSpan range)
        {
            updating = true;
            list.UnselectAll();
            updating = false;
            SetRange([range]);
        }
        var ruler = MaterialPlayer(SetInterval);
        SetRange(_voiceRanges);
        var actions = MW(count);
        foreach (var ids in _voiceRecent.Take(3))
            actions.Children.Add(LightButton(string.Join(" + ", ids), () => MarkVoice(ids), "Materials.Recent." + string.Join(".", ids)));
        var undo = MB("Undo", () =>
        {
            if (_voiceUndo.TryPop(out var previous)) Mat.Spans = previous.ToList();
            LightChanged(); LightRefresh();
        });
        undo.IsEnabled = _voiceUndo.Count != 0;
        actions.Children.Add(undo);
        var uncertain = Mat.Spans.Where(x => !x.Confirmed).ToArray();
        if (uncertain.Length > 0)
        {
            actions.Children.Add(MB("PlayUncertain", () => _materialListen?.Invoke(uncertain, true)));
            actions.Children.Add(MB("CheckAll", () =>
            {
                _voiceUndo.Push(Mat.Spans.ToArray());
                Mat.Spans = Mat.Spans.Select(x => x with { Confirmed = true }).ToList();
                LightChanged(); LightRefresh();
            }));
        }
        var range = MW(LightText(MT("Start")), from, LightText(MT("End")), to, MB("Range", () =>
        {
            if (ParseMaterialTime(from.Text) is not { } a || ParseMaterialTime(to.Text) is not { } b || a >= b || b > Mat.Duration)
            { LightNotice(MT("TimeHint")); return; }
            SetInterval(new() { Start = a, End = b });
        }), MB("Silence", () => MarkVoice([])));
        var hint = Mat.SinglePerformer
            ? MT(lines.Count == 0 ? "SoloUntimed" : "SoloAssigned", Mat.Parts[0].Id) : MT("VoiceHint");
        var center = MS(MH(MT("Voices")), LightText(hint, 15),
            MW(MB("EditText", EditSongWords), MB("Recognize", () => _ = RecognizeLightSongAsync()), instrumental), Panel(MS(ruler, range)));
        if (lines.Count > 0)
        {
            center.Children.Add(Row(MT("Start"), MT("Timing"), MT("Assigned"), ""));
            center.Children.Add(list);
        }
        else
        {
            center.Children.Add(LightText(MT("NoTiming"), 14));
            center.Children.Add(ScrollMaterial(LightText(_project.Lyrics.Length == 0 ? MT("NoWords") : _project.Lyrics, 16)));
            ((W.ScrollViewer)center.Children[^1]).MaxHeight = 246;
        }
        center.Children.Add(actions);
        return MG((5, center), (2, Panel(SongPartsPanel())));
    }
}
