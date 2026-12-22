using System.Runtime.InteropServices;
using RadioEncoder.Core.Audio;

namespace RadioEncoder.Core.Metering;

/// <summary>Mesure le son capturé : niveaux, forme d'onde, loudness, phase et alertes. Utilisable depuis plusieurs threads.</summary>
public sealed class AudioMeter
{
    private const double FullScale = 32768;

    /// <summary>6 s, comme la version Python.</summary>
    private const int WaveformPoints = 300;

    /// <summary>Nombre d'échantillons consécutifs au plafond pour parler de saturation.</summary>
    private const int ClippedSamples = 3;

    private readonly Lock _lock = new();
    private readonly Queue<WaveformPoint> _waveform = new(WaveformPoints);
    private readonly LoudnessMeter _loudness = new();
    private readonly AlertDetector _detector;
    private readonly double _clipping;
    private readonly double _mutedPower;

    private MeterStatus _status = new();
    private int _leftRun;
    private int _rightRun;

    // Puissances lissées sur environ 1 s, pour une corrélation stable.
    private double _leftPower;
    private double _rightPower;
    private double _crossPower;

    public AudioMeter(MeterOptions options)
    {
        _detector = new(options);
        // Le plus grand échantillon positif vaut 32767 : 0 dBFS doit rester atteignable.
        _clipping = Math.Min(Math.Pow(10, options.ClippingDb / 20), (FullScale - 1) / FullScale);
        _mutedPower = Math.Pow(10, options.SilenceDb / 10);
    }

    public MeterStatus Status
    {
        get
        {
            lock (_lock)
            {
                return _status;
            }
        }
    }

    /// <summary>Les 6 dernières secondes, de la plus ancienne à la plus récente.</summary>
    public WaveformPoint[] Waveform()
    {
        lock (_lock)
        {
            return [.. _waveform];
        }
    }

    public void ResetIntegrated()
    {
        lock (_lock)
        {
            _loudness.ResetIntegrated();
            _status = _status with { IntegratedLufs = null };
        }
    }

    /// <summary>Plus de données : efface tout, sauf la mesure intégrée.</summary>
    public void Interrupt()
    {
        lock (_lock)
        {
            _loudness.Interrupt();
            _detector.Reset();
            _waveform.Clear();
            _leftRun = _rightRun = 0;
            _leftPower = _rightPower = _crossPower = 0;
            _status = new() { IntegratedLufs = _loudness.Integrated };
        }
    }

    public MeterStatus Process(ReadOnlySpan<byte> pcm)
    {
        var samples = MemoryMarshal.Cast<byte, short>(pcm);
        var frames = samples.Length / AudioFormat.Channels;
        lock (_lock)
        {
            if (frames > 0)
            {
                Measure(samples, frames);
            }

            return _status;
        }
    }

    private void Measure(ReadOnlySpan<short> samples, int frames)
    {
        double leftMean = 0, rightMean = 0;
        bool leftClipped = false, rightClipped = false;
        for (var i = 0; i < frames; i++)
        {
            var left = samples[2 * i] / FullScale;
            var right = samples[2 * i + 1] / FullScale;
            leftMean += left;
            rightMean += right;
            leftClipped |= IsClipped(left, ref _leftRun);
            rightClipped |= IsClipped(right, ref _rightRun);
            _loudness.Add(left, right);
        }

        leftMean /= frames;
        rightMean /= frames;

        double leftPeak = 0, rightPeak = 0, leftSum = 0, rightSum = 0;
        double leftPower = 0, rightPower = 0, crossPower = 0;
        for (var i = 0; i < frames; i++)
        {
            var left = samples[2 * i] / FullScale - leftMean;
            var right = samples[2 * i + 1] / FullScale - rightMean;
            leftPeak = Math.Max(leftPeak, Math.Abs(left));
            rightPeak = Math.Max(rightPeak, Math.Abs(right));
            leftSum += Math.Abs(left);
            rightSum += Math.Abs(right);
            leftPower += left * left;
            rightPower += right * right;
            crossPower += left * right;
        }

        if (_waveform.Count == WaveformPoints)
        {
            _waveform.Dequeue();
        }

        _waveform.Enqueue(new(leftSum / frames, rightSum / frames));

        var seconds = (double)frames / AudioFormat.SampleRate;
        var weight = 1 - Math.Exp(-seconds);
        _leftPower += weight * (leftPower / frames - _leftPower);
        _rightPower += weight * (rightPower / frames - _rightPower);
        _crossPower += weight * (crossPower / frames - _crossPower);

        var levels = new BlockLevels(
            ToDb(leftPeak), ToDb(rightPeak), leftClipped, rightClipped, Correlation());
        _status = new()
        {
            Receiving = true,
            LeftDb = levels.LeftDb,
            RightDb = levels.RightDb,
            MomentaryLufs = _loudness.Momentary,
            ShortTermLufs = _loudness.ShortTerm,
            IntegratedLufs = _loudness.Integrated,
            Correlation = levels.Correlation,
            Alerts = _detector.Update(levels, seconds),
        };
    }

    private bool IsClipped(double sample, ref int run)
    {
        run = Math.Abs(sample) >= _clipping ? run + 1 : 0;
        return run >= ClippedSamples;
    }

    private double? Correlation() => _leftPower < _mutedPower || _rightPower < _mutedPower
        ? null
        : Math.Clamp(_crossPower / Math.Sqrt(_leftPower * _rightPower), -1, 1);

    private static double ToDb(double amplitude) =>
        amplitude > 0 ? Math.Max(20 * Math.Log10(amplitude), MeterStatus.FloorDb) : MeterStatus.FloorDb;
}
