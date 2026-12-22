namespace RadioEncoder.Core.Metering;

[Flags]
public enum AudioAlerts
{
    None = 0,

    /// <summary>Blanc : du son arrive, mais les deux canaux sont muets.</summary>
    Silence = 1,
    LeftLost = 2,
    RightLost = 4,
    LeftClipping = 8,
    RightClipping = 16,
    PhaseInverted = 32,
}

/// <summary>Un point de forme d'onde : amplitude moyenne (0 à 1) sur 20 ms.</summary>
public readonly record struct WaveformPoint(double Left, double Right);

public sealed record MeterStatus
{
    /// <summary>Niveau affiché en l'absence de son.</summary>
    public const double FloorDb = -100;

    /// <summary>Des données arrivent, même si elles ne contiennent que du silence.</summary>
    public bool Receiving { get; init; }

    /// <summary>Niveaux crête en dBFS, sans composante continue.</summary>
    public double LeftDb { get; init; } = FloorDb;

    public double RightDb { get; init; } = FloorDb;

    /// <summary>De -1 (opposition de phase) à 1 (mono) ; null si un canal est muet.</summary>
    public double? Correlation { get; init; }

    public bool Mono => Correlation >= 0.99;

    public AudioAlerts Alerts { get; init; }
}
