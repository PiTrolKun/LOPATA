using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using AIHub.Services.SongClip;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

internal sealed partial class SongClipScreenwriterControl
{
    private const string ScorePrefix = "SongClip.Screenwriter.Score.";
    private static TextDecorationCollection ScoreLine() => [new TextDecoration(TextDecorationLocation.Underline,
        new Pen(Brushes.IndianRed, 2), 1, TextDecorationUnit.Pixel, TextDecorationUnit.Pixel)];

    // Draw on top of the original TextBox. Replacing the document or inserting
    // characters for a deletion would disturb selection, undo and the prompt sent to H3.
    private sealed class ScoreUnderline(TextBox target) : Adorner(target)
    {
        internal readonly List<(int Start, int Length)> Marks = [];

        protected override void OnRender(DrawingContext dc)
        {
            var editor = (TextBox)AdornedElement;
            if (Marks.Count == 0 || !editor.IsLoaded) return;
            var first = editor.GetFirstVisibleLineIndex();
            var last = editor.GetLastVisibleLineIndex();
            if (first < 0 || last < first) return;
            var pen = new Pen(Brushes.IndianRed, 2);
            dc.PushClip(new RectangleGeometry(new Rect(editor.RenderSize)));
            foreach (var (start, length) in Marks)
            {
                if (start + length > editor.Text.Length) continue;
                if (length == 0)
                {
                    var gap = editor.GetRectFromCharacterIndex(start);
                    if (!gap.IsEmpty) dc.DrawLine(pen, new(gap.X - 3, gap.Bottom), new(gap.X + 4, gap.Bottom));
                    continue;
                }
                for (var line = first; line <= last; line++)
                {
                    var begin = editor.GetCharacterIndexFromLineIndex(line);
                    var end = begin + editor.GetLineLength(line);
                    var left = Math.Max(begin, start);
                    var right = Math.Min(end, start + length);
                    if (left >= right) continue;
                    var a = editor.GetRectFromCharacterIndex(left);
                    var b = editor.GetRectFromCharacterIndex(right - 1, true);
                    if (!a.IsEmpty && !b.IsEmpty) dc.DrawLine(pen, new(a.X, a.Bottom), new(b.X, a.Bottom));
                }
            }
            dc.Pop();
        }
    }

    private sealed class ScoreRow(TextBox editor)
    {
        internal StackPanel Marks { get; } = new();
        internal (SongClipMontageShot Shot, string Display, string Label, int Count)? Last;
        private ScoreUnderline? _lines;
        private AdornerLayer? _layer;

        internal ScoreUnderline Underline()
        {
            if (_lines is not null) return _lines;
            _lines = new ScoreUnderline(editor) { IsHitTestVisible = false };
            editor.Loaded += (_, _) => Attach();
            editor.Unloaded += (_, _) => { _layer?.Remove(_lines); _layer = null; };
            editor.SizeChanged += (_, _) => _lines.InvalidateVisual();
            editor.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => _lines.InvalidateVisual()));
            if (editor.IsLoaded) Attach();
            return _lines;

            void Attach()
            {
                if (_layer is not null) return;
                _layer = AdornerLayer.GetAdornerLayer(editor);
                _layer?.Add(_lines);
            }
        }
    }

    private void RefreshScore(ScoreRow row, SongClipScriptVersion version, SongClipMontageShot shot,
        TextBox editor, SceneReferenceRow references)
    {
        if (!version.Complete || version.ScoreChanges.Count == 0) return;
        var stamp = (shot, editor.Text, T("ScoreFixed"), version.ScoreChanges.Count);
        if (row.Last == stamp) return;
        row.Last = stamp;
        var changes = version.ScoreChanges.Where(edit => edit.Scene == shot.Index).ToArray();
        if (changes.Length == 0) return;
        var lines = row.Underline();
        lines.Marks.Clear();
        row.Marks.Children.Clear();
        var pictureChange = changes.Any(edit => edit.LinksChanged());
        references.Summary.TextDecorations = pictureChange ? ScoreLine() : null;
        var number = 0;
        foreach (var change in changes)
        {
            var corrected = change.Corrected();
            var conflict = corrected && change.Restore(shot) is null;
            var state = T(corrected && !conflict ? "ScoreFixed" : "ScoreAttention");
            var marked = change.Before.Prompt != change.After.Prompt || !corrected;
            var fragment = change.Fragment();
            var location = marked ? change.Locate(shot.Prompt) : -1;
            if (editor.Text == shot.Prompt && location >= 0 && (corrected || fragment.After.Length > 0))
                lines.Marks.Add((location, fragment.After.Length));
            var text = marked ? ScoreExcerpt(change, false) : MusicWishUi.Text(T("ManageReferences"));
            if (!marked) text.TextDecorations = ScoreLine();
            var reason = _l(change.Reason);
            var button = ButtonFor(corrected && !conflict ? "ScoreFixed" : "ScoreAttention",
                () => InspectScore(version, change));
            button.ToolTip = reason;
            AutomationProperties.SetAutomationId(button, $"{ScorePrefix}{shot.Index}.{++number}");
            AutomationProperties.SetName(button, $"{state} · {T("Scene")} {shot.Index} · {reason}");
            var panel = new DockPanel();
            panel.Children.Add(button);
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Margin = new(8, 2, 0, 3);
            panel.Children.Add(text);
            row.Marks.Children.Add(panel);
        }
        lines.InvalidateVisual();
    }

    private TextBlock ScoreExcerpt(SongClipScoreChange edit, bool original)
    {
        var span = edit.Fragment();
        var prompt = original ? edit.Before.Prompt : edit.After.Prompt;
        var selection = original ? span.Before : span.After;
        if (!edit.Corrected() && selection.Length == 0) return MusicWishUi.Text(_l(edit.Reason));
        var end = span.Start + selection.Length;
        var from = Math.Max(0, span.Start - 40);
        var to = Math.Min(prompt.Length, end + 40);
        if (from > 0 && char.IsLowSurrogate(prompt[from])) from--;
        if (to < prompt.Length && char.IsLowSurrogate(prompt[to])) to++;
        var result = MusicWishUi.Text("");
        result.Inlines.Add((from > 0 ? "…" : "") + prompt[from..span.Start]);
        result.Inlines.Add(new Run(selection.Length == 0 ? T(original ? "ScoreInsertion" : "ScoreDeletion") : selection)
            { TextDecorations = ScoreLine(), FontWeight = FontWeights.SemiBold });
        result.Inlines.Add(prompt[end..to] + (to < prompt.Length ? "…" : ""));
        return result;
    }

    private void InspectScore(SongClipScriptVersion version, SongClipScoreChange edit)
    {
        if (_script.State?.Selected != version) return;
        var dialog = ScoreDialog(version, edit);
        if (Window.GetWindow(this) is { } owner) dialog.Owner = owner;
        if (dialog.ShowDialog() != true) return;
        _status.Text = T("ScoreUndone");
        Append(_userLog, _status.Text);
        Refresh(preserveScenePlayback: true);
        _rows[edit.Scene].Panel.BringIntoView();
        _rows[edit.Scene].Editor.Focus();
    }

    internal Window ScoreDialog(SongClipScriptVersion version, SongClipScoreChange edit)
    {
        var dialog = new Window();
        var affected = version.ScoreChanges.Where(item => item.Group == edit.Group).ToArray();
        var scenes = string.Join(", ", affected.Select(item => item.Scene).Distinct().Order());
        MusicWishUi.PrepareWindow(dialog, T("ScoreReview"), ScorePrefix + "Window",
            Math.Min(760, SystemParameters.WorkArea.Width * .92));
        dialog.Height = Math.Min(680, SystemParameters.WorkArea.Height * .92);
        var panel = new DockPanel { Margin = new(16) };
        var body = new StackPanel { Margin = new(0, 0, 8, 0) };
        body.Children.Add(MusicWishUi.Text(string.Format(T("ScoreScenes"), scenes), true));
        var conflict = false;
        foreach (var item in affected)
        {
            var current = version.CurrentShot(item.Scene);
            var overlaps = item.Corrected() && item.Restore(current) is null;
            conflict |= overlaps;
            var status = T(item.Corrected() && !overlaps ? "ScoreFixed" : "ScoreAttention");
            body.Children.Add(MusicWishUi.Text($"{T("Scene")} {item.Scene} · {status}", true));
            body.Children.Add(MusicWishUi.Text(_l(item.Reason)));
            if (!string.IsNullOrWhiteSpace(item.Evidence))
                body.Children.Add(MusicWishUi.Text(string.Format(T("ScoreEvidence"), item.Evidence)));
            if (item.Corrected())
            {
                AddShot(T("ScoreBefore"), item.Before, true);
                AddShot(T("ScoreAfter"), item.After, false);
            }
            if (!item.Corrected() || overlaps) AddShot(T("ScoreCurrent"), current, null);

            void AddShot(string title, SongClipMontageShot shot, bool? original)
            {
                body.Children.Add(MusicWishUi.Text(title, true));
                if (original is null) body.Children.Add(MusicWishUi.Text(shot.Prompt));
                else if (item.Before.Prompt != item.After.Prompt) body.Children.Add(ScoreExcerpt(item, original.Value));
                if (item.LinksChanged() || original is null)
                {
                    var photos = shot.ReferenceIndices.Length == 0 ? T("ReferencesEmpty") :
                        string.Join(", ", shot.ReferenceIndices.Select(PictureName));
                    body.Children.Add(MusicWishUi.Text(photos + " · " +
                        T(shot.PerformerVisible ? "PerformerVisible" : "PerformerOffscreen")));
                }
            }
        }

        var footer = new StackPanel();
        var buttons = new WrapPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        if (affected.Any(item => item.Corrected()))
        {
            var locked = _busy || Operation is not null || HasUnsaved;
            var note = MusicWishUi.Text(T(conflict ? "ScoreConflict" : locked ? "ScorePending" : "ScoreUndoHint"));
            AutomationProperties.SetLiveSetting(note, AutomationLiveSetting.Assertive);
            footer.Children.Add(note);
            var undo = MusicWishUi.Button(T("ScoreUndo"), ScorePrefix + "Undo", () =>
            {
                if (_busy || Operation is not null || HasUnsaved || _script.State?.Selected != version) return;
                try
                {
                    _script.UndoScoreGroup(version, edit.Group);
                    dialog.DialogResult = true;
                }
                catch (Exception ex) { note.Text = DescribeError(ex); }
            });
            undo.IsEnabled = !locked && !conflict;
            AutomationProperties.SetName(undo, T("ScoreUndo") + " · " + scenes);
            buttons.Children.Add(undo);
        }
        var close = MusicWishUi.Button(T("ScoreClose"), ScorePrefix + "Close", () => dialog.DialogResult = false);
        close.IsCancel = true;
        buttons.Children.Add(close);
        footer.Children.Add(buttons);
        DockPanel.SetDock(footer, Dock.Bottom);
        panel.Children.Add(footer);
        panel.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        dialog.Content = panel;
        return dialog;
    }
}
