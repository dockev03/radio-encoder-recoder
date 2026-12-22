namespace RadioEncoder.Core.Streaming;

/// <summary>Délais de surveillance ; les tests les raccourcissent.</summary>
public sealed record StreamTimings
{
    public TimeSpan Connect { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Durée maximale d'un envoi bloqué avant de déclarer le serveur figé.</summary>
    public TimeSpan SendStall { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Durée sans son avant de déclarer l'entrée perdue.</summary>
    public TimeSpan AudioLoss { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Durée sans son avant d'effacer les mesures.</summary>
    public TimeSpan MeterLoss { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Durée sans donnée avant de relancer la capture.</summary>
    public TimeSpan CaptureStall { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Durée maximale avant le premier son traité ; certains filtres gardent 3 s d'avance.</summary>
    public TimeSpan ProcessingStart { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Durée sans son traité avant de repasser au son brut.</summary>
    public TimeSpan ProcessingStall { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Durée de diffusion ou de traitement à partir de laquelle les échecs précédents sont oubliés.</summary>
    public TimeSpan StableAfter { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Intervalle entre deux contrôles du fichier de secours.</summary>
    public TimeSpan BackupCheck { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Intervalle entre deux lectures de l'état du PC principal.</summary>
    public TimeSpan StandbyPoll { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan AlertPoll { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan AlertRetry { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan ReturnRetry { get; init; } = TimeSpan.FromSeconds(2);

    public Func<Exception, int, TimeSpan> StreamRetry { get; init; } = RetryPolicy.ForStream;

    public Func<int, TimeSpan> CaptureRetry { get; init; } = RetryPolicy.ForCapture;

    public Func<int, TimeSpan> ProcessingRetry { get; init; } = RetryPolicy.ForProcessing;
}
