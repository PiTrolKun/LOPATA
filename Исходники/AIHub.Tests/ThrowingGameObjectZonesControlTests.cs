using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Controls.ThrowingGames;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameObjectZonesControlTests
{
    [STATestMethod]
    public void OpenPolygonKeepsTheStepIncompleteUntilClosedAndOptionalDraftCanBeCanceled()
    {
        var editor = CreateSideEditor();
        var purpose = Find<ComboBox>(editor, "Purpose");
        var shape = Find<ComboBox>(editor, "Shape");
        Assert.IsFalse(editor.CanAdvance);
        Assert.IsTrue(editor.TryPickPoint(new(.08, .08)));
        Assert.IsTrue(editor.TryPickPoint(new(.28, .34)));
        Assert.AreEqual(1, editor.Zones.Zones.Length);

        purpose.SelectedIndex = (int)ThrowingGameZonePurpose.EnemyMovement;
        shape.SelectedIndex = (int)ThrowingGameZoneShape.Polygon;
        foreach (var point in new ThrowingGameZonePoint[] { new(.43, .22), new(.82, .22), new(.65, .49), new(.82, .73), new(.43, .73) })
            Assert.IsTrue(editor.TryPickPoint(point));
        Assert.IsFalse(editor.CanAdvance);
        Assert.AreEqual(1, editor.Zones.Zones.Length);
        Assert.IsTrue(Find<Button>(editor, "CloseContour").IsEnabled);
        Click(Find<Button>(editor, "CloseContour"));
        Assert.IsTrue(editor.CanAdvance);
        Assert.AreEqual(2, editor.Zones.Zones.Length);
        Assert.AreEqual(5, editor.Zones.Zones.Single(zone => zone.Purpose == ThrowingGameZonePurpose.EnemyMovement).Vertices.Length);

        purpose.SelectedIndex = (int)ThrowingGameZonePurpose.EnemySpawn;
        Assert.IsTrue(editor.TryPickPoint(new(.6, .6)));
        Assert.IsFalse(editor.CanAdvance);
        Click(Find<Button>(editor, "CancelContour"));
        Assert.IsTrue(editor.CanAdvance);
        Assert.AreEqual(2, editor.Zones.Zones.Length);
    }

    [STATestMethod]
    public void CrossingContourIsRejectedAndClosingNearFirstPointWorksAfterUndo()
    {
        var editor = CreateSideEditor();
        Find<ComboBox>(editor, "Shape").SelectedIndex = (int)ThrowingGameZoneShape.Polygon;
        foreach (var point in new ThrowingGameZonePoint[] { new(.20, .20), new(.75, .70), new(.75, .20), new(.20, .70) })
            Assert.IsTrue(editor.TryPickPoint(point));
        Assert.IsFalse(editor.TryPickPoint(new(.205, .198)));
        Assert.AreEqual(0, editor.Zones.Zones.Length);
        Assert.AreEqual("ThrowingGames.ObjectZones.InvalidFigure", Find<TextBlock>(editor, "Status").Text);
        Click(Find<Button>(editor, "UndoPoint"));
        Assert.IsTrue(editor.TryPickPoint(new(.205, .198)));
        Assert.AreEqual(1, editor.Zones.Zones.Length);
        Assert.AreEqual(3, editor.Zones.Zones[0].Vertices.Length);
        Assert.IsFalse(editor.CanAdvance);
    }

    private static ThrowingGameObjectZonesControl CreateSideEditor()
    {
        const int size = 8;
        var frame = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, new byte[size * size * 4], size * 4);
        frame.Freeze();
        var data = new ThrowingGameSideCollisionData(size, size, new byte[size * size], new byte[size * size],
            new byte[size * size], new(Ground: new(.05, .69, .95, .75)));
        var editor = new ThrowingGameObjectZonesControl(key => key, ThrowingGameObjectZones.Empty);
        editor.SetSide(frame, ThrowingGameSideSceneAssembly.Build(data, null, CancellationToken.None));
        return editor;
    }

    private static T Find<T>(DependencyObject page, string key) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(page).OfType<T>().Single(control =>
            AutomationProperties.GetAutomationId(control) == "ThrowingGames.ObjectZones." + key);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
