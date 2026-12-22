namespace RadioEncoder.Core.Recording;

public enum RecordingFormat
{
    Wav,
    Flac,
    Mp3,
}

/// <summary>Conduite à tenir si le fichier demandé existe déjà.</summary>
public enum CollisionMode
{
    Error,
    Copy,
    Overwrite,
}

public enum RecordingState
{
    Stopped,
    Recording,
    Paused,
    Finalizing,

    /// <summary>Écriture ou encodage en échec ; le son déjà enregistré est conservé.</summary>
    Error,
}

public enum RecordingError
{
    AlreadyRecording,
    NoRecording,
    NotRecording,
    NotPaused,
    SourceUnavailable,
    InvalidRequest,
    FileExists,
    Empty,
    Failed,
}

public sealed class RecordingException(RecordingError code, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public RecordingError Code { get; } = code;
}

public sealed record RecordingRequest
{
    /// <summary>Chemin absolu ; null : dossier par défaut.</summary>
    public string? Directory { get; init; }

    /// <summary>Nom sans chemin ; vide : nom horodaté. L'extension est ajoutée.</summary>
    public string? FileName { get; init; }

    public RecordingFormat Format { get; init; } = RecordingFormat.Wav;

    public CollisionMode Collision { get; init; } = CollisionMode.Error;

    /// <summary>true : son de l'antenne, avec le traitement s'il est actif ; false : son brut.</summary>
    public bool Processed { get; init; }

    /// <summary>Lancé par l'automatisation : elle seule peut alors l'arrêter d'elle-même.</summary>
    public bool Automatic { get; init; }
}

public sealed record RecordingStatus(RecordingState State)
{
    public string? File { get; init; }

    public RecordingFormat? Format { get; init; }

    public bool Processed { get; init; }

    public bool Automatic { get; init; }

    /// <summary>Durée du son enregistré, hors pauses et coupures.</summary>
    public TimeSpan Duration { get; init; }

    public bool SourceLost { get; init; }

    /// <summary>Coupures de la source et interruptions du service.</summary>
    public int Dropouts { get; init; }

    /// <summary>Son perdu parce que le disque était trop lent.</summary>
    public TimeSpan Lost { get; init; }

    public string? Error { get; init; }
}
