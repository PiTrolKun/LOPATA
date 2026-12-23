using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

public sealed partial class SongClipMontageUiTests
{
    private static async Task<SongClipScreenwriter> ReferenceScript(SongClipStore store, string profile = "SS12")
    {
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(store.Folder(id));
        var sample = await SongClipUltraBenchmark.CreateAttemptAsync(store, id, store.Root, 4, 1920, 1080, CancellationToken.None);
        SongClipReference[] pictures = [
            new("artist.png", "performer", "A singer wearing a red coat."),
            new("piano.png", "object", "A small piano beside the trees."),
            new("park.png", "world", "A forest path next to a quiet pond.")];
        foreach (var picture in pictures)
            File.WriteAllBytes(store.Resolve(id, picture.File), Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M/wHwAF/gL+X2NDWQAAAABJRU5ErkJggg=="));
        var attempt = sample with
        {
            ApprovedScript = null, Reference = pictures[0].File, References = pictures,
            Settings = sample.Settings with { Deno = profile == "Deno" ? new(1920, 1080) : SongClipUltra.Create(profile, 1920, 1080) },
            UltraMotionRevision = profile == "Deno" ? 0 : SongClipUltraMotion.RevisionFor(profile)
        };
        var analysis = new SongClipMontageAnalysis
        {
            DurationSeconds = SongClipUltraEstimate.TestSeconds, AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision,
            Slots = [new(1, 0, 1), new(2, 1, 2), new(3, 2, 3), new(4, 3, SongClipUltraEstimate.TestSeconds)]
        };
        var version = new SongClipScriptVersion { Model = "executor", Complete = true };
        var plan = sample.ApprovedScript!.Plan with
        {
            InputHash = SongClipMontageProtocol.InputHash(attempt, analysis),
            ReferenceRoles = pictures.Select((p, i) => new SongClipReferenceRole(i + 1, p.Kind, p.Description)).ToArray(),
            Shots = [
                new(1, 0, 1, "A still pond reflects the forest canopy.", [], "fresh", false, [], "wide", "eye_level"),
                new(2, 1, 1, "The singer walks into the forest clearing.", [], "fresh", true, [1], "wide", "eye_level"),
                new(3, 2, 1, "The singer stops to listen to the birds.", [], "continue", true, [1], "wide", "eye_level"),
                new(4, 3, analysis.Slots[3].DurationSeconds, "The singer turns to face the camera.", [], "match", true, [1], "wide", "eye_level")]
        };
        version.AcceptPrefix(plan);
        var binding = await SongClipScreenwriter.SourceBindingAsync(attempt, store, analysis, CancellationToken.None);
        SongClipStore.Atomic(store.Resolve(id, "screenwriter/script.json"), new SongClipScreenwriterState
        { Analysis = analysis, Versions = [version], SourceBinding = binding, BindingSettings = attempt.Settings });
        var script = new SongClipScreenwriter(attempt, store);
        await script.TryLoadAsync(CancellationToken.None);
        return script;
    }

    [TestMethod]
    [DataRow("Deno")]
    [DataRow("SS12")]
    [DataRow("RV91C")]
    [DataRow("RG91")]
    [DataRow("RV91")]
    public async Task SceneReferencesSurviveEditReloadAndApproval(string profile)
    {
        using var fixture = new Fixture("en");
        var script = await ReferenceScript(fixture.Store, profile);
        var version = script.State!.Selected!;
        var before = version.CurrentPlan().Shots;
        Assert.IsFalse(script.SaveSceneReferences(version, 3, [1], true));
        Assert.IsTrue(script.SaveSceneReferences(version, 3, [3, 2], false));
        var current = version.CurrentPlan().Shots;
        CollectionAssert.AreEqual(new[] { 2, 3 }, current[2].ReferenceIndices);
        Assert.IsFalse(current[2].PerformerVisible);
        Assert.AreEqual(before[2].Prompt, current[2].Prompt);
        Assert.AreEqual("fresh", current[2].Transition);
        Assert.AreEqual("fresh", current[3].Transition);
        Assert.AreEqual(before[3] with { Transition = "fresh" }, current[3]);
        Assert.AreEqual(before[1], current[1]);
        var history = version.Scenes[2];
        history.Position--;
        Assert.AreEqual("continue", version.CurrentPlan().Shots[2].Transition);
        Assert.AreEqual("match", version.CurrentPlan().Shots[3].Transition);
        history.Position++;
        const string edited = "The camera moves slowly from <Subject 2> to the reflecting pool.";
        script.SaveRevisions(version, [(3, new(edited, null))]);
        var restored = new SongClipScreenwriter(script.Attempt, fixture.Store);
        await restored.TryLoadAsync(CancellationToken.None);
        var saved = restored.State!.Selected!;
        var approved = restored.Approve(saved);
        var actual = await approved.ApprovedScript!.ValidateAsync(approved, fixture.Store, CancellationToken.None);
        CollectionAssert.AreEqual(new[] { 2, 3 }, actual.Shots[2].ReferenceIndices);
        Assert.AreEqual(edited, actual.Shots[2].Prompt);
        Assert.IsFalse(actual.Shots[2].PerformerVisible);
        CollectionAssert.AreEqual(new[] { 1 }, actual.Shots[3].ReferenceIndices);
        Assert.IsTrue(actual.Shots[3].PerformerVisible);
        Assert.HasCount(3, approved.References!);
        Assert.ThrowsExactly<InvalidDataException>(() => restored.SaveSceneReferences(saved, 3, [3], false));
        CollectionAssert.AreEqual(new[] { 2, 3 }, saved.CurrentShot(3).ReferenceIndices);
        Assert.IsTrue(restored.SaveSceneReferences(saved, 2, [], false));
        Assert.IsEmpty(saved.CurrentShot(2).ReferenceIndices);
    }

    [TestMethod]
    public async Task RemovingLastPerformerDoesNotMutateTheSceneOrLoseHistory()
    {
        using var fixture = new Fixture("en");
        var editor = await ReferenceScript(fixture.Store);
        var version = editor.State!.Selected!;
        Assert.IsTrue(editor.SaveSceneReferences(version, 2, [], false));
        Assert.IsTrue(editor.SaveSceneReferences(version, 3, [2], false));
        var previous = version.Scenes[3];
        var error = Assert.ThrowsExactly<InvalidDataException>(() =>
            editor.SaveSceneReferences(version, 4, [3], false));
        Assert.AreEqual("SongClip.Screenwriter.LastPerformer", error.Message);
        Assert.AreSame(previous, version.Scenes[3]);
        var reopened = new SongClipScreenwriter(editor.Attempt, fixture.Store);
        await reopened.TryLoadAsync(CancellationToken.None);
        var saved = reopened.State!.Selected!;
        Assert.IsTrue(saved.CurrentShot(4).PerformerVisible);
        CollectionAssert.AreEqual(new[] { 1 }, saved.CurrentShot(4).ReferenceIndices);
        Assert.IsTrue(reopened.SaveSceneReferences(saved, 1, [1], true));
        Assert.IsTrue(reopened.SaveSceneReferences(saved, 4, [3], false));
        var approved = reopened.Approve(saved);
        _ = await approved.ApprovedScript!.ValidateAsync(approved, fixture.Store, CancellationToken.None);
    }

    [TestMethod]
    public async Task ARemovedTagInADraftDoesNotSilentlyUnbindTheApprovedText()
    {
        using var fixture = new Fixture("ru");
        var editor = await ReferenceScript(fixture.Store);
        var version = editor.State!.Selected!;
        const string tagged = "The hand of <Subject 1> rests on the piano.";
        const string plain = "The camera rests on a single piano key.";
        editor.SaveRevisions(version, [(2, new(tagged, null))]);
        var error = Assert.ThrowsExactly<InvalidDataException>(() =>
            editor.SaveSceneReferences(version, 2, [2], false, plain));
        Assert.AreEqual("UnlinkedPicture", ((SongClipReferenceIssue)error.Data[nameof(SongClipReferenceIssue)]!).Key);
        Assert.AreEqual(tagged, version.CurrentShot(2).Prompt);
        editor.SaveRevisions(version, [(2, new(plain, null))]);
        Assert.IsTrue(editor.SaveSceneReferences(version, 2, [2], false));
        var history = version.Scenes[1];
        history.Position -= 2;
        editor.Save();
        var reopened = new SongClipScreenwriter(editor.Attempt, fixture.Store);
        await reopened.TryLoadAsync(CancellationToken.None);
        var saved = reopened.State!.Selected!;
        Assert.AreEqual(tagged, saved.CurrentShot(2).Prompt);
        CollectionAssert.AreEqual(new[] { 1 }, saved.CurrentShot(2).ReferenceIndices);
        saved.Scenes[1].Position += 2;
        Assert.AreEqual(plain, saved.CurrentShot(2).Prompt);
        CollectionAssert.AreEqual(new[] { 2 }, saved.CurrentShot(2).ReferenceIndices);
        Assert.IsFalse(saved.CurrentShot(2).PerformerVisible);
    }

    [TestMethod]
    public async Task GameAvatarCanUseTheOriginalPhotoWithoutTheOriginalSingerInFrame()
    {
        using var fixture = new Fixture("en");
        var editor = await ReferenceScript(fixture.Store);
        var version = editor.State!.Selected!;
        const string avatar = "Only the avatar <Subject 1.1> walks across the forest inside the game screen.";
        const string both = "<Subject 1> watches the avatar <Subject 1.1> walk across the game screen.";
        editor.SaveRevisions(version, [(3, new(avatar, null))]);
        Assert.IsTrue(editor.SaveSceneReferences(version, 3, [1], false));
        var single = editor.Approve(version);
        var alone = await single.ApprovedScript!.ValidateAsync(single, fixture.Store, CancellationToken.None);
        Assert.IsFalse(alone.Shots[2].PerformerVisible);
        Assert.AreEqual("fresh", alone.Shots[2].Transition);
        Assert.AreEqual("fresh", alone.Shots[3].Transition);
        CollectionAssert.AreEqual(new[] { 1 }, alone.Shots[2].ReferenceIndices);
        Assert.IsTrue(editor.SaveSceneReferences(version, 3, [1], true, both));
        editor.SaveRevisions(version, [(3, new(both, null))]);
        var together = editor.Approve(version);
        var pair = await together.ApprovedScript!.ValidateAsync(together, fixture.Store, CancellationToken.None);
        Assert.IsTrue(pair.Shots[2].PerformerVisible);
        CollectionAssert.AreEqual(new[] { 1 }, pair.Shots[2].ReferenceIndices);
    }

    [TestMethod]
    public async Task SceneReferencesDiagnoseConflictsWithoutDroppingDraftOrChangingOtherScenes()
    {
        using var fixture = new Fixture("ru");
        var script = await ReferenceScript(fixture.Store);
        var version = script.State!.Selected!;
        var original = version.Scenes[0];
        original.PendingRussian = "Камера показывает <Subject 1> возле лесного озера.";
        original.TurboOverride = false;
        foreach (var (indices, visible, key) in new (int[], bool, string)[]
            { ([], false, "UnlinkedPicture"), ([2], false, "UnlinkedPicture"),
              ([2], true, "MissingPerformer"), ([1], false, "HiddenPerformer") })
        {
            var error = Assert.ThrowsExactly<InvalidDataException>(() => script.SaveSceneReferences(version, 1, indices, visible));
            var issue = (SongClipReferenceIssue)error.Data[nameof(SongClipReferenceIssue)]!;
            Assert.AreEqual(key, issue.Key);
            Assert.AreEqual(1, issue.Scene);
            Assert.AreSame(original, version.Scenes[0]);
        }
        Assert.IsTrue(script.SaveSceneReferences(version, 1, [1, 2], true));
        var reopened = new SongClipScreenwriter(script.Attempt, fixture.Store);
        await reopened.TryLoadAsync(CancellationToken.None);
        var restored = reopened.State!.Selected!;
        Assert.AreEqual(original.PendingRussian, restored.Scenes[0].PendingRussian);
        Assert.IsFalse(restored.Scenes[0].TurboOverride!.Value);
        Assert.AreEqual(original.Current.Text, restored.CurrentShot(1).Prompt);
        CollectionAssert.AreEqual(new[] { 1, 2 }, restored.CurrentShot(1).ReferenceIndices);
        var missing = Assert.ThrowsExactly<InvalidDataException>(() => SongClipMontageProtocol.ValidateEditedShot(
            restored.CurrentShot(2) with { Prompt = "Movement of <Subject 4>." }, restored.BasePlan!.ReferenceRoles));
        Assert.AreEqual(new SongClipReferenceIssue("UnknownPicture", 2, "4", "<Subject 4>"),
            missing.Data[nameof(SongClipReferenceIssue)]);
    }

    [TestMethod]
    public Task StoppedScriptAllowsBindingAndResumeButNotRenderingAnIncompletePlan() => OnUi(async () =>
    {
        using var fixture = new Fixture("en");
        var script = await ReferenceScript(fixture.Store);
        var version = script.State!.Selected!;
        var plan = version.BasePlan!;
        version.Complete = false;
        version.Scenes.RemoveRange(2, 2);
        version.BasePlan = plan with { Shots = plan.Shots[..2] };
        script.Save();
        var editor = new SongClipScreenwriterControl(script, "executor", fixture.Localize.T,
            _ => Task.FromResult(false), _ => Task.CompletedTask, () => false);
        var host = Host(editor, false, 1080, 800);
        host.Show();
        try
        {
            Flush(host);
            var button = Find<Button>(editor, "Screenwriter.ManageReferences.2");
            Assert.IsTrue(button.IsEnabled);
            Assert.IsFalse(Find<Button>(editor, "Screenwriter.Start").IsEnabled);
            Assert.AreEqual("Continue from scene 3", Find<Button>(editor, "Screenwriter.Regenerate").Content);
            Assert.ThrowsExactly<InvalidOperationException>(() => script.SaveSceneReferences(version, 3, [1], true));
            Assert.ThrowsExactly<InvalidDataException>(() => script.SaveSceneReferences(version, 2, [], false));
            Exception? issue = null;
            _ = host.Dispatcher.InvokeAsync(() =>
            {
                var dialog = host.OwnedWindows.OfType<Window>().SingleOrDefault(w => w.IsVisible);
                if (dialog is null) return;
                try
                {
                    Find<CheckBox>(dialog, "Screenwriter.References.Picture.3").IsChecked = true;
                    Find<Button>(dialog, "Screenwriter.References.Apply").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (dialog.IsVisible) throw new InvalidOperationException(Find<TextBlock>(dialog, "Screenwriter.References.Error").Text);
                }
                catch (Exception ex) { issue = ex; dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (issue is not null) throw issue;
            CollectionAssert.AreEqual(new[] { 1, 3 }, version.CurrentShot(2).ReferenceIndices);
            var restored = new SongClipScreenwriter(script.Attempt, fixture.Store);
            await restored.TryLoadAsync(CancellationToken.None);
            var saved = restored.State!.Selected!;
            Assert.IsFalse(saved.Complete);
            saved.AcceptPrefix(plan);
            saved.Complete = true;
            CollectionAssert.AreEqual(new[] { 1, 3 }, saved.CurrentShot(2).ReferenceIndices);
            Assert.AreEqual("fresh", saved.CurrentPlan().Shots[2].Transition);
            Assert.IsNotNull(restored.Approve(saved).ApprovedScript);
        }
        finally { host.Close(); }
    });

    [TestMethod]
    public Task SceneReferenceUndoAndRedoCannotRemoveTheLastVisiblePerformer() => OnUi(async () =>
    {
        using var fixture = new Fixture("en");
        var script = await ReferenceScript(fixture.Store);
        var version = script.State!.Selected!;
        foreach (var scene in new[] { 2, 3 }) script.SaveSceneReferences(version, scene, [], false);
        script.SaveSceneReferences(version, 1, [1], true);
        script.SaveSceneReferences(version, 4, [], false);
        var editor = new SongClipScreenwriterControl(script, "executor", fixture.Localize.T,
            _ => Task.FromResult(false), _ => Task.CompletedTask, () => false);
        var host = Host(editor, false, 1080, 800);
        host.Show();
        try
        {
            Flush(host);
            Move(1, "‹");
            Assert.IsTrue(version.CurrentShot(1).PerformerVisible);
            Assert.Contains(fixture.Localize.T("SongClip.Screenwriter.LastPerformer"),
                Find<TextBox>(editor, "Screenwriter.ModelLog").Text);
            await CheckSaved(1);
            Move(4, "‹");
            Move(1, "‹");
            Assert.IsFalse(version.CurrentShot(1).PerformerVisible);
            Move(4, "›");
            Assert.IsTrue(version.CurrentShot(4).PerformerVisible);
            await CheckSaved(4);
            Move(1, "›");
            Move(4, "›");
            await CheckSaved(1);
        }
        finally { host.Close(); }

        void Move(int scene, string arrow)
        {
            var button = ScenarioNavigationTests.LogicalDescendants(editor).OfType<Button>()
                .Where(b => Equals(b.Content, arrow)).ElementAt(scene - 1);
            Assert.IsTrue(button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Flush(host);
        }

        async Task CheckSaved(int expected)
        {
            var restored = new SongClipScreenwriter(script.Attempt, fixture.Store);
            await restored.TryLoadAsync(CancellationToken.None);
            var current = restored.State!.Selected!;
            var performer = current.CurrentPlan().Shots.Single(s => s.PerformerVisible);
            Assert.AreEqual(expected, performer.Index);
            CollectionAssert.AreEqual(new[] { 1 }, performer.ReferenceIndices);
            var approved = restored.Approve(current);
            await approved.ApprovedScript!.ValidateAsync(approved, fixture.Store, CancellationToken.None);
        }
    });

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task SceneReferenceDialogExplainsDraftAndChangesOnlyAfterConfirmation(string language) => OnUi(async () =>
    {
        using var fixture = new Fixture(language);
        var script = await ReferenceScript(fixture.Store);
        var version = script.State!.Selected!;
        if (language == "ru") version.Scenes[0].PendingRussian = "Вода отражает лес.";
        var editor = new SongClipScreenwriterControl(script, "executor", fixture.Localize.T,
            _ => Task.FromResult(false), _ => Task.CompletedTask, () => language == "ru");
        var host = Host(editor, language == "ru", 1080, 800);
        host.Show();
        try
        {
            Flush(host);
            var button = Find<Button>(editor, "Screenwriter.ManageReferences.1");
            var summary = Find<TextBlock>(editor, "Screenwriter.References.1");
            Assert.IsTrue(button.IsEnabled);
            Assert.Contains(fixture.Localize.T("SongClip.Screenwriter.ReferencesEmpty"), summary.Text);
            Assert.Contains(fixture.Localize.T("SongClip.DirRef.Category.performer"),
                Find<TextBlock>(editor, "Screenwriter.References.2").Text);
            var text = Find<TextBox>(editor, "Screenwriter.Scene.1");
            Assert.IsFalse(text.IsReadOnly);
            text.Text = language == "en" ? "The camera slowly finds <Subject 1> by the pond." : "У воды появляется <Subject 1>.";
            var initial = text.Text;
            ScenarioNavigationTests.LogicalDescendants(editor).OfType<Button>().Single(b =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "SongClip.Screenwriter.SaveScene"
                && b.Visibility == Visibility.Visible).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Contains(string.Format(fixture.Localize.T("SongClip.Screenwriter.UnlinkedPicture"), 1, "1", "<Subject 1>"),
                Find<TextBox>(editor, "Screenwriter.ModelLog").Text);
            Assert.AreEqual(initial, text.Text);
            Open(false);
            Assert.IsEmpty(version.CurrentShot(1).ReferenceIndices);
            Open(true);
            Assert.AreEqual(initial, text.Text);
            Assert.IsTrue(version.CurrentShot(1).PerformerVisible);
            CollectionAssert.AreEqual(new[] { 1, 3 }, version.CurrentShot(1).ReferenceIndices);
            Assert.Contains(fixture.Localize.T("SongClip.DirRef.Category.world"), summary.Text);
            Assert.IsTrue(editor.HasUncommittedInput);

            void Open(bool save)
            {
                Exception? issue = null;
                _ = host.Dispatcher.InvokeAsync(() =>
                {
                    var dialog = host.OwnedWindows.OfType<Window>().Single(w => w.IsVisible);
                    try
                    {
                        const string id = "Screenwriter.References.";
                        var artist = Find<CheckBox>(dialog, id + "Picture.1");
                        Assert.IsFalse(artist.IsChecked!.Value);
                        artist.IsChecked = true;
                        var apply = Find<Button>(dialog, id + "Apply");
                        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        var error = Find<TextBlock>(dialog, id + "Error");
                        Assert.AreEqual(Visibility.Visible, error.Visibility);
                        Assert.Contains(language == "ru" ? "Сцена 1" : "Scene 1", error.Text);
                        Find<CheckBox>(dialog, id + "Visible").IsChecked = true;
                        Find<CheckBox>(dialog, id + "Picture.3").IsChecked = true;
                        var finish = save ? apply : Find<Button>(dialog, id + "Cancel");
                        finish.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if (dialog.IsVisible) throw new InvalidOperationException(error.Text);
                    }
                    catch (Exception ex) { issue = ex; dialog.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (issue is not null) throw issue;
            }
        }
        finally { host.Close(); }
    });
}
