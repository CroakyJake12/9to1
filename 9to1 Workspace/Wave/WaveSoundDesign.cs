using System.Text;

namespace HavenOS.Apps.Wave;

/// <summary>Local sound design at Wave's source sample rate. These are editable
/// signal recipes, independent of the optional speech model.</summary>
public static class WaveSoundDesign
{
    public const int SampleRate = 24000;
    public static IReadOnlyList<string> Effects { get; } = Array.AsReadOnly(new[]
        { "Wind in trees", "Steady rain", "Passing whoosh", "Thunder roll" });

    public static float[] Synthesize(int effect, double duration, int seed, CancellationToken token)
    {
        if (!double.IsFinite(duration) || duration is < 0.25 or > 60 || (uint)effect >= Effects.Count)
            throw new ArgumentOutOfRangeException(nameof(duration), "Choose a sound and 0.25 to 60 seconds.");
        var samples = new float[(int)Math.Round(SampleRate * duration)];
        var random = new Random(seed);
        double Noise() => random.NextDouble() * 2 - 1;
        double bass = 0, mid = 0, air = 0, gust = 0, scatter = 0, fast = 0, slow = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            if ((i & 2047) == 0) token.ThrowIfCancellationRequested();
            var time = i / (double)SampleRate;
            var t = time / duration;
            var n = Noise();
            bass += .021 * (n - bass);
            mid += .152 * (n - mid);
            air += .66 * (n - air);
            gust += .00018 * (Noise() - gust);
            var level = Math.Clamp(.58 + 15 * gust + .11 * Math.Sin(1.9 * time), .18, .99);
            double value;
            switch (effect)
            {
                case 0:
                    value = level * (bass * 2.8 + (mid - bass) * .64 + (air - mid) * .07);
                    break;
                case 1:
                    if (random.NextDouble() < .005) scatter = Math.Max(scatter, .16 + .76 * random.NextDouble());
                    scatter *= .985;
                    value = (air - mid) * (.18 + .38 * scatter) + mid * (.35 + .18 * level);
                    break;
                case 2:
                    var center = Math.Exp(-Math.Pow((t - .45) * 5, 2));
                    var coefficient = .08 + .52 * center * (1.25 - t);
                    fast += coefficient * (n - fast);
                    slow += (.013 + .12 * center) * (n - slow);
                    value = (fast - slow) * center + .9 * bass * Math.Exp(-Math.Pow(2.8 * (t - .62), 2));
                    break;
                default:
                    var rolling = Math.Exp(-3.5 * t) * (1 + .28 * Math.Sin(23 * time) + .18 * Math.Sin(39 * time));
                    var crack = Math.Exp(-116 * Math.Abs(time - .048));
                    slow += .013 * (bass - slow);
                    value = Math.Tanh(6 * (bass + slow) * rolling + .72 * (air + mid) * crack);
                    break;
            }
            var edge = Math.Clamp(Math.Min(time, duration - time) / .022, 0, 1);
            samples[i] = (float)(value * edge);
        }
        return samples;
    }

    public static void SaveMono(string destination, float[] samples, CancellationToken token) =>
        SaveMono(destination, samples, token, normalize: true);

    internal static void SaveMono(string destination, float[] samples, CancellationToken token, bool normalize)
    {
        if (samples.Length == 0 || samples.Length > SampleRate * 181 || samples.Any(x => !float.IsFinite(x)))
            throw new InvalidDataException("The generated audio is empty, too long or invalid.");
        var peak = samples.Max(value => Math.Abs(value));
        if (normalize && peak < 0.00001f) throw new InvalidDataException("The generator returned only silence.");
        var scale = normalize ? Math.Min(.88f / peak, 6f) : 1f;
        using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536);
        using var writer = new BinaryWriter(file, Encoding.ASCII, leaveOpen: true);
        var bytes = checked(samples.Length * 2);
        writer.Write("RIFF"u8); writer.Write(36 + bytes);
        writer.Write("WAVEfmt "u8); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
        writer.Write(SampleRate); writer.Write(SampleRate * 2); writer.Write((short)2); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(bytes);
        for (var i = 0; i < samples.Length; i++)
        {
            if ((i & 8191) == 0) token.ThrowIfCancellationRequested();
            writer.Write((short)Math.Round(samples[i] * scale * short.MaxValue));
        }
        writer.Flush();
        file.Flush(true);
    }
}
