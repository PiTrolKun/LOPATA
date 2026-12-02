using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameCameraTests
{
    [TestMethod]
    [DataRow(.5, 6d)]
    [DataRow(2d, 3d)]
    public void SpeedOnlyRemapsAirborneTime(double speed, double landingTime)
    {
        var timeline = new ThrowingGameCameraTimeline(2, 2, speed);

        Assert.AreEqual(1, timeline.SampleTime(1), 1e-10);
        Assert.AreEqual(2, timeline.SampleTime(2), 1e-10);
        Assert.AreEqual(landingTime, timeline.LandingTime, 1e-10);
        Assert.AreEqual(3, timeline.SampleTime((2 + landingTime) / 2), 1e-10);
        Assert.AreEqual(4, timeline.SampleTime(landingTime), 1e-10);
        Assert.AreEqual(5, timeline.SampleTime(landingTime + 1), 1e-10);
    }

    [TestMethod]
    public void PassesThroughTheThreeViewsAndTakesTheShortTurnAcrossNorth()
    {
        var release = new ThrowingGameCameraPose(0, 0, 0, Math.PI * 17 / 18, .2, 4);
        var mid = new ThrowingGameCameraPose(4, 2, 0, -Math.PI * 17 / 18, .6, 1);
        var landing = new ThrowingGameCameraPose(8, 1, 0, -2, .4, 3);
        var timeline = new ThrowingGameCameraTimeline(2, 4, 2);

        Assert.AreEqual(release, timeline.CameraAt(1, release, mid, landing));
        Assert.AreEqual(release, timeline.CameraAt(2, release, mid, landing));
        var transition = timeline.CameraAt(2.5, release, mid, landing);
        Assert.AreEqual(Math.PI, Math.Abs(transition.Yaw), 1e-10);
        Assert.AreEqual(2, transition.X, 1e-10);
        Assert.AreEqual(2, transition.Width, 1e-10);
        Assert.AreEqual(mid, timeline.CameraAt(3, release, mid, landing));
        Assert.AreEqual(landing, timeline.CameraAt(4, release, mid, landing));
        Assert.AreEqual(landing, timeline.CameraAt(8, release, mid, landing));
        Assert.AreEqual(mid.X, timeline.CameraAt(3 - 1e-4, release, mid, landing).X, 1e-6);
        Assert.AreEqual(mid.X, timeline.CameraAt(3 + 1e-4, release, mid, landing).X, 1e-6);
    }

    [TestMethod]
    public void ImmediateContactHasAStableLandingView()
    {
        var release = new ThrowingGameCameraPose(0, 0, 0, 0, .2, 4);
        var landing = release with { X = 5 };
        var timeline = new ThrowingGameCameraTimeline(2, 0, 2);

        Assert.AreEqual(release, timeline.CameraAt(1.99, release, release, landing));
        Assert.AreEqual(landing, timeline.CameraAt(2, release, release, landing));
        Assert.AreEqual(3, timeline.SampleTime(3), 1e-10);
    }

    [TestMethod]
    [DataRow(25, 4d, 5.5, 18d, 19.5)]
    [DataRow(36, 3.6, 4.6, 12d, 13d)]
    [DataRow(200, 4d, 5.5, 4d, 8d)]
    [DataRow(25, 8d, 8d, 34d, 34d)]
    [DataRow(100, 5d, 7d, 7d, 9d)]
    public void GameHonorsStoryboardSpeedAndLetsThePlaybackFinish(int percent, double flightTime, double lastActionTime,
        double landingTime, double resultTime)
    {
        const double releaseTime = 2;
        var (timeline, result) = ThrowingGamePlay.ReplayTiming(releaseTime, flightTime, lastActionTime, percent);

        Assert.AreEqual(percent / 100d, timeline.Speed, 1e-10);
        Assert.AreEqual(landingTime, timeline.LandingTime, 1e-10);
        Assert.AreEqual(resultTime, result, 1e-10);
        Assert.AreEqual(releaseTime + flightTime, timeline.SampleTime(landingTime), 1e-10);
        Assert.AreEqual(releaseTime + flightTime + .5, timeline.SampleTime(landingTime + .5), 1e-10);
    }
}
