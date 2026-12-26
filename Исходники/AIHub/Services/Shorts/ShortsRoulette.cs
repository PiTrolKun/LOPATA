using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using AIHub.Models;

namespace AIHub.Services.Shorts;

internal static class ShortsRoulette
{
    internal static ShortsDraft Quick(ShortsDraft source) => source with
    {
        JobId = null, UseDeno = true, AccelerateDeno = true, TurboDeno = true, DenoQuality = DenoQuality.None
    };

    internal static int Throw()
    {
        int result = 0;
        for (var i = 0; i < 6; i++) result = result * 10 + RandomNumberGenerator.GetInt32(1, 7);
        return result;
    }

    internal static bool Valid(int roll) => roll is >= 111111 and <= 666666 &&
        roll.ToString(CultureInfo.InvariantCulture).All(c => c is >= '1' and <= '6');

    internal static string AvailableOutput(string requested)
    {
        if (!File.Exists(requested) && !Directory.Exists(requested)) return ShortsJob.ValidateOutputPath(requested);
        var folder = Path.GetDirectoryName(requested) ?? throw new InvalidDataException("Shorts.OutputInvalid");
        var name = Path.GetFileNameWithoutExtension(requested);
        var extension = Path.GetExtension(requested);
        for (var i = 2; i < 10000; i++)
        {
            var next = Path.Combine(folder, $"{name} ({i}){extension}");
            if (!File.Exists(next) && !Directory.Exists(next)) return ShortsJob.ValidateOutputPath(next);
        }
        throw new IOException("Shorts.OutputExists");
    }
}
