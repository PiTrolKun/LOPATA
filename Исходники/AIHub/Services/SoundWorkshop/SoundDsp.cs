namespace AIHub.Services;

/// <summary>Offline float DSP. Each invocation edits a private stereo buffer on its original time axis.</summary>
internal static partial class SoundDsp
{
    public static void Apply(float[] stereo, int sampleRate, SoundEffect effect, CancellationToken token, int startFrame = 0)
    {
        ArgumentNullException.ThrowIfNull(stereo);
        ArgumentNullException.ThrowIfNull(effect);
        if ((stereo.Length & 1) != 0)
            throw new ArgumentException("Expected interleaved stereo frames.", nameof(stereo));
        if (sampleRate is < 8000 or > 384000)
            throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (!double.IsFinite(effect.Value) || !double.IsFinite(effect.Speed))
            throw new ArgumentOutOfRangeException(nameof(effect));
        token.ThrowIfCancellationRequested();
        if (!effect.Enabled || effect.Value == 0 || stereo.Length == 0)
            return;

        var tool = SoundTool.All.FirstOrDefault(t => t.Id == effect.Id)
            ?? throw new NotSupportedException($"Unknown sound effect: {effect.Id}");
        var value = Math.Clamp(effect.Value, tool.Min, tool.Max);
        var signed = (float)value * .01f;
        var amount = Math.Max(0, signed);
        switch (effect.Id)
        {
            case "gain":
                Scale(stereo, (float)Math.Pow(10, value / 20), token);
                break;
            case "tune":
            case "pitch":
            case "vibrato":
            case "harmony":
                ChangeVoicing(stereo, sampleRate, effect, startFrame, token);
                break;
            case "choir":
            case "double":
                Voices(stereo, sampleRate, amount, effect.Id == "choir", startFrame, token);
                break;
            case "echo":
                Echo(stereo, sampleRate, amount, token);
                break;
            case "reverb":
                Room(stereo, sampleRate, amount, token);
                break;
            case "width":
            case "pan":
                StereoField(stereo, effect.Id == "pan" ? signed : 0, effect.Id == "width" ? signed : 0, token);
                break;
            case "brightness":
                Tilt(stereo, sampleRate, signed, token);
                break;
            case "formant":
                ShiftEnvelope(stereo, sampleRate, signed, token);
                break;
            case "drive":
                Saturate(stereo, sampleRate, amount, token);
                break;
            case "rasp":
            case "radio":
            case "tape":
            case "vinyl":
            case "amp":
                Character(stereo, sampleRate, effect.Id, amount, startFrame, token);
                break;
            case "phaser":
            case "flanger":
            case "autopan":
            case "tremolo":
                Modulate(stereo, sampleRate, effect, amount, startFrame, token);
                break;
            case "pingpong":
                PingPong(stereo, sampleRate, effect, amount, token);
                break;
            case "attack":
                ShapeAttack(stereo, sampleRate, signed, token);
                break;
            case "hum":
            case "lowcut":
            case "peaks":
            case "declip":
                var mode = effect.Id == "hum" ? (effect.MainsHz == 60 ? "hum60" : "hum50") : effect.Id;
                Repair(stereo, sampleRate, mode, amount, token);
                break;
            case "robot":
                Ring(stereo, sampleRate, amount, startFrame, token);
                break;
            case "clicks":
                RepairSpikes(stereo, amount, token);
                break;
            case "compressor":
            case "density":
            case "denoise":
                Envelope(stereo, sampleRate, effect.Id, amount, token);
                break;
            case "deess":
            case "breaths":
            case "plosive":
            case "breath":
                DynamicBand(stereo, sampleRate, effect.Id, amount, token);
                break;
            default:
                throw new NotSupportedException($"Unknown sound effect: {effect.Id}");
        }
    }

    private static void Scale(float[] data, float multiplier, CancellationToken token)
    {
        for (int i = 0; i < data.Length; ++i)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            data[i] *= multiplier;
        }
    }

    private static float SmoothStep(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return (float)(x * x * (3 - 2 * x));
    }

    private static float Interpolate(float a, float b, float t) => a + (b - a) * t;
    private static float Response(int rate, double seconds) => (float)(1 - Math.Exp(-1 / (rate * seconds)));
}
