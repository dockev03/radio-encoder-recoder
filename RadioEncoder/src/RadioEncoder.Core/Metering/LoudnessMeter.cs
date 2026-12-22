namespace RadioEncoder.Core.Metering;

/// <summary>Loudness selon ITU-R BS.1770 et EBU R128, en stéréo 48 kHz. Mémoire constante, quelle que soit la durée.</summary>
public sealed class LoudnessMeter
{
    private const int BlockFrames = Audio.AudioFormat.SampleRate / 10;
    private const int MomentaryBlocks = 4;
    private const int ShortTermBlocks = 30;

    private const double AbsoluteGate = -70;
    private const double RelativeGate = -10;
    private const int BinsPerLu = 10;

    // Énergie des derniers blocs de 100 ms.
    private readonly double[] _blocks = new double[ShortTermBlocks];
    private int _next;
    private int _filled;

    private double _sum;
    private int _frames;
    private KWeighting _left;
    private KWeighting _right;

    // Mesure intégrée : énergies regroupées par niveau, de -70 à +20 LUFS.
    private readonly double[] _binEnergy = new double[90 * BinsPerLu];
    private readonly long[] _binCount = new long[90 * BinsPerLu];
    private int _skip = MomentaryBlocks;

    public double? Momentary { get; private set; }

    public double? ShortTerm { get; private set; }

    public double? Integrated { get; private set; }

    public void Add(double left, double right)
    {
        left = _left.Filter(left);
        right = _right.Filter(right);
        _sum += left * left + right * right;
        if (++_frames == BlockFrames)
        {
            EndBlock();
        }
    }

    /// <summary>Repart de zéro pour la mesure intégrée, sans compter le son déjà reçu.</summary>
    public void ResetIntegrated()
    {
        Array.Clear(_binEnergy);
        Array.Clear(_binCount);
        Integrated = null;
        _skip = _frames > 0 ? MomentaryBlocks + 1 : MomentaryBlocks;
    }

    /// <summary>Coupure du son : les mesures glissantes repartent de zéro, la mesure intégrée est conservée.</summary>
    public void Interrupt()
    {
        _next = _filled = _frames = 0;
        _sum = 0;
        _left = _right = default;
        _skip = MomentaryBlocks;
        Momentary = ShortTerm = null;
    }

    private void EndBlock()
    {
        _blocks[_next] = _sum / BlockFrames;
        _next = (_next + 1) % ShortTermBlocks;
        _filled = Math.Min(_filled + 1, ShortTermBlocks);
        _sum = 0;
        _frames = 0;

        var momentary = Mean(MomentaryBlocks);
        Momentary = Measurable(momentary);
        ShortTerm = Measurable(Mean(ShortTermBlocks));

        _skip = Math.Max(_skip - 1, 0);
        if (_skip == 0 && Momentary is { } level)
        {
            var bin = Math.Clamp((int)((level - AbsoluteGate) * BinsPerLu), 0, _binCount.Length - 1);
            _binEnergy[bin] += momentary;
            _binCount[bin]++;
            Integrated = Integrate();
        }
    }

    /// <summary>Énergie moyenne des derniers blocs ; 0 s'il en manque.</summary>
    private double Mean(int count)
    {
        if (_filled < count)
        {
            return 0;
        }

        var sum = 0.0;
        for (var i = 1; i <= count; i++)
        {
            sum += _blocks[(_next - i + ShortTermBlocks) % ShortTermBlocks];
        }

        return sum / count;
    }

    private double Integrate()
    {
        var gate = ToEnergy(ToLufs(MeanAbove(0)) + RelativeGate);
        return ToLufs(MeanAbove(gate));
    }

    private double MeanAbove(double gate)
    {
        double energy = 0;
        long count = 0;
        for (var bin = 0; bin < _binCount.Length; bin++)
        {
            if (_binCount[bin] > 0 && _binEnergy[bin] / _binCount[bin] > gate)
            {
                energy += _binEnergy[bin];
                count += _binCount[bin];
            }
        }

        return energy / count;
    }

    private static double? Measurable(double energy) =>
        ToLufs(energy) is var level && level > AbsoluteGate ? level : null;

    private static double ToLufs(double energy) => -0.691 + 10 * Math.Log10(energy);

    private static double ToEnergy(double lufs) => Math.Pow(10, (lufs + 0.691) / 10);

    /// <summary>Pondération K : deux filtres en cascade, coefficients de BS.1770 pour 48 kHz.</summary>
    private struct KWeighting
    {
        private double _shelf1, _shelf2, _pass1, _pass2;

        public double Filter(double input)
        {
            var w = input + 1.69065929318241 * _shelf1 - 0.73248077421585 * _shelf2;
            var shelf = 1.53512485958697 * w - 2.69169618940638 * _shelf1 + 1.19839281085285 * _shelf2;
            (_shelf1, _shelf2) = (w, _shelf1);

            w = shelf + 1.99004745483398 * _pass1 - 0.99007225036621 * _pass2;
            var output = w - 2 * _pass1 + _pass2;
            (_pass1, _pass2) = (w, _pass1);
            return output;
        }
    }
}
