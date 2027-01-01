using System.IO;
using System.Diagnostics.CodeAnalysis;

namespace AIHub.Services.Diagnostics;

internal sealed record StandCase(string Code, string Key, string[] Steps);
internal sealed record StandProgress(string Code, string Step, double Value, int Attempt = 1);
internal sealed record StandResult(string Code, string RunId, DateTimeOffset StartedUtc, string Status,
    string Comparison, string? Reason, string? Step, string FileName);

internal sealed class StandFailure(string code, bool unavailable = false) : Exception(code)
{
    internal string Code { get; } = code;
    internal bool Unavailable { get; } = unavailable;
}

// The handler cannot put free-form text, paths or prompts in the exported log.
internal sealed class StandRun(StandCase test, string folder, string modelsRoot, int connections,
    IProgress<StandProgress>? progress = null)
{
    internal string Folder { get; } = folder;
    internal string ModelsRoot { get; } = modelsRoot;
    internal int Connections { get; } = connections;
    internal string? Step { get; private set; }
    internal int Attempt { get; private set; } = 1;
    internal int Passed { get; private set; }
    internal Action<string, string?, int, string, string?, long?, string?>? Record { get; init; }
    internal Dictionary<string, string> Hashes { get; } = [];
    internal Dictionary<string, long> Metrics { get; } = [];

    internal static string Key(string value) =>
        value.Length is > 0 and <= 96 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')
            ? value : throw new InvalidDataException("Invalid diagnostic key");

    internal void Begin(string step)
    {
        if (Step != null || Passed >= test.Steps.Length || test.Steps[Passed] != step)
            Fail("UnexpectedStep");
        Step = step;
        Record?.Invoke(test.Code, Step, Attempt, "started", null, null, null);
        Progress(0);
    }

    internal void Pass(string step)
    {
        if (Step != step || Step == null) Fail("UnverifiedStep");
        Record?.Invoke(test.Code, Step, Attempt, "passed", null, null, null);
        Progress(1);
        Passed++;
        Step = null;
    }

    internal void SetAttempt(int number)
    {
        if (number < Attempt || number > Attempt + 1) Fail("UnexpectedAttempt");
        if (number == Attempt) return;
        Attempt = number;
        Record?.Invoke(test.Code, Step, Attempt, "retry", null, null, null);
    }

    internal void Metric(string key, long value)
    {
        Metrics[Key(key)] = value;
        Record?.Invoke(test.Code, Step, Attempt, "metric", key, value, null);
    }

    internal void Hash(string key, string hexSha256)
    {
        if (hexSha256.Length != 64 || !hexSha256.All(char.IsAsciiHexDigit)) Fail("InvalidHash");
        Hashes[Key(key)] = hexSha256.ToUpperInvariant();
        Record?.Invoke(test.Code, Step, Attempt, "sha256", key, null, Hashes[key]);
    }

    internal void Progress(double value)
    {
        if (Step is { } stage && double.IsFinite(value))
            progress?.Report(new(test.Code, stage, (Passed + Math.Clamp(value, 0, 1)) / test.Steps.Length, Attempt));
    }

    [DoesNotReturn]
    internal void Fail(string code) => throw new StandFailure(Key(code));

    [DoesNotReturn]
    internal void Unavailable(string code) => throw new StandFailure(Key(code), unavailable: true);
}
