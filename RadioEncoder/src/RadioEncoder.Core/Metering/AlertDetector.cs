namespace RadioEncoder.Core.Metering;

/// <summary>Mesures d'un bloc de son.</summary>
public readonly record struct BlockLevels(
    double LeftDb, double RightDb, bool LeftClipped, bool RightClipped, double? Correlation);

/// <summary>Déduit les alertes des mesures successives. Le temps est celui du son reçu, pas celui de l'horloge.</summary>
public sealed class AlertDetector(MeterOptions options)
{
    private double _silence;
    private double _leftLost;
    private double _rightLost;
    private double _phase;
    private double _leftClipping;
    private double _rightClipping;

    public AudioAlerts Update(BlockLevels levels, double seconds)
    {
        var leftMuted = levels.LeftDb < options.SilenceDb;
        var rightMuted = levels.RightDb < options.SilenceDb;

        _silence = leftMuted && rightMuted ? _silence + seconds : 0;
        var silent = Reached(_silence, options.SilenceSeconds);

        _leftLost = Lost(_leftLost, leftMuted, levels.RightDb - levels.LeftDb, silent, seconds);
        _rightLost = Lost(_rightLost, rightMuted, levels.LeftDb - levels.RightDb, silent, seconds);
        _phase = levels.Correlation < options.PhaseCorrelation ? _phase + seconds : 0;
        _leftClipping = levels.LeftClipped ? options.ClippingHoldSeconds : _leftClipping - seconds;
        _rightClipping = levels.RightClipped ? options.ClippingHoldSeconds : _rightClipping - seconds;

        return Flag(silent, AudioAlerts.Silence)
            | Flag(Reached(_leftLost, options.ChannelLostSeconds), AudioAlerts.LeftLost)
            | Flag(Reached(_rightLost, options.ChannelLostSeconds), AudioAlerts.RightLost)
            | Flag(Reached(_phase, options.PhaseSeconds), AudioAlerts.PhaseInverted)
            | Flag(Reached(_leftClipping, 0.001), AudioAlerts.LeftClipping)
            | Flag(Reached(_rightClipping, 0.001), AudioAlerts.RightClipping);
    }

    public void Reset() => _silence = _leftLost = _rightLost = _phase = _leftClipping = _rightClipping = 0;

    /// <summary>
    /// Pendant une pause de la voix, les deux canaux sont muets : on ne peut rien conclure, le décompte est suspendu.
    /// </summary>
    private double Lost(double elapsed, bool muted, double gap, bool silent, double seconds)
    {
        if (!muted || silent)
        {
            return 0;
        }

        return gap >= options.ChannelGapDb ? elapsed + seconds : elapsed;
    }

    /// <summary>Tolère les arrondis accumulés en additionnant des blocs de 20 ms.</summary>
    private static bool Reached(double elapsed, double duration) => elapsed >= duration - 1e-6;

    private static AudioAlerts Flag(bool active, AudioAlerts alert) => active ? alert : AudioAlerts.None;
}
