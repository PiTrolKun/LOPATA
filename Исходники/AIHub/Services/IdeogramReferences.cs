using System.IO;
using System.Windows.Media.Imaging;

namespace AIHub.Services;

internal static class IdeogramReferences
{
    internal const int Limit = 2;

    internal static void ValidateCount(int count, bool poseReferences)
    {
        if (poseReferences && count != 3)
            throw new ArgumentException("Generation.InvalidInput");
        if (!poseReferences && count > Limit)
            throw new ArgumentException("Generation.Ideogram.ReferenceLimit");
    }

    internal static void Validate(IReadOnlyList<string> paths, bool poseReferences = false)
    {
        ValidateCount(paths.Count, poseReferences);
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
                throw new FileNotFoundException("Generation.Ideogram.ReferenceMissing");
            int width, height;
            try
            {
                using var stream = File.OpenRead(path);
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                (width, height) = (frame.PixelWidth, frame.PixelHeight);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
                or FileFormatException or InvalidOperationException or ArgumentException)
            {
                throw new InvalidDataException("Generation.Ideogram.ReferenceUnreadable", error);
            }
            ValidateDimensions(width, height);
            Reports.ReportEvents.ImageSize(path, width, height);
        }
    }

    internal static void ValidateDimensions(int width, int height)
    {
        // The encoder fits the reference inside 1024² and needs one 16×16 patch.
        var shortest = Math.Min(width, height);
        var longest = Math.Max(width, height);
        if (shortest < 16 || longest > 1024 && Math.Round(1024d * shortest / longest) < 16)
            throw new InvalidDataException("Generation.Ideogram.ReferenceSize");
    }
}
