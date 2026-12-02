using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Controls.ThrowingGames;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameSidePlacementControlTests
{
    [STATestMethod]
    public void PlacementIsOptionalAndSnapsToFiniteGroundUntilTurnedOff()
    {
        var ground = new ThrowingGameSideGround(.2, .70, .8, .82);
        var assembly = Scene(ground);
        var editor = OpenEditor(assembly);
        var placement = Find<Button>(editor, "Placement");
        var snap = Find<CheckBox>(editor, "SnapToFloor");

        Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)snap.Parent).Visibility);
        Assert.IsFalse(editor.TryPlaceObject(.4, .1));
        Click(placement);
        Assert.IsTrue(Find<CheckBox>(editor, "Front").IsEnabled);
        var gap = Find<ComboBox>(editor, "PlacementGap");
        var depth = Find<Slider>(editor, "PlacementDepth");
        gap.SelectedIndex = 1;
        gap.SelectedIndex = 0;
        Assert.IsNull(assembly.Data.Settings.Placement);
        gap.SelectedIndex = 1;
        depth.Value = 33;
        Assert.IsTrue(editor.TryPlaceObject(.4, .1));
        Assert.AreEqual(.4, assembly.Data.Settings.Placement!.Shovel!.Value.X);
        Assert.AreEqual(.74, assembly.Data.Settings.Placement.Shovel.Value.Y, 1e-10);
        Assert.AreEqual(.33, assembly.Data.Settings.Placement.ShovelDepth);

        Find<RadioButton>(editor, "PlaceEnemy").IsChecked = true;
        Assert.AreEqual(0, gap.SelectedIndex);
        gap.SelectedIndex = 2;
        depth.Value = 67;
        Assert.IsTrue(editor.TryPlaceObject(.9, .18));
        Assert.AreEqual(new ThrowingGameImagePoint(.9, .18), assembly.Data.Settings.Placement!.Enemy);
        snap.IsChecked = false;
        Assert.IsTrue(editor.TryPlaceObject(.6, .25));
        Assert.AreEqual(new ThrowingGameImagePoint(.6, .25), assembly.Data.Settings.Placement!.Enemy);
        Assert.AreEqual(-.67, assembly.Data.Settings.Placement.EnemyDepth);
        Assert.AreEqual(.33, assembly.Data.Settings.Placement.ShovelDepth);
        Assert.AreEqual(.4, assembly.Data.Settings.Placement.Shovel!.Value.X);
        Assert.AreSame(ground, assembly.Ground);

        var floorEdges = Find<CheckBox>(editor, "FloorEdges");
        floorEdges.IsChecked = true;
        Assert.IsTrue(assembly.Data.Settings.CloseFloorEdges);
        Click(Find<Button>(editor, "ResetPlacement"));
        Assert.IsNull(assembly.Data.Settings.Placement);
        Assert.IsTrue(assembly.Data.Settings.CloseFloorEdges);
        Click(placement);
        Assert.IsFalse(editor.TryPlaceObject(.4, .1));

        ThrowingGameSideSceneAssemblyControl OpenEditor(ThrowingGameSideSceneAssembly initial)
        {
            ThrowingGameSideSceneAssemblyControl control = null!;
            control = new(key => key, Frame(), initial, new(), _ => Task.FromResult(false), settings =>
            {
                assembly = assembly with { Data = assembly.Data with { Settings = settings } };
                control.SetAssembly(assembly);
            });
            return control;
        }
    }

    [STATestMethod]
    public void WithoutGroundTheShovelCanBePlacedFreely()
    {
        ThrowingGameSideCollisionSettings? settings = null;
        var editor = new ThrowingGameSideSceneAssemblyControl(key => key, Frame(), Scene(null), new(),
            _ => Task.FromResult(false), value => settings = value);
        Click(Find<Button>(editor, "Placement"));
        Assert.IsFalse(Find<CheckBox>(editor, "SnapToFloor").IsEnabled);
        Assert.IsFalse(Find<CheckBox>(editor, "FloorEdges").IsEnabled);
        Assert.IsTrue(editor.TryPlaceObject(.5, .2));
        Assert.AreEqual(new ThrowingGameImagePoint(.5, .2), settings!.Placement!.Shovel);
    }

    private static ThrowingGameSideSceneAssembly Scene(ThrowingGameSideGround? ground) =>
        ThrowingGameSideSceneAssembly.Build(new(32, 24, new byte[768], new byte[768], new byte[768], new(Ground: ground)),
            null, CancellationToken.None);

    private static BitmapSource Frame()
    {
        var frame = BitmapSource.Create(32, 24, 96, 96, PixelFormats.Bgra32, null, new byte[32 * 24 * 4], 32 * 4);
        frame.Freeze();
        return frame;
    }

    private static T Find<T>(DependencyObject page, string key) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(page).OfType<T>().Single(control =>
            AutomationProperties.GetAutomationId(control) == "ThrowingGames.SideAssembly." + key);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
