using System.Windows;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    // Only the project workspace chooses a workflow. Resumed operations use their saved attempt.
    private bool IsNewDirection => IsDeno;

    private async Task<bool> ReviewInheritedReferencesAsync()
    {
        var project = _project;
        var source = SongClipReferences.For(project);
        var inherited = Enumerable.Range(0, source.Length).Where(i => source[i].Direction is null).ToArray();
        if (inherited.Length == 0) return true;
        var missing = inherited.Where(i => SongClipDirectionMigration.Missing(source[i])).ToArray();
        var needsInput = missing.Length > 0;
        var review = needsInput ? missing : inherited;
        var message = string.Format(DirRefText(needsInput ? "MissingCards" : "InheritedCards"),
            string.Join(", ", review.Select(i => i + 1)));
        _status.Text = message;
        if (Window.GetWindow(this) is not { IsVisible: true } owner) return false;

        const string prefix = "SongClip.DirRef.Review";
        var dialog = new Window { Owner = owner, ShowInTaskbar = false };
        MusicWishUi.PrepareWindow(dialog, DirRefText("ReviewTitle"), prefix, 620);
        dialog.MinHeight = 210;
        dialog.Height = Math.Min(315, SystemParameters.WorkArea.Height * .85);
        var body = new StackPanel { Margin = new(18) };
        body.Children.Add(MusicWishUi.Text(message, true));
        body.Children.Add(MusicWishUi.Text(DirRefText("ReviewHint")));
        var actions = new WrapPanel { Margin = new(0, 12, 0, 0) };
        var open = false;
        actions.Children.Add(MusicWishUi.Button(DirRefText("OpenCards"), prefix + ".Open", () =>
        {
            open = true;
            dialog.DialogResult = true;
        }));
        if (!needsInput)
            actions.Children.Add(MusicWishUi.Button(ScreenwriterText("Continue"), prefix + ".Continue",
                () => dialog.DialogResult = true));
        var cancel = MusicWishUi.Button(_l("SongClip.ReferenceCancel"), prefix + ".Cancel", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        actions.Children.Add(cancel);
        foreach (var button in actions.Children.OfType<System.Windows.Controls.Button>())
            button.Padding = new Thickness(12, 8, 12, 8);
        body.Children.Add(actions);
        dialog.Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        if (BackgroundUserDecision.ShowDialog(dialog, this, ApplicationBackgroundOperations.ExitToken) != true
            || !ReferenceEquals(project, _project) || !SongClipReferences.Same(source, SongClipReferences.For(project))) return false;

        if (open)
        {
            foreach (var index in review)
            {
                if (!ReferenceEquals(project, _project) || DirectionVisionState is not null ||
                    SongClipReferences.For(project).ElementAtOrDefault(index) != source[index]) return false;
                _referenceIndex = index;
                RefreshReference();
                await EditDirectionReferenceAsync();
                if (SongClipReferences.For(project).ElementAtOrDefault(index)?.Direction is null) return false;
            }
            if (!ReferenceEquals(project, _project) || DirectionVisionState is not null) return false;
            // After completing the missing cards, carry over the rest without another prompt.
            CommitInheritedCards(SongClipReferences.For(project));
            _status.Text = DirRefText("ReadyToStart");
            return false;
        }

        if (needsInput) return false;
        CommitInheritedCards(source);
        _status.Text = "";
        return true;
    }

    private void CommitInheritedCards(SongClipReference[] source)
    {
        if (source.All(item => item.Direction is not null)) return;
        var cards = SongClipDirectionMigration.Cards(source);
        for (var index = 0; index < source.Length; index++)
            if (source[index].Direction is null) SongClipDirectionReference.SaveEvidence(_store, _project.Id, cards[index]);
        SaveReferences(cards, _referenceIndex);
        RefreshReference();
    }
}
