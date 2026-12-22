using System.Runtime.InteropServices;
using RadioEncoder.Core.Audio;

namespace RadioEncoder.Tests;

/// <summary>Sinusoïdes de test, découpées en blocs comme la capture.</summary>
internal static class Signal
{
    public static double Amplitude(double db) => Math.Pow(10, db / 20);

    public static IEnumerable<byte[]> Sine(double seconds, double db) => Sine(seconds, Amplitude(db), Amplitude(db));

    /// <summary>Une amplitude négative inverse la phase ; au-delà de 1, le signal est écrêté.</summary>
    public static IEnumerable<byte[]> Sine(double seconds, double left, double right, double offset = 0) =>
        Stereo(seconds, t => (left * Math.Sin(2000 * Math.PI * t) + offset, right * Math.Sin(2000 * Math.PI * t) + offset));

    public static IEnumerable<byte[]> Stereo(double seconds, Func<double, (double Left, double Right)> signal)
    {
        const int Frames = AudioFormat.ChunkBytes / AudioFormat.FrameBytes;
        var chunks = (int)Math.Round(seconds * AudioFormat.ChunksPerSecond);
        for (var chunk = 0; chunk < chunks; chunk++)
        {
            var samples = new short[Frames * AudioFormat.Channels];
            for (var i = 0; i < Frames; i++)
            {
                var (left, right) = signal((double)(chunk * Frames + i) / AudioFormat.SampleRate);
                samples[2 * i] = ToSample(left);
                samples[2 * i + 1] = ToSample(right);
            }

            yield return MemoryMarshal.AsBytes(samples.AsSpan()).ToArray();
        }
    }

    private static short ToSample(double value) =>
        (short)Math.Clamp(Math.Round(value * 32768), short.MinValue, short.MaxValue);
}
