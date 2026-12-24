using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Controls.ProfessionalImages;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImagePreparationTests
{
    [STATestMethod]
    public void RealismHasItsOwnPreparationAndDoesNotOfferDownloadsForMissingGpu()
    {
        var item = ProfessionalImagePreparation.Items(new(), 1, new DelegateModelUsageGuard(_ => true))
            .Single(candidate => candidate.Id == IdeogramSession.ModelId);
        Assert.AreEqual("IdeogramUse", item.UseKey);
        var page = new ProfessionalImagePreparationControl(key => key, [item with
        {
            Prepare = (_, _, _) => throw new InvalidOperationException("Generation.Ideogram.Gpu"),
            HasRemovableFiles = null, ReviewRemoval = null
        }]);
        page.CheckAsync().GetAwaiter().GetResult();
        Assert.AreEqual(Visibility.Collapsed, Action(page, "Download." + item.Id).Visibility);
        Assert.IsTrue(Action(page, "Continue").IsEnabled);
    }

    [STATestMethod]
    public void OpeningScenarioChecksTheModelsBeforeEnteringAndDownloadsOnlyTheChosenOne()
    {
        var calls = new List<(string Id, bool Download)>();
        var ready = new HashSet<string> { "SAM" };
        var items = new[] { "Qwen", "SAM", "JoyType" }.Select(id =>
            new ProfessionalImagePreparationItem(id, id, id, (download, _, _) =>
            {
                calls.Add((id, download));
                if (download) ready.Add(id);
                return Task.FromResult(ready.Contains(id)
                    ? ProfessionalImagePreparationState.Ready : ProfessionalImagePreparationState.Missing);
            }));
        var navigation = new ScenarioNavigationControl();
        navigation.ScenarioRequested += _ => navigation.ShowProfessionalImagePreparation(
            () => null, () => new(new StorageSettings(), 1), items);

        navigation.OpenScenario(ScenarioNavigationCatalog.ProfessionalImage);
        var page = (ProfessionalImagePreparationControl)navigation.Content;
        Assert.IsTrue(navigation.IsProfessionalImagePreparation);
        Assert.IsNull(navigation.ProfessionalImageWorkspace);
        Assert.IsFalse(Action(page, "Continue").IsEnabled);

        page.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        CollectionAssert.AreEqual(new[] { ("Qwen", false), ("SAM", false), ("JoyType", false) }, calls.ToArray());
        Assert.AreEqual(Visibility.Collapsed, Action(page, "Download.SAM").Visibility);
        Assert.IsTrue(Action(page, "Continue").IsEnabled);

        Action(page, "Download.JoyType").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        CollectionAssert.AreEqual(new[] { ("JoyType", true) }, calls.Where(call => call.Download).ToArray());
        Assert.AreEqual(Visibility.Collapsed, Action(page, "Download.JoyType").Visibility);
        Assert.AreEqual(Visibility.Visible, Action(page, "Download.Qwen").Visibility);

        Action(page, "Continue").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.IsTrue(navigation.IsProfessionalImage);
        Assert.IsFalse(navigation.IsProfessionalImagePreparation);
    }

    [STATestMethod]
    public void BackCancelsPreparationAndDoesNotOpenTheWorkspace()
    {
        CancellationToken checking = default;
        var completion = new TaskCompletionSource<ProfessionalImagePreparationState>();
        var navigation = new ScenarioNavigationControl();
        navigation.ScenarioRequested += _ => navigation.ShowProfessionalImagePreparation(
            () => null, () => new(new StorageSettings(), 1),
            [new("Qwen", "Qwen", "QwenUse", (_, _, token) => { checking = token; return completion.Task; })]);
        navigation.OpenScenario(ScenarioNavigationCatalog.ProfessionalImage);
        var page = (ProfessionalImagePreparationControl)navigation.Content;
        var task = page.CheckAsync();
        Assert.IsTrue(checking.CanBeCanceled);
        Assert.IsTrue(navigation.GoBack());
        Assert.IsTrue(checking.IsCancellationRequested);
        Assert.IsFalse(navigation.IsProfessionalImagePreparation);
        Assert.IsNull(navigation.ProfessionalImageWorkspace);
        completion.SetCanceled(checking);
        Assert.IsTrue(task.IsCompletedSuccessfully);
    }

    [STATestMethod]
    public void EachCheckUsesTheCurrentComponentAuditMode()
    {
        var checks = new List<bool>();
        var page = new ProfessionalImagePreparationControl(key => key,
            [new("Qwen", "Qwen", "QwenUse", (_, _, _) =>
            {
                checks.Add(ComponentAudit.FullRequired);
                return Task.FromResult(ProfessionalImagePreparationState.Ready);
            })]);
        var testStore = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        using (ComponentAudit.UseTestStore(testStore, enabled: false)) page.CheckAsync().GetAwaiter().GetResult();
        using (ComponentAudit.UseTestStore(testStore, enabled: true)) page.CheckAsync().GetAwaiter().GetResult();
        CollectionAssert.AreEqual(new[] { false, true }, checks);
    }

    [STATestMethod]
    public void InstalledQwenBaseOffersOnlyItsEditingModule()
    {
        var page = new ProfessionalImagePreparationControl(key => key,
            [new("Base", "Qwen Base", "QwenUse", (download, _, _) => Task.FromResult(download
                ? ProfessionalImagePreparationState.Ready : ProfessionalImagePreparationState.MissingProjector))]);
        page.CheckAsync().GetAwaiter().GetResult();
        var button = Action(page, "Download.Base");
        Assert.AreEqual("ProfessionalImage.Preparation.DownloadProjector", button.Content);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.AreEqual(Visibility.Collapsed, button.Visibility);
    }

    [STATestMethod]
    public void InstalledModelCanBeReviewedWithoutDeletingAfterCancellation()
    {
        var reviews = 0;
        var removals = 0;
        var page = new ProfessionalImagePreparationControl(key => key,
            [
                new("Base", "Qwen Base", "QwenUse", (_, _, _) => Task.FromResult(ProfessionalImagePreparationState.Ready),
                    _ => Task.FromResult(true), _ =>
                    {
                        reviews++;
                        return Task.FromResult<AIHub.Services.VisualScenario.VisualModelRemovalPlan?>(
                            new("Qwen Base", ["Weights"], ["Shared VAE"], 512, () => { removals++; return 512; }));
                    }),
                new("JoyType", "JoyType", "JoyTypeUse", (_, _, _) => Task.FromResult(ProfessionalImagePreparationState.Missing))
            ],
            _ => false);
        page.CheckAsync().GetAwaiter().GetResult();
        var button = Action(page, "Remove.Base");
        Assert.AreEqual(Visibility.Visible, button.Visibility);
        Assert.AreEqual(Visibility.Collapsed, Action(page, "Remove.JoyType").Visibility);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.AreEqual(1, reviews);
        Assert.AreEqual(0, removals);
        Assert.IsTrue(button.IsEnabled);
    }

    private static Button Action(ProfessionalImagePreparationControl page, string suffix)
    {
        var content = (StackPanel)((ScrollViewer)page.Content).Content;
        var buttons = content.Children.OfType<WrapPanel>().SelectMany(panel => panel.Children.OfType<Button>())
            .Concat(content.Children.OfType<Border>().SelectMany(border =>
                ((Grid)border.Child).Children.OfType<StackPanel>().SelectMany(panel => panel.Children.OfType<Button>())));
        return buttons.Single(button => AutomationProperties.GetAutomationId(button) == "ProfessionalImage.Preparation." + suffix);
    }
}
