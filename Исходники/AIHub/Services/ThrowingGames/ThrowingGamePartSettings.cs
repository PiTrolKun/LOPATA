using System.Text.Json.Serialization;

namespace AIHub.Services.ThrowingGames;

internal enum ThrowingGamePartShape { Box, Sphere, Cylinder, Wedge }

internal sealed record ThrowingGamePartPrimitive(ThrowingGamePartShape Shape = ThrowingGamePartShape.Box,
    double SizeX = .25, double SizeY = .25, double SizeZ = .25,
    double X = 0, double Y = 0, double Z = 0,
    double RotateX = 0, double RotateY = 0, double RotateZ = 0, double? Softness = null)
{
    internal const double MinimumSize = .01;
    internal const double MaximumSize = 20;
    internal const double MaximumOffset = 50;
    internal const double MaximumAngle = 180;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextureFile { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TexturePerFace { get; init; }

    internal bool IsValid => Enum.IsDefined(Shape)
        && SizeX is >= MinimumSize and <= MaximumSize && SizeY is >= MinimumSize and <= MaximumSize
        && SizeZ is >= MinimumSize and <= MaximumSize
        && X is >= -MaximumOffset and <= MaximumOffset && Y is >= -MaximumOffset and <= MaximumOffset
        && Z is >= -MaximumOffset and <= MaximumOffset
        && RotateX is >= -MaximumAngle and <= MaximumAngle && RotateY is >= -MaximumAngle and <= MaximumAngle
        && RotateZ is >= -MaximumAngle and <= MaximumAngle && (Softness is null or >= 0 and <= 100)
        && (TextureFile is null || IsTextureFile(TextureFile))
        && (!TexturePerFace || TextureFile is not null && Shape is ThrowingGamePartShape.Box or ThrowingGamePartShape.Wedge);

    internal static bool IsTextureFile(string name) => name is { Length: 68 }
        && name.AsSpan(64) is ".png" or ".jpg" or ".bmp" or ".tif" or ".gif"
        && name.Take(64).All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f');
}

internal sealed record ThrowingGamePart(Guid Id, string Name, double MassKg, double Softness,
    ThrowingGamePartPrimitive[] Primitives)
{
    internal const double MinimumMass = .01;
    internal const double MaximumMass = 1000;
    internal const int MaximumNameLength = 80;
    internal const int MaximumPrimitives = 64;
    internal const int MaximumParts = 64;

    internal bool IsValid => Id != Guid.Empty && Name is { Length: > 0 and <= MaximumNameLength }
        && !string.IsNullOrWhiteSpace(Name) && !Name.Any(char.IsControl)
        && MassKg is >= MinimumMass and <= MaximumMass && Softness is >= 0 and <= 100
        && Primitives is { Length: > 0 and <= MaximumPrimitives }
        && Primitives.All(primitive => primitive is { IsValid: true });

    internal static bool AreValid(ThrowingGamePart[] parts) => parts is { Length: <= MaximumParts }
        && parts.All(part => part is { IsValid: true }) && parts.Select(part => part.Id).Distinct().Count() == parts.Length;
}
