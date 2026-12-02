using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal enum ThrowingGameCameraStage { Release, Flight, Landing }

internal sealed record ThrowingGameCameraPose(double X, double Y, double Z, double Yaw, double Pitch, double Width)
{
    internal const double MaxPitch = Math.PI / 2 - .005;
    internal Point3D Focus => new(X, Y, Z);
    internal bool IsValid => Math.Abs(X) <= 1e8 && Math.Abs(Y) <= 1e8 && Math.Abs(Z) <= 1e8
        && Math.Abs(Yaw) <= Math.PI && Math.Abs(Pitch) <= MaxPitch && Width is >= .001 and <= 1e8;

    internal static ThrowingGameCameraPose At(Point3D focus, double yaw, double pitch, double width) =>
        new(focus.X, focus.Y, focus.Z, Math.IEEERemainder(yaw, 2 * Math.PI), Math.Clamp(pitch, -MaxPitch, MaxPitch), width);

    internal static ThrowingGameCameraPose Blend(ThrowingGameCameraPose first, ThrowingGameCameraPose second, double progress)
    {
        if (progress <= 0) return first;
        if (progress >= 1) return second;
        var blend = progress * progress * (3 - 2 * progress);
        var yawArc = Math.IEEERemainder(second.Yaw - first.Yaw, 2 * Math.PI);
        var width = Math.Exp(Math.Log(first.Width) + (Math.Log(second.Width) - Math.Log(first.Width)) * blend);
        return At(first.Focus + (second.Focus - first.Focus) * blend,
            first.Yaw + yawArc * blend, first.Pitch + (second.Pitch - first.Pitch) * blend, width);
    }
}

internal sealed record ThrowingGameCameraThumbnails(string? Release = null, string? Flight = null, string? Landing = null)
{
    internal const int MaximumEncodedLength = 128_000;

    internal string? At(ThrowingGameCameraStage stage) => stage switch
    {
        ThrowingGameCameraStage.Release => Release,
        ThrowingGameCameraStage.Flight => Flight,
        _ => Landing
    };

    internal ThrowingGameCameraThumbnails With(ThrowingGameCameraStage stage, string image) => stage switch
    {
        ThrowingGameCameraStage.Release => this with { Release = image },
        ThrowingGameCameraStage.Flight => this with { Flight = image },
        _ => this with { Landing = image }
    };
}

internal sealed record ThrowingGameCameraSettings(ThrowingGameCameraPose? Release = null, ThrowingGameCameraPose? Flight = null,
    ThrowingGameCameraPose? Landing = null, int SpeedPercent = 100, Guid? AimId = null, ThrowingGameCameraThumbnails? Thumbnails = null)
{
    internal const int MinSpeed = 25;
    internal const int MaxSpeed = 200;
    internal bool IsValid => (Release?.IsValid ?? true) && (Flight?.IsValid ?? true) && (Landing?.IsValid ?? true)
        && ValidThumbnail(Release, Thumbnails?.Release) && ValidThumbnail(Flight, Thumbnails?.Flight)
        && ValidThumbnail(Landing, Thumbnails?.Landing) && SpeedPercent is >= MinSpeed and <= MaxSpeed && AimId != Guid.Empty;

    private static bool ValidThumbnail(ThrowingGameCameraPose? pose, string? image) =>
        image is null || pose is not null && image.Length is > 0 and <= ThrowingGameCameraThumbnails.MaximumEncodedLength;

    internal ThrowingGameCameraPose? Pose(ThrowingGameCameraStage stage) => stage switch
    {
        ThrowingGameCameraStage.Release => Release,
        ThrowingGameCameraStage.Flight => Flight,
        _ => Landing
    };

    internal ThrowingGameCameraSettings Capture(ThrowingGameCameraStage stage, ThrowingGameCameraPose pose, string image)
    {
        var captured = stage switch
        {
            ThrowingGameCameraStage.Release => this with { Release = pose },
            ThrowingGameCameraStage.Flight => this with { Flight = pose },
            _ => this with { Landing = pose }
        };
        return captured with { Thumbnails = (Thumbnails ?? new()).With(stage, image) };
    }
}

internal readonly record struct ThrowingGameCameraTimeline(double ReleaseTime, double FlightTime, double Speed)
{
    internal double LandingTime => ReleaseTime + FlightTime / Speed;

    internal double SampleTime(double elapsed) => elapsed <= ReleaseTime ? elapsed
        : elapsed < LandingTime ? ReleaseTime + (elapsed - ReleaseTime) * Speed
        : ReleaseTime + FlightTime + (elapsed - LandingTime);

    internal ThrowingGameCameraPose CameraAt(double elapsed, ThrowingGameCameraPose release,
        ThrowingGameCameraPose mid, ThrowingGameCameraPose landing)
    {
        if (elapsed < ReleaseTime) return release;
        if (elapsed >= LandingTime) return landing;
        var progress = (elapsed - ReleaseTime) / (LandingTime - ReleaseTime);
        return progress <= .5 ? ThrowingGameCameraPose.Blend(release, mid, progress * 2)
            : ThrowingGameCameraPose.Blend(mid, landing, progress * 2 - 1);
    }
}
