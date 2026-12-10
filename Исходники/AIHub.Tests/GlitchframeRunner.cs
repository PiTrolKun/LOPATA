using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIHub.Services.VideoEditor;

namespace AIHub.Services.SongClip;

internal static class GlitchframeRunner
{
    internal static (int Width, int Height) BackgroundSize(int width, int height, string request)
    {
        var legacy = width > height ? (1024, 768) : (768, 1024);
        if (File.Exists(request))
        {
            using var previous = JsonDocument.Parse(File.ReadAllText(request));
            if (previous.RootElement.GetProperty("genWidth").GetInt32() == legacy.Item1
                && previous.RootElement.GetProperty("genHeight").GetInt32() == legacy.Item2)
                return legacy;
        }
        if (width == height) return (768, 768);
        var shortEdge = Math.Max(256, 64 * (int)Math.Round(16d * Math.Min(width, height) / Math.Max(width, height)));
        return width > height ? (1024, shortEdge) : (shortEdge, 1024);
    }

    internal static double ValidateResult(JsonElement output,JsonElement source,SongClipSettings settings,
        IReadOnlyList<OutputModelUse>? assistants=null)
    {
        var streams=output.GetProperty("streams").EnumerateArray().ToArray();
        var video=streams.SingleOrDefault(s=>s.GetProperty("codec_type").GetString()=="video");
        var audio=streams.SingleOrDefault(s=>s.GetProperty("codec_type").GetString()=="audio");
        var input=source.GetProperty("streams").EnumerateArray().FirstOrDefault(s=>s.GetProperty("codec_type").GetString()=="audio");
        if(video.ValueKind==JsonValueKind.Undefined||audio.ValueKind==JsonValueKind.Undefined||input.ValueKind==JsonValueKind.Undefined
            ||video.GetProperty("width").GetInt32()!=settings.Width||video.GetProperty("height").GetInt32()!=settings.Height)throw new InvalidDataException("Invalid Glitchframe streams.");
        static double Duration(JsonElement stream,JsonElement document) {
            var value=stream.TryGetProperty("duration",out var d)?d:document.GetProperty("format").GetProperty("duration");
            if(!double.TryParse(value.GetString(),NumberStyles.Float,CultureInfo.InvariantCulture,out var seconds)||!double.IsFinite(seconds)||seconds<=0)throw new InvalidDataException("Invalid media duration.");
            return seconds;
        }
        var expected=Duration(input,source);var tolerance=Math.Max(.1,1d/settings.Fps);
        if(Math.Abs(Duration(video,output)-expected)>tolerance||Math.Abs(Duration(audio,output)-expected)>tolerance)throw new InvalidDataException("The Glitchframe result does not cover the whole song.");
        var tag=output.GetProperty("format").GetProperty("tags").EnumerateObject().SingleOrDefault(t=>t.Name.Equals("LOPATA_VIDEO",StringComparison.OrdinalIgnoreCase));
        var facts=tag.Value.ValueKind==JsonValueKind.String?JsonSerializer.Deserialize<OutputProvenance>(tag.Value.GetString()!):null;
        if(facts is null||facts.Program!="LOPATA"||facts.Scenario!="song-to-clip/glitchframe"||facts.GenerationSeconds is not >=0||facts.Models is null
            ||!facts.Models.Any(m=>m.Id=="stabilityai/stable-diffusion-xl-base-1.0"&&m.Revision=="462165984030d82259a11f4367a4eed129e94a7b")
            ||!facts.Models.Any(m=>m.Id=="OlaProeis/Glitchframe"&&m.Revision=="a9660508fdbbfbc6243f570d71bbd2af8ee5b111")
            ||assistants?.Any(expected=>!facts.Models.Any(model=>model.Id==expected.Id&&model.Revision==expected.Revision&&model.Role==expected.Role))==true)
            throw new InvalidDataException("Missing Glitchframe provenance.");
        _=facts.Json();return Duration(video,output);
    }
    internal static object[] ParseTimings(string lrc)
    {
        var lines=lrc.Split('\n').SelectMany(line=>Regex.Matches(line,@"\[(\d+):(\d+(?:\.\d+)?)\]")
            .Select(m=>(Time:int.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture)*60+double.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture),
                Text:Regex.Replace(line,@"\[[^\]]*\]","").Trim()))).OrderBy(x=>x.Time).ToArray();
        if(lines.Any(l=>!double.IsFinite(l.Time))) throw new InvalidDataException("Invalid lyric timing.");
        // LRC records whole lines. Preserve their supplied timing; never invent word alignment.
        return lines.Select((line,i)=>(object)new {word=line.Text,line_idx=i,t_start=line.Time,t_end=i+1<lines.Length?lines[i+1].Time:line.Time+3}).ToArray();
    }

    internal static object[] WordsForAttempt(SongClipAttempt attempt)
    {
        if (attempt.TimingVersion == 0) return ParseTimings(attempt.Timings);
        var timed = attempt.ConfirmedTiming ?? [];
        var output = new List<object>();
        for (var index = 0; index < timed.Length; index++)
        {
            var line = timed[index];
            if (!line.IsSpoken) continue;
            var words = line.Words.Where(word => word.StartSeconds is not null && word.EndSeconds is not null).ToArray();
            if (words.Length != 0)
                foreach (var word in words)
                    output.Add(new { word = word.Text, line_idx = index, t_start = word.StartSeconds!.Value, t_end = word.EndSeconds!.Value });
            else if (line.StartSeconds is { } start && line.EndSeconds is { } end)
                output.Add(new { word = line.Text, line_idx = index, t_start = start, t_end = end });
        }
        return output.ToArray();
    }
}
