using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Controls.ThrowingGames;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameCalibrationMannequinContactTests
{
    [STATestMethod]
    public void SideContactIncludesTheHandVisibleOutsideTheCentralPlane()
    {
        var view = CreateViewport();
        var spot = new Point3D(.388, .845, 0);
        var pose = new ThrowingGameCalibrationPose();
        var sideContact = view.ContactMannequin(spot, .01, new(), pose, 1, side: true);

        Assert.IsNotNull(sideContact);
        Assert.AreEqual(.007, sideContact.Value.Depth, 1e-6);
        Assert.AreEqual(1, sideContact.Value.Normal.X, 1e-6);
        Assert.AreEqual(0, sideContact.Value.Normal.Z);
        Assert.IsNull(view.ContactMannequin(spot, .01, new(), pose, 1, side: false));
    }

    [STATestMethod]
    public void ContactWithTheHeadFollowsTheCalibratedAngleScaleAndAnchor()
    {
        var view = CreateViewport();
        var anchor = new Point3D(4, 2, -3);
        var pose = new ThrowingGameCalibrationPose(RotationZ: 90);
        var spot = new Point3D(.4, 2, -2.988);
        var contact = view.ContactMannequin(spot, .05, anchor, pose, 2, side: false);

        Assert.IsNotNull(contact);
        Assert.AreEqual(.026, contact.Value.Depth, 1e-6);
        Assert.AreEqual(-1, contact.Value.Normal.X, 1e-6);
        Assert.IsNull(view.ContactMannequin(spot, .05, anchor + new Vector3D(0, 1, 0), pose, 2, side: false));
    }

    [STATestMethod]
    public void AStartInsideTheMannequinFindsASafeOutwardNormal()
    {
        var view = CreateViewport();
        var contact = view.ContactMannequin(new(0, 1.275, 0), .03, new(), new(), 1, side: false);

        Assert.IsNotNull(contact);
        Assert.AreEqual(.154, contact.Value.Depth, 1e-6);
        Assert.AreEqual(1, contact.Value.Normal.Length, 1e-6);
    }

    private static ThrowingGameCalibrationViewport CreateViewport()
    {
        var scene = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
        return new(scene, new(ThrowingGamePerspective.Side, null));
    }
}
