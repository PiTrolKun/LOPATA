using System.Diagnostics;
using System.Text.RegularExpressions;

namespace AIHub.Services;

internal sealed partial class MusicHybridWorker
{
    // Do not guess the tempo or edit unfamiliar ABC. Both installed composers
    // use pairs of "V: Vocal" / "V: Ins" lines grouped in the introductory section.
    // Drop complete silent pairs only, never the first sung bar or its pickup.
    internal static string ShortenIntro(string abc, out int groups)
    {
        groups = 0;
        var lines = abc.ReplaceLineEndings("\n").Split('\n');
        var marker = Array.FindIndex(lines, line => line.TrimStart().StartsWith('%'));
        if (marker < 0 || !lines[marker].Trim().Equals("% intro", StringComparison.OrdinalIgnoreCase)) return abc;
        var start = marker + 1;
        var index = start;
        while (index + 3 < lines.Length &&
               lines[index].Trim() == "V: Vocal" && lines[index + 2].Trim() == "V: Ins" &&
               lines[index + 1].TrimEnd().EndsWith('|') && lines[index + 3].TrimEnd().EndsWith('|'))
        {
            var melody = Regex.Replace(lines[index + 1], "\"[^\"]*\"", "", RegexOptions.NonBacktracking);
            if (!Regex.IsMatch(melody, @"^[zZxX0-9/|\s]+$", RegexOptions.NonBacktracking) ||
                melody.IndexOfAny(['z', 'Z', 'x', 'X']) < 0) break;
            index += 4;
        }
        if (index == start || index >= lines.Length || !lines[index..].Any(line => line.Trim() == "V: Vocal"))
            return abc;
        groups = (index - start) / 4;
        if (lines[index].TrimStart().StartsWith('%')) start = marker;
        return string.Join('\n', lines.Take(start).Concat(lines.Skip(index)));
    }

    private void SetStep(int number, string state) => Step?.Invoke(number, state);

    private sealed class Stages
    {
        private readonly MusicHybridWorker _owner;
        private readonly string[] _names;
        private readonly Stopwatch?[] _timers = new Stopwatch?[3];
        private int _active = 1;
        internal double[] Seconds { get; } = new double[3];
        internal bool[] Reused { get; } = new bool[3];

        internal Stages(MusicHybridWorker owner, MusicHybridSettings settings)
        {
            _owner = owner;
            _names = [settings.PlanFtw ? "FTW" : "Flash", settings.PerformanceFtw ? "FTW" : "Flash",
                settings.SoundFtw ? "FTW" : "Flash"];
            _owner.SetStep(0, "reset");
        }

        internal void Start(int number)
        {
            if (_timers[number - 1] is not null) return;
            _active = number;
            _timers[number - 1] = Stopwatch.StartNew();
            _owner.SetStep(number, "running");
            _owner.Emit($"[Hybrid] {number}/3 · {_names[number - 1]}");
        }

        internal void MarkCodes() => _timers[1]?.Stop();

        internal void Done(int number, bool reused = false)
        {
            var i = number - 1;
            var timer = _timers[i];
            timer?.Stop();
            Seconds[i] = timer?.Elapsed.TotalSeconds ?? 0;
            Reused[i] = reused;
            _active = Math.Min(number + 1, 3);
            _owner.SetStep(number, "done");
            var result = reused ? "checkpoint" : $"{Seconds[i]:F2} s";
            _owner.Emit($"[Hybrid] {number}/3 · {_names[i]} · {result}");
        }

        internal void Fail()
        {
            _owner.SetStep(0, "pause");
            _owner.SetStep(_active, "error");
            _owner.Emit($"[Hybrid] {_active}/3 · {_names[_active - 1]} · failed after {_timers[_active - 1]?.Elapsed.TotalSeconds:F2} s");
        }
    }
}
