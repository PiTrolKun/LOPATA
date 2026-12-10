using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services.MusicScore;

internal sealed record MusicFtwIntroReview(string Original, MusicScoreSheet OriginalSheet,
    string? Proposal, MusicScoreSheet? ProposalSheet, int Filled);

internal static class MusicFtwIntro
{
    internal const string Origin = "ftw-intro";
    private const int ScoreLimit = 200_000;
    private const string Script = """
        import json, sys
        sys.path.insert(0, sys.argv[1])
        import intro_guard
        abc = sys.stdin.read()
        check = intro_guard.check(abc)
        fill = intro_guard.fill(abc) if check.get("flagged") else None
        print(json.dumps({"read": check.get("read"), "fill": fill}, ensure_ascii=False))
        """;

    internal static async Task<MusicFtwIntroReview> ReviewAsync(MusicGenerationJob job,
        MusicGenerationVariant variant, CancellationToken token)
    {
        if (!MusicFtwCatalog.IsFtw(job.Variation) || job.Expert.Cot == "off")
            throw new InvalidDataException("Music.Ftw.Intro.NoScore");
        var path = variant.EffectivePlanFile ?? variant.PlanFile;
        var hash = variant.EffectivePlanHash ?? variant.PlanHash;
        if (path is null || hash is null || !File.Exists(path) || new FileInfo(path).Length is <= 0 or > ScoreLimit)
            throw new InvalidDataException("Music.Ftw.Intro.NoScore");
        SafeUpdatePath.RejectLinks(path);
        await MusicOutputPublisher.MatchHashAsync(path, hash, token);
        var abc = await File.ReadAllTextAsync(path, new UTF8Encoding(false, true), token);
        var original = (await MusicScoreNative.InspectAsync(abc, token)).Sheet;
        if (original.Notes.Vocal.Length == 0) return new(abc, original, null, null, 0);

        var runtime = MusicFtwCatalog.Cards(job.ModelsRoot, job.Variation)
            .Single(card => card.ModelArtifactId == MusicFtwCatalog.RuntimeId);
        var file = runtime.Files.Single();
        await ComponentLicenseGate.EnsureAsync([runtime.ModelArtifactId], token);
        await RuntimeFileAudit.VerifyAsync(runtime.ModelArtifactId, runtime.InstallDirectory, runtime.Revision,
            [new(file.RelativePath, file.SizeBytes, file.Sha256)], token);
        if (!ManagedPythonRuntime.HasCpu) throw new InvalidOperationException("Music.Ftw.Intro.PreparePython");
        var python = await ManagedPythonRuntime.ResolveAsync("cpu", token, probeCpuWithTorch: false);
        var suggested = await AnalyzeAsync(Path.Combine(runtime.InstallDirectory, file.RelativePath), python.Python, abc, token);
        if (suggested.Abc is null) return new(abc, original, null, null, 0);
        var proposal = (await MusicScoreNative.InspectAsync(suggested.Abc, token)).Sheet;
        if (original.Unit != proposal.Unit || original.PerQuarter != proposal.PerQuarter ||
            original.Bpm != proposal.Bpm || original.Total != proposal.Total ||
            !original.Bars.SequenceEqual(proposal.Bars) || !original.Chords.SequenceEqual(proposal.Chords) ||
            !original.Notes.Vocal.SequenceEqual(proposal.Notes.Vocal))
            throw new InvalidDataException("Music.Ftw.Intro.Invalid");
        return new(abc, original, suggested.Abc, proposal, suggested.Filled);
    }

    private static async Task<(string? Abc, int Filled)> AnalyzeAsync(string archive, string python,
        string abc, CancellationToken token)
    {
        SafeUpdatePath.RejectLinks(archive);
        using var zip = ZipFile.OpenRead(archive);
        var stage = Directory.CreateTempSubdirectory("LOPATA-intro-");
        string[] modules = ["intro_guard.py", "abc_tools.py"];
        try
        {
            foreach (var name in modules)
            {
                var entry = zip.GetEntry("RuachStudio/lab/" + name);
                if (entry is null || entry.Length is <= 0 or > ScoreLimit)
                    throw new InvalidDataException("Music.Ftw.Intro.Invalid");
                entry.ExtractToFile(Path.Combine(stage.FullName, name));
            }
            var info = new ProcessStartInfo(python)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = stage.FullName,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var argument in new[] { "-I", "-B", "-X", "utf8", "-c", Script, stage.FullName })
                info.ArgumentList.Add(argument);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(15));
            using var process = OwnedProcessRegistry.Shared.Start(info, "Music.Ftw.Intro");
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
                var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
                await process.StandardInput.WriteAsync(abc.AsMemory(), deadline.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(deadline.Token);
                var text = await stdout;
                _ = await stderr;
                if (process.ExitCode != 0 || text.Length > ScoreLimit * 2)
                    throw new InvalidDataException("Music.Ftw.Intro.Invalid");
                using var result = JsonDocument.Parse(text);
                if (result.RootElement.GetProperty("read").ValueKind != JsonValueKind.True)
                    throw new InvalidDataException("Music.Ftw.Intro.Invalid");
                var fill = result.RootElement.GetProperty("fill");
                if (fill.ValueKind == JsonValueKind.Null) return (null, 0);
                var proposal = fill.GetProperty("abc").GetString();
                var count = fill.GetProperty("filled").GetInt32();
                if (count < 1 || string.IsNullOrEmpty(proposal) || Encoding.UTF8.GetByteCount(proposal) > ScoreLimit)
                    throw new InvalidDataException("Music.Ftw.Intro.Invalid");
                return (proposal, count);
            }
            finally { if (!process.HasExited) await OwnedProcessRegistry.Shared.StopAndWaitAsync(process.Id); }
        }
        finally
        {
            foreach (var name in modules) File.Delete(Path.Combine(stage.FullName, name));
            stage.Delete();
        }
    }
}
