using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AIHub.Controls;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

public sealed partial class SongClipMontageUiTests
{
    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task DirectionReviewReopensBeforeLoadingModelsAndOnlyApprovesOnClick(string language) => OnUi(async () =>
    {
        using var fixture = new Fixture(language);
        var store = fixture.Store;
        var seed = await SongClipUltraBenchmark.CreateAttemptAsync(store, fixture.Project().Id, store.Root, 4, 1920, 1080, default);
        var attempt = seed with { NewDirection = true, ApprovedScript = null };
        var source = await SongClipDirectionStory.InputKeyAsync(attempt, store, default);
        const string original = "A musician opens the gate and sees a small wooden circus.";
        const string draft = "Сначала гитарист смотрит на луну. В финале он гасит свечу.";
        var folder = store.Resolve(attempt.ProjectId, "direction/review/" + source);
        new SongClipDirectionStory(source, original, original, SongClipFilmier.Model, false, DateTimeOffset.UtcNow, "dev")
            .SaveReview(folder, original, false);
        var prepares = 0;
        for (var pass = 0; pass <= 1; pass++)
        {
            var script = new SongClipScreenwriter(attempt, store);
            var editor = new SongClipScreenwriterControl(script, "executor", fixture.Localize.T,
                _ => { prepares++; return Task.FromResult(false); },
                _ => throw new InvalidOperationException("No renderer before the storyboard."), () => language == "ru");
            var host = Host(editor, dark: language == "ru", 1200, 800);
            try
            {
                host.Show();
                await editor.OpenAsync();
                Flush(host);
                var field = Find<TextBox>(editor, "Direction.Story");
                var save = Find<Button>(editor, "Direction.Save");
                var confirm = Find<Button>(editor, "Direction.Confirm");
                Assert.AreEqual(0, prepares);
                Assert.IsTrue(field.IsVisible);
                Assert.AreEqual(pass == 0 ? original : draft, field.Text);
                Assert.IsFalse(save.IsEnabled);
                Assert.IsFalse(script.PendingStory!.Approved);
                Assert.IsNull(script.State);
                if (pass == 0)
                {
                    field.Text = " ";
                    Assert.IsFalse(confirm.IsEnabled);
                    field.Text = draft;
                    Assert.IsTrue(save.IsEnabled);
                    Assert.IsTrue(editor.HasUncommittedInput);
                    save.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.IsFalse(editor.HasUncommittedInput);
                    Assert.AreEqual(draft, script.PendingStory.Text);
                }
                else
                {
                    Assert.IsTrue(confirm.IsEnabled);
                    confirm.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Flush(host);
                    Assert.IsNull(script.PendingStory);
                    Assert.AreEqual(1, prepares);
                    Assert.IsFalse(await new SongClipScreenwriter(attempt, store).RestoreStoryReviewAsync(default));
                }
            }
            finally { host.Close(); }
        }
    });
}
