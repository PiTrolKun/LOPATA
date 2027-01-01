using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.Diagnostics;
using AIHub.Services.ExternalAgents;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class StandWindowTests
{
    [STATestMethod]
    public void OwnerWindowOptIn()
    {
        var code = Environment.GetEnvironmentVariable("LOPATA_WINDOW_STAND");
        var root = Environment.GetEnvironmentVariable("LOPATA_WINDOW_ROOT");
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(root))
            Assert.Inconclusive("Manual window benchmark only");
        Assert.IsTrue(Path.IsPathFullyQualified(root) && Directory.Exists(root));
        Assert.IsTrue(StandService.Cases.Any(item => item.Code == code));
        // Pump WPF explicitly. MSTest can deadlock disposing its STA context
        // when an opt-in test exits synchronously in a longer run.
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var frame = new System.Windows.Threading.DispatcherFrame();
        var action = dispatcher.InvokeAsync(() => RunOwnerWindowAsync(code, root)).Task.Unwrap();
        _ = action.ContinueWith(_ => dispatcher.InvokeAsync(() => frame.Continue = false), TaskScheduler.Default);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        action.GetAwaiter().GetResult();
    }

    private static async Task RunOwnerWindowAsync(string code, string root)
    {
        var labels = new LocalizationService();
        labels.Load("ru");
        var owner = StandAppearanceTests.OffScreen(StandAppearanceTests.TestOwner());
        using var audit = StandServiceTests.OwnerAudit();
        await EngineSetService.Shared.InitializeAsync();
        var previous = ComponentLicenseGate.ConfirmAsync;
        try
        {
            ComponentLicenseGate.ConfirmAsync = (ids, _) =>
            {
                var policy = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"),
                    Path.Combine(AppDataPaths.BaseDirectory, "Licenses", "receipts.json"));
                var receipts = policy.ReadReceipts();
                foreach (var id in ComponentLicenseService.ExpandSelection(ids, policy.Entries))
                    if (!policy.Entries.Any(e => e.Id == id && receipts.Any(r => r.Id == id && r.Terms == e.Terms)))
                        throw new StandFailure("ClipLicense", true);
                return Task.CompletedTask;
            };
            owner.Show();
            var window = StandAppearanceTests.OffScreen(new StandWindow(owner, labels.T, () => (root, 1)));
            window.Show();
            T Find<T>(string id) where T : DependencyObject => ScenarioNavigationTests.LogicalDescendants(window)
                .OfType<T>().Single(x => AutomationProperties.GetAutomationId(x) == "Stand." + id);
            Find<TextBox>("Search").Text = code;
            var button = Find<Button>("Run");
            Assert.AreEqual(Visibility.Visible, button.Visibility);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var stop = Find<Button>("Stop");
            while (stop.Visibility == Visibility.Visible) await Task.Delay(150);
            var result = (StandResult?)typeof(StandWindow).GetField("_result", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(window);
            Assert.IsNotNull(result, Find<TextBlock>("Message").Text);
            Console.WriteLine(JsonSerializer.Serialize(result));
            Assert.AreEqual(code, result.Code);
            Assert.AreEqual(Visibility.Visible, Find<Button>("Save").Visibility);
            Assert.AreEqual(result, StandService.History().Single(item => item.RunId == result.RunId));
            if (Environment.GetEnvironmentVariable("LOPATA_WINDOW_EXPORT") is { Length: > 0 } folder)
            {
                Directory.CreateDirectory(folder);
                await StandService.ExportAsync(result, Path.Combine(folder, result.FileName), default);
            }
            window.Close();
            Assert.AreEqual("passed", result.Status, $"{result.Reason} / {result.Step}");
        }
        finally
        {
            ComponentLicenseGate.ConfirmAsync = previous;
            owner.Close();
        }
    }

    [TestMethod]
    public async Task MaterialsReopenUsesTheSameInputsAndProtectsTheApprovedCut()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var test = StandService.Cases.Single(c => c.Code == "CLIP-02@1");
        Dictionary<string, string>? previous = null;
        for (int i = 0; i < 2; i++)
        {
            var run = new StandRun(test, files.File("test" + i), "", 1);
            await MaterialsStand.RunAsync(run, default);
            Assert.AreEqual(test.Steps.Length, run.Passed);
            Assert.IsTrue(StandRecipe.MatchesInputs(test.Code, run.Hashes));
            if (previous != null) CollectionAssert.AreEquivalent(previous.ToArray(), run.Hashes.ToArray());
            previous = run.Hashes;
            var p = new SongClipStore(run.Folder).List().Single();
            Assert.AreEqual(4, p.LightPro!.Step);
            Assert.IsTrue(LightProRevisit.CanReturnToLaunch(p));
            CollectionAssert.AreEqual(new[] { "V1" }, p.LightPro.Materials.Cards.Single().Parts);
            Assert.IsFalse(p.LightPro.Automatic);
        }
    }

    [TestMethod]
    public async Task MaterialsRejectChangedImageAndStopBeforeNavigation()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var test = StandService.Cases.Single(c => c.Code == "CLIP-02@1");
        var root = files.File("damaged");
        var damaged = new StandRun(test, root, "", 1)
        {
            Record = (_, step, _, state, _, _, _) =>
            {
                if (step == "validate" && state == "started")
                    File.WriteAllText(Directory.GetFiles(root, "*.png", SearchOption.AllDirectories).Single(), "changed");
            }
        };
        var error = await Assert.ThrowsExactlyAsync<StandFailure>(() => MaterialsStand.RunAsync(damaged, default));
        Assert.AreEqual("Materials", error.Code);
        Assert.AreEqual("validate", damaged.Step);
        using var cancel = new CancellationTokenSource();
        var interrupted = new StandRun(test, files.File("interrupted"), "", 1)
        {
            Record = (_, step, _, state, _, _, _) =>
            {
                if (step == "reopen" && state == "passed") cancel.Cancel();
            }
        };
        await Assert.ThrowsAsync<OperationCanceledException>(() => MaterialsStand.RunAsync(interrupted, cancel.Token));
        Assert.AreEqual(2, interrupted.Passed);
    }

    [STATestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public void FindExactRevisionAndOpenIncompleteHistoryWithoutStartingWork(string language)
    {
        var labels = new LocalizationService();
        labels.Load(language);
        var owner = new Window { ShowInTaskbar = false, ShowActivated = false, Left = -20000, Top = -20000,
            Width = 100, Height = 100, WindowStartupLocation = WindowStartupLocation.Manual };
        owner.Show();
        try
        {
            var launches = 0;
            var window = new StandWindow(owner, labels.T, () => { launches++; throw new InvalidOperationException(); });
            T Find<T>(string id) where T : DependencyObject => ScenarioNavigationTests.LogicalDescendants(window)
                .OfType<T>().Single(x => AutomationProperties.GetAutomationId(x) == "Stand." + id);
            var search = Find<TextBox>("Search");
            var run = Find<Button>("Run");
            var save = Find<Button>("Save");
            search.Text = "CLIP-01@999";
            Assert.AreEqual(Visibility.Collapsed, run.Visibility);
            foreach (var test in StandService.Cases)
            {
                search.Text = test.Code.ToLowerInvariant();
                Assert.AreEqual(Visibility.Visible, run.Visibility);
                Assert.AreEqual(Visibility.Collapsed, save.Visibility);
                Assert.IsNotNull(Find<Button>("Case." + test.Code));
                foreach (var label in ScenarioNavigationTests.LogicalDescendants(window).OfType<TextBlock>())
                    Assert.IsFalse(label.Text.Contains("Stand.", StringComparison.Ordinal), label.Text);
            }
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var old = new StandResult("CLIP-02@0", "previous", DateTimeOffset.UtcNow, "interrupted",
                "unverified", "Interrupted", "reopen", "old.zip");
            typeof(StandWindow).GetMethod("ShowHistory", flags)!.Invoke(window, [new[] { old }]);
            Find<Button>("History.previous").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(Visibility.Visible, save.Visibility);
            Assert.AreEqual(Visibility.Collapsed, run.Visibility);
            Assert.AreEqual(labels.T("Stand.Status.interrupted"), Find<TextBlock>("Result").Text);
            typeof(StandWindow).GetMethod("DisplayProgress", flags)!.Invoke(window, [new StandProgress("CLIP-01@1", "render", .45, 2)]);
            Assert.AreEqual(.45, Find<ProgressBar>("Progress").Value);
            StringAssert.Contains(Find<TextBlock>("Stage").Text, labels.T("Stand.Step.render"));
            Assert.AreEqual(0, launches);
            window.Close();
        }
        finally { owner.Close(); }
    }

    [TestMethod]
    public async Task DiagnosticsAreDiscoverableAndOnlyAllowSavingANewZip()
    {
        var info = JsonSerializer.SerializeToElement(await AgentTools.CallAsync("lopata_info",
            JsonSerializer.SerializeToElement(new { })), AgentProtocol.Json);
        var entry = info.GetProperty("mechanics").EnumerateArray().Single(t => t.GetProperty("id").GetString() == "stand_checks");
        Assert.AreEqual(ScenarioNavigationCatalog.Utilities, entry.GetProperty("scenario").GetString());
        using var files = new VideoPreparationTests.TestFiles();
        var zip = files.File("report.ZIP");
        Assert.IsTrue(StandWindow.NewZip(zip));
        File.WriteAllText(zip, "keep");
        Assert.IsFalse(StandWindow.NewZip(zip));
        Assert.IsFalse(StandWindow.NewZip("relative.zip"));
        Assert.IsFalse(StandWindow.NewZip(files.File("report.exe")));
        Assert.AreEqual("keep", File.ReadAllText(zip));
    }
}
