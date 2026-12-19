using AIHub.Services;

namespace AIHub.Tests;

[TestClass]
public sealed class SoundKeyDetectorTests
{
    const int Rate = 44100;
    const int C = 1, E = 1 << 4, G = 1 << 7, B = 1 << 11;
    const int Manual = 4096;

    [TestMethod]
    public void TunerFindsSparseTargetsAcrossOctavesAndRetainsChromaticFallback()
    {
        Assert.IsFalse(SoundDsp.IsManualKey(Manual));
        Assert.IsFalse(SoundDsp.IsManualKey(8192));
        Assert.IsTrue(SoundDsp.IsManualKey(Manual + C));
        Assert.IsTrue(SoundDsp.IsManualKey(8191));
        Assert.IsTrue(SoundDsp.InScale(71, Manual + B));
        Assert.IsFalse(SoundDsp.InScale(72, Manual + B));
        Assert.IsTrue(SoundDsp.InScale(60, Manual + C + E + G));

        CheckTune(70.9, Manual + C, 72);
        CheckTune(65.2, Manual + C, 60);
        CheckTune(61.3, Manual + B, 59);
        CheckTune(63.8, Manual + C + G, 67);
        CheckTune(63.2, Manual + C + G, 60);
        CheckTune(63.8, Manual, 64);
        CheckTune(63.8, 8191, 64);
        CheckTune(63.8, -1, 64);
    }

    [TestMethod]
    public void HarmonyAddsAnAllowedUpperVoiceWithinOneOctave()
    {
        CheckHarmony(60, Manual + C + E + G, 67);
        CheckHarmony(60, Manual + C, 72);
        CheckHarmony(61, Manual + G, 67);
        CheckHarmony(61, Manual + C + E + G, 67);
        CheckHarmony(60, -1, 67);
        CheckHarmony(60, 0, 64);
        CheckHarmony(60, 12, 63);
    }

    [TestMethod]
    public void RecognisesAllMajorAndMinorScalesIncludingRelativePairs()
    {
        for (int key = 0; key < 24; key++)
        {
            int[] steps = key < 12 ? [0, 2, 4, 5, 7, 9, 11, 12] : [0, 2, 3, 5, 7, 8, 10, 12];
            var song = Melody(steps.Select(s => s + 48 + key % 12), 16000);
            Assert.AreEqual<int?>(key, SoundKeyDetector.Detect(song, 16000, default), $"Key {key}");
        }
    }

    [TestMethod]
    public void DetectsTheTonalCentreInPhrasesWithSilenceWithoutChangingTheInput()
    {
        var song = Melody([60, 64, 67, 69, 67, 65, 64, 62, 60, 60], Rate);
        var withSilence = new float[Rate * 12];
        song.CopyTo(withSilence, Rate * 3);
        var before = (float[])withSilence.Clone();
        Assert.AreEqual<int?>(0, SoundKeyDetector.Detect(withSilence, Rate, default));
        Assert.IsTrue(withSilence.SequenceEqual(before));
    }

    [TestMethod]
    public void LongIntroDoesNotHideTheLastPhrase()
    {
        const int rate = 8000;
        var song = new float[2 * 90 * rate];
        var phrase = Melody([57, 59, 60, 62, 64, 65, 67, 69], rate);
        phrase.CopyTo(song, song.Length - phrase.Length);
        Assert.AreEqual<int?>(21, SoundKeyDetector.Detect(song, rate, default));
    }

    [TestMethod]
    public void AbstainsOnSilenceNoiseTiesAndInsufficientNotes()
    {
        Assert.IsNull(SoundKeyDetector.Detect([], Rate, default));
        Assert.IsNull(SoundKeyDetector.Detect(new float[Rate * 4], Rate, default));
        var noise = new Random(661);
        var samples = Enumerable.Range(0, Rate * 4).Select(_ => noise.NextSingle() - .5f).ToArray();
        Assert.IsNull(SoundKeyDetector.Detect(samples, Rate, default));
        Assert.IsNull(SoundKeyDetector.Detect(Melody([60, 60, 60, 60, 60, 60], Rate), Rate, default));
        Assert.IsNull(SoundKeyDetector.Detect(Melody([60, 64, 67, 72, 67, 64, 60], Rate), Rate, default));
        Assert.IsNull(SoundKeyDetector.Detect(Melody([60, 62, 64, 65, 67, 69, 71], Rate), Rate, default));
        Assert.IsNull(SoundKeyDetector.Detect(Melody(Enumerable.Range(60, 13), Rate), Rate, default));
        Assert.Throws<OperationCanceledException>(() =>
            SoundKeyDetector.Detect(samples, Rate, new CancellationToken(true)));
    }

    static double Hz(double midi) => 440 * Math.Pow(2, (midi - 69) / 12);

    static float[] Tone(double note)
    {
        var samples = new float[Rate * 2];
        double step = Math.Tau * Hz(note) / Rate;
        for (int i = 0; i < Rate; i++) samples[2 * i] = samples[2 * i + 1] = (float)(.25 * Math.Sin(step * i));
        return samples;
    }

    static float[] Melody(IEnumerable<int> notes, int rate)
    {
        int count = rate / 4;
        var samples = new List<float>();
        foreach (int note in notes)
        {
            double phase = 0;
            for (int i = 0; i < count; i++)
            {
                double pitch = note + .07 + .12 * Math.Sin(Math.Tau * 5 * i / rate);
                phase += Math.Tau * Hz(pitch) / rate;
                double ramp = Math.Min(1, Math.Min(i, count - i - 1) * 100.0 / rate);
                float sample = (float)(ramp * (.22 * Math.Sin(phase) + .08 * Math.Sin(2 * phase)));
                samples.Add(sample);
                samples.Add(sample);
            }
        }
        return samples.ToArray();
    }

    static void CheckTune(double input, int key, int expected)
    {
        var voice = Tone(input);
        SoundDsp.Apply(voice, Rate, new("tune", 100, 100, key), default);
        Assert.IsTrue(Amplitude(voice, expected) > .21, $"Tuning {input} in {key}, expected {expected}");
    }

    static void CheckHarmony(int input, int key, int expected)
    {
        var voice = Tone(input);
        SoundDsp.Apply(voice, Rate, new("harmony", 100, Key: key), default);
        Assert.IsTrue(Amplitude(voice, input) > .15);
        Assert.IsTrue(Amplitude(voice, expected) > .105, $"Harmony {input} in {key}, expected {expected}");
    }

    static double Amplitude(float[] samples, int midi)
    {
        double real = 0, imaginary = 0;
        double step = Math.Tau * Hz(midi) / Rate;
        for (int i = Rate / 4; i < 3 * Rate / 4; i++)
        {
            real += Math.Cos(i * step) * samples[2 * i];
            imaginary += Math.Sin(i * step) * samples[2 * i];
        }
        return 4 * Math.Sqrt(real * real + imaginary * imaginary) / Rate;
    }
}
