using System.Runtime.InteropServices;
using RadioEncoder.Core.Audio;

namespace RadioEncoder.Core.Metering;

/// <summary>LUFS de l'antenne ; null : pas assez de son, ou sous -70 LUFS.</summary>
/// <param name="Momentary">Sur 400 ms.</param>
/// <param name="ShortTerm">Sur 3 s.</param>
/// <param name="Integrated">Depuis le début de la diffusion ou la dernière remise à zéro.</param>
public sealed record LoudnessStatus(double? Momentary = null, double? ShortTerm = null, double? Integrated = null);

/// <summary>Mesure le loudness du son envoyé à l'antenne. Utilisable depuis plusieurs threads.</summary>
public sealed class AntennaMeter
{
    private const double FullScale = 32768;

    private readonly Lock _lock = new();
    private readonly LoudnessMeter _loudness = new();

    public LoudnessStatus Status
    {
        get
        {
            lock (_lock)
            {
                return new(_loudness.Momentary, _loudness.ShortTerm, _loudness.Integrated);
            }
        }
    }

    public void Process(ReadOnlySpan<byte> pcm)
    {
        var samples = MemoryMarshal.Cast<byte, short>(pcm);
        lock (_lock)
        {
            for (var i = 0; i + 1 < samples.Length; i += AudioFormat.Channels)
            {
                _loudness.Add(samples[i] / FullScale, samples[i + 1] / FullScale);
            }
        }
    }

    public void ResetIntegrated()
    {
        lock (_lock)
        {
            _loudness.ResetIntegrated();
        }
    }

    /// <summary>Plus de données : efface tout, sauf la mesure intégrée.</summary>
    public void Interrupt()
    {
        lock (_lock)
        {
            _loudness.Interrupt();
        }
    }
}
