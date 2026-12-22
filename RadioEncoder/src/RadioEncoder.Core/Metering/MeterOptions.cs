namespace RadioEncoder.Core.Metering;

/// <summary>Seuils des alertes sur le son capturé.</summary>
public sealed class MeterOptions
{
    public const string Section = "Meter";

    /// <summary>Niveau crête (dBFS) sous lequel un canal est considéré comme muet.</summary>
    public double SilenceDb { get; set; } = -50;

    public double SilenceSeconds { get; set; } = 10;

    /// <summary>Écart minimal entre un canal muet et l'autre pour déclarer le premier perdu.</summary>
    public double ChannelGapDb { get; set; } = 20;

    public double ChannelLostSeconds { get; set; } = 10;

    public double ClippingDb { get; set; } = -0.1;

    /// <summary>Durée d'affichage de la saturation après le dernier dépassement.</summary>
    public double ClippingHoldSeconds { get; set; } = 5;

    /// <summary>Corrélation gauche/droite sous laquelle les canaux sont en opposition de phase.</summary>
    public double PhaseCorrelation { get; set; } = -0.5;

    public double PhaseSeconds { get; set; } = 5;

    /// <summary>Erreurs de configuration, en clair ; vide si tout est valide.</summary>
    public IEnumerable<string> Validate()
    {
        (string Name, double Value, double Min, double Max)[] settings =
        [
            (nameof(SilenceDb), SilenceDb, -80, -10),
            (nameof(SilenceSeconds), SilenceSeconds, 1, 3600),
            (nameof(ChannelGapDb), ChannelGapDb, 1, 60),
            (nameof(ChannelLostSeconds), ChannelLostSeconds, 1, 3600),
            (nameof(ClippingDb), ClippingDb, -20, 0),
            (nameof(ClippingHoldSeconds), ClippingHoldSeconds, 1, 3600),
            (nameof(PhaseCorrelation), PhaseCorrelation, -1, 0),
            (nameof(PhaseSeconds), PhaseSeconds, 1, 3600),
        ];

        // Écrit ainsi, le test rejette aussi NaN.
        return settings
            .Where(s => !(s.Value >= s.Min && s.Value <= s.Max))
            .Select(s => $"Meter:{s.Name} doit être compris entre {s.Min} et {s.Max}.");
    }
}
