using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameExportOptions
{
    public string FileName { get; init; } = "";
    public string Folder { get; init; } = "";
    public string Title { get; init; } = "";
    public string Description { get; init; } = "";
    public string GameVersion { get; init; } = "1.0.0";
    public string Author { get; init; } = "";
    public string Studio { get; init; } = "";
    public string Copyright { get; init; } = "";
    public string? IconPath { get; init; }
    public string? Certificate { get; init; }
    public int BuildNumber { get; init; }
    public bool Locked { get; init; } = true;
    public string? SettingsRevision { get; init; }
    public Dictionary<string, string> Values { get; init; } = [];

    internal Version FileVersion
    {
        get
        {
            if (!Version.TryParse(GameVersion, out var version) || version.Build < 0 || version.Revision >= 0
                || new[] { version.Major, version.Minor, version.Build, BuildNumber }.Any(value => value is < 0 or > 65535))
                throw new InvalidDataException("ThrowingGames.Export.InvalidVersion");
            return new Version(version.Major, version.Minor, version.Build, BuildNumber);
        }
    }

    internal string Destination()
    {
        _ = FileVersion;
        if (string.IsNullOrWhiteSpace(Title) || Title.Length > ThrowingGameProjects.MaxTitleLength || new[] { Title, Author, Studio, Copyright, Description }
                .Any(value => value.Length > 200 || value.Any(char.IsControl)))
            throw new InvalidDataException("ThrowingGames.Export.InvalidMetadata");
        var name = FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? FileName : FileName + ".exe";
        if (FileName.Length is 0 or > 100 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || FileName.EndsWith('.') || FileName.EndsWith(' ')
            || Regex.IsMatch(name, @"\A(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            || !Path.IsPathFullyQualified(Folder) || !Directory.Exists(Folder))
            throw new InvalidDataException("ThrowingGames.Export.InvalidDestination");
        return Path.Combine(Folder, name);
    }
}

internal sealed record ThrowingGameExportManifest(int Schema, string ProjectId, string Language, string GameVersion,
    string Description, string Studio, OutputProvenance Provenance)
{
    internal const string DataFolder = "LopataGameData";
    internal const string DataArchive = "LopataGameData.zip";
    internal const string FileName = "game.json";
}

internal sealed record ThrowingGameExportNumber(string Key, string Name, string Value, bool IsInteger, bool Editable)
{
    internal JsonNode Parse(string value)
    {
        if (IsInteger)
        {
            if (long.TryParse(value, NumberStyles.Integer, CultureInfo.CurrentCulture, out var number))
                return JsonValue.Create(number);
        }
        else if (double.TryParse(value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                 && double.IsFinite(number))
        {
            return JsonValue.Create(number);
        }
        throw new InvalidDataException("ThrowingGames.Export.InvalidNumber");
    }
}
