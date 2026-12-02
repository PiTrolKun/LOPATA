using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Controls.ThrowingGames;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameCalibrationShotTests
{
    private const string Prefix = "ThrowingGames.Calibration.Shot.";

    [STATestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ShotClicksUseTheWholeFrameAndKeepExistingBallsUntilResetOrToggleOff(bool top)
    {
        var frame = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Gray8, null, new byte[64 * 64], 64);
        var initial = new ThrowingGameCalibrationPose(FootU: .55, FootV: .7, RotationZ: 7,
            Gravity: top ? new(12, -9) : null);
        var view = top ? ThrowingGamePerspective.Top : ThrowingGamePerspective.Side;
        var editor = new ThrowingGameCalibrationControl(key => key.Contains("Value", StringComparison.Ordinal)
            ? "{0}" : key, frame, new(view, top ? 90 : 0), initial, _ => Assert.Fail("A shot changed calibration."));
        var surface = top
            ? ThrowingGameCalibrationTrialSurface.Top(ThrowingGameCollisionMesh.Build(2, 2, [0f, 0f, 0f, 0f], 4, 4,
                new(), CancellationToken.None))
            : ThrowingGameCalibrationTrialSurface.Side(new ThrowingGameSideCollisionData(2, 2, new byte[4], [0, 0, 1, 1],
                new byte[4], new()), 4, 4);
        editor.SetTrialSurface(surface, new ThrowingGameLayout(ViewHeight: .5, ShovelSize: .125));
        if (top)
        {
            var tabs = ScenarioNavigationTests.LogicalDescendants(editor).OfType<TabControl>().Single();
            tabs.SelectedIndex = 2;
        }
        var viewport = ScenarioNavigationTests.LogicalDescendants(editor).OfType<ThrowingGameCalibrationViewport>().Single();
        viewport.Measure(new System.Windows.Size(640, 480));
        viewport.Arrange(new Rect(0, 0, 640, 480));
        var controls = Find<ThrowingGameCalibrationShotControl>(editor, "Workspace");
        var toggle = Find<CheckBox>(controls, "Toggle");
        var fire = Find<Button>(controls, "Fire");
        var reset = Find<Button>(controls, "Reset");
        var height = Find<Slider>(controls, "Height");
        var power = Find<Slider>(controls, "Power");

        toggle.IsChecked = true;
        Assert.IsFalse(fire.IsEnabled);
        Assert.IsTrue(viewport.TryPlaceAt(new System.Windows.Point(180, 260)));
        var firstStart = controls.Setup.Start;
        Assert.IsNotNull(firstStart);
        Assert.IsNull(controls.Setup.Direction);
        Assert.IsTrue(fire.IsEnabled);
        height.Value = height.Maximum / 3;
        Click(fire);
        Assert.HasCount(1, editor.TrialBalls);
        Assert.AreEqual(.5, editor.TrialBalls[0].Radius, 1e-10);
        var firstBall = editor.TrialBalls[0];
        Assert.AreEqual(new Vector3D(), firstBall.Velocity);
        if (top)
        {
            var expectedOffset = (height.Value + firstBall.Radius) * initial.Gravity!.Up;
            Assert.AreEqual(0, (firstBall.Position - firstBall.Floor - expectedOffset).Length, 1e-10);
        }

        Assert.IsTrue(viewport.TryPlaceAt(new System.Windows.Point(450, 260)));
        Assert.AreNotEqual(firstStart, controls.Setup.Start);
        Assert.IsNull(controls.Setup.Direction);
        Assert.IsTrue(viewport.TryPlaceAt(new System.Windows.Point(240, 180)));
        Assert.IsNotNull(controls.Setup.Direction);
        power.Value = 65;
        Click(fire);
        Assert.HasCount(2, editor.TrialBalls);
        Assert.IsTrue(editor.TrialBalls[1].Velocity.Length > 0);
        Click(fire);
        Assert.HasCount(3, editor.TrialBalls);
        Assert.AreEqual(initial, editor.Pose);
        Click(reset);
        Assert.IsEmpty(editor.TrialBalls);
        Assert.IsNull(controls.Setup.Start);

        viewport.TryPlaceAt(new System.Windows.Point(200, 220));
        Click(fire);
        Assert.HasCount(1, editor.TrialBalls);
        toggle.IsChecked = false;
        Assert.IsEmpty(editor.TrialBalls);
        Assert.IsNull(controls.Setup.Start);
        Assert.AreEqual(initial, editor.Pose);
    }

    private static T Find<T>(DependencyObject parent, string name) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(parent).OfType<T>()
            .Single(item => AutomationProperties.GetAutomationId(item) == Prefix + name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
