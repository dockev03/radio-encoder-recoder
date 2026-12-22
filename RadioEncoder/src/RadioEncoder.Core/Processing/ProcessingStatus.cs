namespace RadioEncoder.Core.Processing;

public enum ProcessingState
{
    /// <summary>Le son capturé part tel quel à l'antenne.</summary>
    Disabled,

    /// <summary>En cours de lancement : le son brut reste à l'antenne.</summary>
    Starting,
    Active,

    /// <summary>En panne : son brut à l'antenne, nouvel essai prévu.</summary>
    Fallback,
}

public sealed record ProcessingStatus(ProcessingState State, string? Error = null);
